using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pseudonymizer.Gateway;

/// <summary>Claude Code 사용자 설정의 env 에 관문 주소를 넣고 뺀다. 교사가 단추를 눌렀을 때만.</summary>
public static class GatewayInstaller
{
    private const string Base = "ANTHROPIC_BASE_URL";
    private static readonly JsonDocumentOptions Read = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions Write = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string SettingsPath(string? home = null) =>
        Path.Combine(home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json");
    public static string Url(int port) => $"http://127.0.0.1:{port}";

    private static Dictionary<string, string> Extras(int port) => new()
    {
        [Base] = Url(port),
        // 관문을 거치지 않는 부가 통신(의견 보내기·오류 보고·통계)을 끈다.
        ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1",
        ["DISABLE_TELEMETRY"] = "1",
        ["DISABLE_ERROR_REPORTING"] = "1",
        ["DISABLE_FEEDBACK_COMMAND"] = "1",
        ["NO_PROXY"] = "127.0.0.1,localhost", // 학교 프록시로 원문이 나가지 않게
    };

    public static bool IsInstalled(string path, int port = GatewayServer.DefaultPort)
    {
        try { return (string?)Load(path)["env"]?[Base] == Url(port); }
        catch (Exception) { return false; }
    }

    public static void Install(string path, string dataDir, int port = GatewayServer.DefaultPort)
    {
        var root = Load(path);
        if (root["env"] != null && root["env"] is not JsonObject) throw new InvalidDataException("설정의 env 형식을 알 수 없어 건드리지 않았습니다.");
        var env = root["env"] as JsonObject ?? new JsonObject();
        root["env"] = env;
        if (env[Base] != null && (string?)env[Base] != Url(port)) throw new InvalidDataException("이미 다른 관문(ANTHROPIC_BASE_URL)이 설정되어 있어 건드리지 않았습니다.");
        foreach (var cloud in new[] { "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY" })
            if (env[cloud] != null || Environment.GetEnvironmentVariable(cloud) != null) throw new InvalidDataException($"{cloud} 를 쓰고 있어 관문을 거치지 않습니다. 연결하지 않았습니다.");
        if (env["NO_PROXY"] is JsonValue np && !((string?)np ?? "").Contains("127.0.0.1")) throw new InvalidDataException("설정의 NO_PROXY 에 127.0.0.1 을 추가한 뒤 다시 시도해 주세요.");
        var added = new List<string>();
        foreach (var (k, v) in Extras(port)) if (env[k] == null) { env[k] = v; added.Add(k); }
        if (added.Count > 0)
        {
            var known = Added(dataDir);
            File.WriteAllText(Record(dataDir), JsonSerializer.Serialize(known.Union(added)));
        }
        Store(path, root);
    }

    public static void Uninstall(string path, string dataDir, int port = GatewayServer.DefaultPort)
    {
        if (!File.Exists(path)) return;
        var root = Load(path);
        if (root["env"] is JsonObject env)
        {
            // 우리가 넣었고 그 뒤로 바뀌지 않은 것만 뺀다.
            var ours = Extras(port);
            foreach (var k in Added(dataDir)) if (ours.TryGetValue(k, out var v) && (string?)env[k] == v) env.Remove(k);
            if (env.Count == 0) root.Remove("env");
        }
        Store(path, root);
        File.Delete(Record(dataDir));
    }

    private static string Record(string dir) => Path.Combine(dir, "gateway-env.json");
    private static List<string> Added(string dir) => File.Exists(Record(dir)) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Record(dir))) ?? new() : new();
    private static JsonObject Load(string path) => !File.Exists(path) || string.IsNullOrWhiteSpace(File.ReadAllText(path)) ? new JsonObject()
        : JsonNode.Parse(File.ReadAllText(path), documentOptions: Read) as JsonObject ?? throw new InvalidDataException("설정 파일의 형식을 알 수 없습니다.");

    private static void Store(string path, JsonObject root)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Copy(path, path + ".teaveloper.bak", overwrite: true);
        File.WriteAllText(path, root.ToJsonString(Write) + "\n");
    }
}
