using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Pseudonymizer.Core;

namespace Pseudonymizer.Gateway;

/// <summary>
/// 127.0.0.1 에만 열리는 관문. Claude Code 의 ANTHROPIC_BASE_URL 이 여기를 가리킨다.
/// 꺼져 있으면 연결이 거부되므로 '가리지 않고 나가는' 일이 없다. 인증 머리글은 전달만 하고 남기지 않는다.
/// </summary>
public sealed class GatewayServer : IAsyncDisposable
{
    public const int DefaultPort = 8474;
    private readonly Vault _vault;
    private readonly Masker _masker;
    private readonly string _upstream;
    private readonly HttpClient _http;
    private readonly object _gate = new();
    private WebApplication? _app;

    public History History { get; } = new();
    public int Port { get; private set; }
    public int Requests { get; private set; }
    public int Masked { get; private set; }
    public DateTime? LastRequest { get; private set; }

    public GatewayServer(Vault vault, string upstream = "https://api.anthropic.com")
    {
        _vault = vault;
        _masker = new Masker(vault);
        _upstream = upstream;
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All, UseCookies = false })
        { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task StartAsync(int port = DefaultPort)
    {
        var b = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        b.WebHost.UseKestrelCore().ConfigureKestrel(o => { o.Listen(IPAddress.Loopback, port); o.Limits.MaxRequestBodySize = 64L * 1024 * 1024; o.AddServerHeader = false; });
        _app = b.Build();
        _app.Run(Handle);
        await _app.StartAsync();
        Port = new Uri(_app.Urls.First()).Port;
    }

    private async Task Handle(HttpContext c)
    {
        var path = c.Request.Path.Value ?? "";
        var method = c.Request.Method;
        // 웹페이지가 이 포트를 부르는 것(DNS 리바인딩 포함)을 막는다.
        if (c.Request.Headers.ContainsKey("Origin") || c.Request.Host.Host is not ("127.0.0.1" or "localhost")) { await Fail(c, 403, "허용되지 않은 접근입니다."); return; }
        if (method == "HEAD" && path == "/api/hello") return;
        var message = method == "POST" && path is "/v1/messages" or "/v1/messages/count_tokens" && method == "POST";
        // 아는 통로만 연다. 파일 올리기·일괄 처리 등은 내용을 가릴 수 없으므로 막는다.
        if (!message && !(method == "GET" && path.StartsWith("/v1/models"))) { await Fail(c, 403, "가릴 수 없는 통로라 막았습니다."); return; }

        try
        {
            System.Collections.Concurrent.ConcurrentDictionary<string, string>? tokens = null;
            using var request = new HttpRequestMessage(new HttpMethod(method), _upstream + path + c.Request.QueryString);
            if (message)
            {
                byte[] body;
                try { body = await ReadBody(c.Request); }
                catch (Exception) { await Fail(c, 400, "요청을 읽을 수 없어 보내지 않았습니다."); return; }
                byte[] masked;
                string last;

                int count;
                var task = TaskOf(c.Request);
                try
                {
                    lock (_gate)
                    {
                        masked = _masker.MaskRequest(body, task);
                        last = _masker.LastText; count = _masker.LastMasked; tokens = _masker.Tokens;
                        Requests++; Masked += _masker.LastMasked; LastRequest = DateTime.Now;
                    }
                }
                catch (DocumentException ex) { await Fail(c, 400, ex.Message); return; }
                catch (Exception ex) { await Fail(c, 400, $"개인정보를 가리지 못해 보내지 않았습니다({ex.GetType().Name})."); return; }
                if (path == "/v1/messages") History.Record(last, count);
                request.Content = new ByteArrayContent(masked);
                request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
            }
            foreach (var h in c.Request.Headers)
                if (Forward(h.Key)) request.Headers.TryAddWithoutValidation(h.Key, (IEnumerable<string?>)h.Value);

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, c.RequestAborted);
            c.Response.StatusCode = (int)response.StatusCode;
            foreach (var h in response.Headers.Concat(response.Content.Headers))
                if (h.Key.ToLowerInvariant() is not ("content-length" or "content-encoding" or "transfer-encoding" or "connection" or "set-cookie"))
                    c.Response.Headers[h.Key] = h.Value.ToArray();

            var restorer = new Restorer(t => tokens != null && tokens.TryGetValue(t, out var v) ? v : null);
            if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            {
                await Stream(await response.Content.ReadAsStreamAsync(c.RequestAborted), c, new StreamRestorer(restorer));
                return;
            }
            var bytes = await response.Content.ReadAsByteArrayAsync(c.RequestAborted);
            if (response.IsSuccessStatusCode && path == "/v1/messages") bytes = restorer.Message(bytes);
            await c.Response.Body.WriteAsync(bytes, c.RequestAborted);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (!c.Response.HasStarted) { await Fail(c, 502, $"AI 서버에 연결하지 못했습니다({ex.GetType().Name})."); }
        catch (Exception) { c.Abort(); }
    }

    // 세션마다 가명이 달라야 여러 작업이 한 사람으로 이어지지 않는다.
    private static string TaskOf(HttpRequest r)
    {
        var id = r.Headers["X-Claude-Code-Session-Id"].ToString();
        return "gw-" + (id.Length is > 0 and <= 100 ? id : DateTime.Now.ToString("yyyyMMdd"));
    }

    private static bool Forward(string name) => name.ToLowerInvariant() is not
        ("host" or "content-length" or "content-type" or "content-encoding" or "transfer-encoding" or "connection" or "accept-encoding" or "expect" or "keep-alive" or "proxy-connection" or "upgrade");

    private static async Task<byte[]> ReadBody(HttpRequest r)
    {
        using var ms = new MemoryStream();
        Stream s = r.Headers.ContentEncoding.ToString().ToLowerInvariant() switch
        {
            "" or "identity" => r.Body,
            "gzip" => new GZipStream(r.Body, CompressionMode.Decompress),
            "br" => new BrotliStream(r.Body, CompressionMode.Decompress),
            _ => throw new InvalidDataException(),
        };
        await s.CopyToAsync(ms);
        return ms.ToArray();
    }

    private static async Task Stream(Stream source, HttpContext c, StreamRestorer sr)
    {
        using var reader = new StreamReader(source, new UTF8Encoding(false));
        var lines = new List<string>();
        while (await reader.ReadLineAsync(c.RequestAborted) is { } line)
        {
            if (line.Length > 0) { lines.Add(line); continue; }
            if (lines.Count == 0) continue;
            var text = sr.Event(string.Join("\n", lines));
            lines.Clear();
            if (text.Length == 0) continue;
            await c.Response.WriteAsync(text, c.RequestAborted);
            await c.Response.Body.FlushAsync(c.RequestAborted);
        }
    }

    private static async Task Fail(HttpContext c, int status, string message)
    {
        c.Response.StatusCode = status;
        c.Response.ContentType = "application/json; charset=utf-8";
        c.Response.Headers["x-should-retry"] = "false";
        await c.Response.Body.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(
            new { type = "error", error = new { type = "invalid_request_error", message = "[개인정보 가명처리기] " + message } }, Masker.Json));
    }

    public async ValueTask DisposeAsync()
    {
        if (_app != null) { await _app.StopAsync(); await _app.DisposeAsync(); }
        _http.Dispose();
    }
}
