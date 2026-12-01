using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pseudonymizer.Core;
using UglyToad.PdfPig;

namespace Pseudonymizer.Gateway;

/// <summary>
/// 모델로 나가는 요청 본문 전체를 가린다. 어느 도구가 어떻게 읽었는지(COM·셸·MCP·붙여넣기)는 묻지 않는다.
/// 읽을 수 없는 것(그림·스캔·모르는 파일)은 내보내지 않는다.
/// </summary>
public sealed class Masker(Vault vault)
{
    public const string Guide =
        "이 대화의 개인정보는 교사 PC 에서 [학생482], [학번3학년01반-917], [전화305] 같은 가명으로 바뀌어 있습니다. 가명은 대괄호째 글자 그대로 쓰세요. " +
        "로컬 파일·명령 도구에 쓴 가명은 교사 PC 에서 실제 값으로 바뀌어 실행되므로 실제 값을 묻거나 추측하지 마세요.";
    private const string NoImage = "(개인정보 보호: 그림·파일은 글자를 가릴 수 없어 AI에게 보내지 않았습니다. 글자로 읽어 주세요.)";
    public static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static Masker() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    // 서명·암호문·식별자는 바꾸면 요청이 깨지고, 사람이 읽을 내용도 아니다.
    private static readonly HashSet<string> Opaque = new() { "signature", "encrypted_content", "encrypted_index", "encrypted_stdout", "id", "tool_use_id", "type", "role", "model", "cache_control", "media_type" };

    private string _task = "";
    private readonly Dictionary<(string Task, string Raw), string> _cache = new();
    private string _version = "";

    public int LastMasked { get; private set; }
    /// <summary>맨 끝 메시지의 가린 글.</summary>
    public string LastText { get; private set; } = "";
    /// <summary>가명 → 실제 값. 응답을 되돌릴 때 쓴다.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, string> Tokens { get; private set; } = new();
    private Detector? _detector;
    private VaultState? _seen;
    private int _tokenCount;
    private readonly HashSet<string> _learned = new();

    /// <summary>요청 JSON 을 가린 JSON 으로 바꾼다. 명단이 비어 있으면 거부한다.</summary>
    public byte[] MaskRequest(byte[] body, string task)
    {
        var root = JsonNode.Parse(body) as JsonObject ?? throw new DocumentException("요청 형식을 알 수 없습니다.");
        return vault.Fast(state =>
        {
            if (!state.Known.Any(e => Detector.IsPerson(e.Category)))
                throw new DocumentException("명단이 비어 있어 AI에게 보내지 않았습니다. Teaveloper 개인정보 가명처리기에서 명단을 먼저 등록해 주세요.");
            if (_seen != state) { _seen = state; Tokens = new(); _tokenCount = 0; _learned.Clear(); }

            foreach (var s in Strings(root["messages"])) Learn(s, state);
            _task = task;
            var version = state.Epoch + ":" + state.Known.Count;
            if (version != _version || _detector == null) { _cache.Clear(); _detector = new Detector(state); _version = version; }
            if (_cache.Count > 50_000) _cache.Clear();

            LastMasked = 0;
            var result = new JsonObject();
            foreach (var (key, value) in root)
                result[key] = key is "model" or "metadata" ? value?.DeepClone() : Walk(value, _detector, state, key);
            if ((result["messages"] as JsonArray)?.LastOrDefault() is JsonObject last && Str(last["role"]) != "assistant")
                LastText = string.Join("\n\n", Strings(last["content"]).Where(t => t.Length > 1 && !t.StartsWith("toolu_", StringComparison.Ordinal) && t is not ("text" or "tool_result" or "ephemeral")));
            else LastText = "";
            for (; _tokenCount < state.Entries.Count; _tokenCount++) Tokens[state.Entries[_tokenCount].Token] = state.Entries[_tokenCount].Value;
            AddGuide(result);
            return JsonSerializer.SerializeToUtf8Bytes(result, Json);
        });
    }

    private static void AddGuide(JsonObject root)
    {
        if (root["messages"] == null) return;
        var block = new JsonObject { ["type"] = "text", ["text"] = Guide };
        switch (root["system"])
        {
            case JsonArray a: a.Add(block); break;
            case JsonValue v: root["system"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = v.GetValue<string>() }, block); break;
            default: root["system"] = new JsonArray(block); break;
        }
    }

    private JsonNode? Walk(JsonNode? n, Detector d, VaultState state, string key)
    {
        switch (n)
        {
            case JsonObject o:
            {
                var type = o["type"] is JsonValue tv && tv.TryGetValue<string>(out var t) ? t : "";
                // 생각 블록은 모델이 가명으로 쓴 것이고 서명이 붙어 있다.
                if (type is "thinking" or "redacted_thinking") return o.DeepClone();
                if (type is "image" or "container_upload" || (o["source"] is JsonObject src && Str(src["type"]) is "base64" or "url" or "file"))
                    return new JsonObject { ["type"] = "text", ["text"] = Mask(Extract(o), d, state) };
                var r = new JsonObject();
                foreach (var (k, v) in o)
                {
                    // 이름표(k)에도 실명이 올 수 있다({"김민수": 90}).
                    var name = Mask(k, d, state);
                    // tool_use.input 안의 "id", "type" 은 API 필드가 아니라 내용이므로 가린다.
                    r[name] = key != "input" && Opaque.Contains(k) ? v?.DeepClone() : Walk(v, d, state, key == "input" ? "input" : k);
                }
                return r;
            }
            case JsonArray a:
            {
                var r = new JsonArray();
                foreach (var v in a) r.Add(Walk(v, d, state, key));
                return r;
            }
            case JsonValue v when v.TryGetValue<string>(out var s):
                // 첫 system 블록의 청구용 머리글은 원문 그대로여야 한다.
                return JsonValue.Create(s.StartsWith("x-anthropic-billing-header", StringComparison.Ordinal) ? s : Mask(s, d, state));
            case JsonValue v when key == "input" && v.GetValueKind() == JsonValueKind.Number:
            {
                var raw = v.ToJsonString();
                var masked = Mask(raw, d, state);
                return masked == raw ? v.DeepClone() : JsonValue.Create(masked);
            }
            default: return n?.DeepClone();
        }
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string Extract(JsonObject block)
    {
        if (Str(block["type"]) != "document" || Str(block["source"]?["type"]) != "base64" || Str(block["source"]?["media_type"]) != "application/pdf") return NoImage;
        try
        {
            using var pdf = PdfDocument.Open(Convert.FromBase64String(Str(block["source"]?["data"]) ?? ""));
            var text = string.Join("\n\n", pdf.GetPages().Select(p => string.Join(" ", p.GetWords().Select(w => w.Text))));
            return text.Trim().Length < 5 ? NoImage : "(PDF 의 글자만 옮겼습니다)\n" + text;
        }
        catch (Exception) { return NoImage; }
    }

    private static bool Wanted(Hit h) => h.Category != "표기";

    public string Mask(string raw, Detector d, VaultState state)
    {
        if (raw.Length < 2) return raw;
        if (_cache.TryGetValue((_task, raw), out var cached)) return cached;
        var text = Decode(Clean(raw), d);
        var sb = new StringBuilder(text);
        foreach (var h in d.Detect(text, false, weakAlways: false).Where(Wanted).Reverse())
        {
            sb.Remove(h.Start, h.Length).Insert(h.Start, state.Token(h, _task));
            LastMasked++;
        }
        var result = sb.ToString();
        return _cache[(_task, raw)] = result;
    }

    private static string Clean(string s) => Regex.Replace(s.Normalize(NormalizationForm.FormC), "[​-‏⁠﻿­]", "");

    // ── 글자가 다른 모양으로 들어온 경우 — 풀어 봐서 개인정보가 나오면 푼 글로 바꾼 뒤 가린다 ──

    private static readonly Regex Escapes = new(@"(?:\\{1,2}u[0-9a-fA-F]{4}){2,}", RegexOptions.Compiled);
    private static readonly Regex Percent = new(@"(?:%[0-9a-fA-F]{2}){4,}", RegexOptions.Compiled);
    private static readonly Regex Entities = new(@"(?:&#(?:x[0-9a-fA-F]{4}|\d{5});){2,}", RegexOptions.Compiled);
    private static readonly Regex Mojibake = new("[\u0080-ÿ]{4,}(?:[ -~]{0,3}[\u0080-ÿ]{2,})*", RegexOptions.Compiled);
    private static readonly Regex Base64 = new(@"[A-Za-z0-9+/_-]{16,}={0,2}", RegexOptions.Compiled);

    private static string Decode(string s, Detector d)
    {
        bool Pii(string t) => d.Detect(t, false, weakAlways: false).Any(Wanted);
        s = Escapes.Replace(s, m =>
        {
            var t = Regex.Replace(m.Value, @"\\{1,2}u([0-9a-fA-F]{4})", x => ((char)Convert.ToInt32(x.Groups[1].Value, 16)).ToString());
            return Pii(t) ? t : m.Value;
        });
        s = Entities.Replace(s, m => { var t = System.Net.WebUtility.HtmlDecode(m.Value); return Pii(t) ? t : m.Value; });
        s = Percent.Replace(s, m =>
        {
            var bytes = Convert.FromHexString(m.Value.Replace("%", ""));
            return Texts(bytes).FirstOrDefault(Pii) ?? m.Value;
        });
        s = Mojibake.Replace(s, m =>
        {
            byte[] bytes;
            try { bytes = Encoding.GetEncoding(28591, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetBytes(m.Value); }
            catch (EncoderFallbackException) { return m.Value; }
            return Texts(bytes).FirstOrDefault(Pii) ?? m.Value;
        });
        return Base64.Replace(s, m =>
        {
            var v = m.Value.TrimEnd('=').Replace('-', '+').Replace('_', '/');
            if (v.Length > 20_000) return m.Value;
            try { return Texts(Convert.FromBase64String(v.PadRight(v.Length + (4 - v.Length % 4) % 4, '='))).Any(Pii) ? "(가려짐: 부호화된 개인정보)" : m.Value; }
            catch (FormatException) { return m.Value; }
        });
    }

    private static IEnumerable<string> Texts(byte[] bytes)
    {
        foreach (var e in new[] { 65001, 949, 1200 })
        {
            string t;
            try { t = Encoding.GetEncoding(e, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(bytes); }
            catch (DecoderFallbackException) { continue; }
            yield return Clean(t);
        }
    }

    // ── 명단에 없던 사람: 추측하지 않는다. 명렬표와 '성명: 홍길동' 서식만 본다 ──

    private static readonly Regex Form = new(@"(?:성명|학생명|보호자명|담임|담임교사)\s?[:：]\s?([가-힣]{3})(?![가-힣])", RegexOptions.Compiled);
    private static readonly Regex Number = new(@"^\s*\d{1,6}[\t→]", RegexOptions.Compiled);
    private static readonly string[] Heads = { "성명", "이름", "학생명", "보호자", "학부모", "교사명", "담임" };

    private void Learn(string raw, VaultState state)
    {
        if (raw.Length < 5 || !_learned.Add(raw)) return;
        if (_learned.Count > 50_000) _learned.Clear();
        var s = Clean(raw);
        if (!Heads.Any(h => s.Contains(h, StringComparison.Ordinal))) return;
        foreach (Match m in Form.Matches(s))
            if (!state.Ignored.Contains(m.Groups[1].Value) && Engine.LooksLikeName(m.Groups[1].Value)) state.Register(Detector.RoleOf(m.Value), m.Groups[1].Value);
        var lines = s.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        // 줄 번호(cat -n)는 모든 줄에 붙어 있을 때만 떼어 낸다. 표의 '번호' 열과 헷갈리면 열이 밀려 이름을 놓친다.
        if (lines.All(l => l.Trim().Length == 0 || Number.IsMatch(l))) lines = lines.Select(l => Number.Replace(l, "")).ToList();
        foreach (var sep in new[] { '\t', '|', ',' })
        {
            // 표는 이어진 줄이다. 떨어진 줄을 한 표로 보지 않는다.
            var block = new List<string[]>();
            foreach (var l in lines.Append(""))
            {
                if (l.Contains(sep)) { block.Add(l.Split(sep).Select(c => c.Trim().Trim('"')).ToArray()); continue; }
                if (block.Count > 3) Engine.LearnStrict(block, state);
                block = new();
            }
        }
    }

    private static IEnumerable<string> Strings(JsonNode? n) => n switch
    {
        JsonObject o when Str(o["type"]) is "thinking" or "redacted_thinking" or "image" => Array.Empty<string>(),
        JsonObject o => o.Where(p => p.Key != "data").SelectMany(p => Strings(p.Value)),
        JsonArray a => a.SelectMany(Strings),
        JsonValue v when v.TryGetValue<string>(out var s) => new[] { s },
        _ => Array.Empty<string>(),
    };
}

/// <summary>응답의 가명을 교사 PC 에서 실제 값으로 되돌린다.</summary>
public sealed class Restorer(Func<string, string?> lookup)
{
    private static readonly HashSet<string> Local = new() { "Bash", "PowerShell", "BashOutput", "Read", "Write", "Edit", "MultiEdit", "NotebookEdit", "Glob", "Grep", "LS" };
    private static readonly Regex Network = new(@"https?:|ftp:|wss?:|\\\\[\w.]+\\|\b(curl|wget|Invoke-WebRequest|Invoke-RestMethod|iwr|irm|WebClient|HttpClient|Send-MailMessage|smtplib|requests|urllib|socket|nslookup|ping|ssh|scp|sftp|ftp|rclone|Start-BitsTransfer|certutil|git\s+push|gh)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    public Restorer(VaultState state) : this(state.Entries.ToDictionary(e => e.Token, e => e.Value).GetValueOrDefault) { }

    public string Text(string s) => Vault.TokenRe.Replace(s, m => VaultState.Lookup(lookup, m.Value) ?? m.Value);

    /// <summary>로컬 도구에만 실명을 준다. 웹·MCP·하위 에이전트와 통신이 낀 명령에는 가명을 그대로 둔다.</summary>
    public JsonNode? ToolInput(string tool, JsonNode? input)
    {
        if (!Local.Contains(tool)) return input;
        if (tool is "Bash" or "PowerShell" && Network.IsMatch(input?.ToJsonString(Masker.Json) ?? "")) return input;
        return Node(input);
    }

    private JsonNode? Node(JsonNode? n)
    {
        switch (n)
        {
            case JsonObject o: { var r = new JsonObject(); foreach (var (k, v) in o) r[k] = Node(v); return r; }
            case JsonArray a: { var r = new JsonArray(); foreach (var v in a) r.Add(Node(v)); return r; }
            case JsonValue v when v.TryGetValue<string>(out var s): return JsonValue.Create(Text(s));
            default: return n?.DeepClone();
        }
    }

    public byte[] Message(byte[] body)
    {
        var root = JsonNode.Parse(body);
        if (root?["content"] is JsonArray content)
            foreach (var b in content.OfType<JsonObject>())
                if ((string?)b["type"] == "text") b["text"] = Text((string?)b["text"] ?? "");
                else if ((string?)b["type"] == "tool_use") b["input"] = ToolInput((string?)b["name"] ?? "", b["input"])?.DeepClone();
        return JsonSerializer.SerializeToUtf8Bytes(root, Masker.Json);
    }
}

/// <summary>SSE 응답을 이벤트 단위로 되돌린다. 가명이 조각 사이에서 잘려도 이어 붙여 본다.</summary>
public sealed class StreamRestorer(Restorer restorer)
{
    private sealed class BlockState { public string Type = ""; public string Tool = ""; public string Tail = ""; public StringBuilder Json = new(); }
    private readonly Dictionary<int, BlockState> _blocks = new();

    /// <summary>이벤트 하나(빈 줄 앞까지)를 받아 내보낼 글을 돌려준다.</summary>
    public string Event(string raw)
    {
        var data = string.Join("\n", raw.Split('\n').Where(l => l.StartsWith("data:")).Select(l => l[5..].Trim()));
        if (data.Length == 0 || JsonNode.Parse(data) is not JsonObject o) return raw + "\n\n";
        var index = o["index"] is JsonValue iv && iv.TryGetValue<int>(out var i) ? i : -1;
        switch ((string?)o["type"])
        {
            case "content_block_start":
                _blocks[index] = new BlockState { Type = (string?)o["content_block"]?["type"] ?? "", Tool = (string?)o["content_block"]?["name"] ?? "" };
                return raw + "\n\n";
            case "content_block_delta" when _blocks.TryGetValue(index, out var b):
                if (b.Type == "text" && (string?)o["delta"]?["type"] == "text_delta")
                {
                    var text = b.Tail + (string?)o["delta"]!["text"];
                    var cut = text.LastIndexOf('[');
                    if (cut < 0 || text.Length - cut > 32 || text.IndexOf(']', cut) >= 0) cut = text.Length;
                    b.Tail = text[cut..];
                    return cut == 0 ? "" : Delta(index, "text_delta", "text", restorer.Text(text[..cut]));
                }
                if (b.Type == "tool_use" && (string?)o["delta"]?["type"] == "input_json_delta")
                {
                    b.Json.Append((string?)o["delta"]!["partial_json"]);
                    return "";
                }
                return raw + "\n\n";
            case "content_block_stop" when _blocks.Remove(index, out var b):
                var before = "";
                if (b.Tail.Length > 0) before = Delta(index, "text_delta", "text", restorer.Text(b.Tail));
                if (b.Json.Length > 0)
                {
                    var json = b.Json.ToString();
                    // 길이 제한으로 잘린 입력은 풀지 않고 그대로 넘긴다(가명 상태라 안전하다).
                    try { json = restorer.ToolInput(b.Tool, JsonNode.Parse(json))?.ToJsonString(Masker.Json) ?? json; }
                    catch (JsonException) { }
                    before = Delta(index, "input_json_delta", "partial_json", json);
                }
                return before + raw + "\n\n";
            default: return raw + "\n\n";
        }
    }

    private static string Delta(int index, string type, string field, string value) =>
        "event: content_block_delta\ndata: " + new JsonObject
        {
            ["type"] = "content_block_delta", ["index"] = index,
            ["delta"] = new JsonObject { ["type"] = type, [field] = value },
        }.ToJsonString(Masker.Json) + "\n\n";
}
