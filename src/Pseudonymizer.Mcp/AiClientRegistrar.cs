using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pseudonymizer.Mcp;

/// <summary>교사가 쓰는 AI 클라이언트 종류.</summary>
public enum AiClientKind
{
    ClaudeDesktop,
    VisualStudioCode,
    Cursor,
    GeminiCli,
}

/// <summary>등록 대상 AI 클라이언트 하나에 대한 정보.</summary>
/// <param name="Kind">클라이언트 종류.</param>
/// <param name="DisplayName">교사에게 보여줄 이름.</param>
/// <param name="ConfigPath">MCP 서버 목록이 들어 있는 설정 파일 경로.</param>
/// <param name="ServersProperty">서버 목록을 담는 JSON 속성 이름.</param>
/// <param name="RequiresTypeField">항목에 "type": "stdio" 가 필요한지 여부.</param>
/// <param name="IsInstalled">이 PC 에 설치된 것으로 보이는지 여부.</param>
public sealed record AiClientTarget(
    AiClientKind Kind,
    string DisplayName,
    string ConfigPath,
    string ServersProperty,
    bool RequiresTypeField,
    bool IsInstalled);

/// <summary>등록 결과.</summary>
/// <param name="Target">대상 클라이언트.</param>
/// <param name="Changed">설정 파일이 실제로 바뀌었는지 여부.</param>
/// <param name="Succeeded">등록에 성공했는지 여부.</param>
/// <param name="Message">교사에게 보여줄 설명.</param>
public sealed record AiClientRegistrationResult(
    AiClientTarget Target,
    bool Changed,
    bool Succeeded,
    string Message);

/// <summary>
/// 이 앱을 교사 PC 의 AI 클라이언트에 MCP 서버로 등록합니다.
/// 기존 설정을 지우지 않고 서버 항목만 끼워 넣으며, 바꾸기 전에 .bak 백업을 남깁니다.
/// </summary>
public static class AiClientRegistrar
{
    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        // 설정 파일에 주석이나 뒤따르는 쉼표가 있어도 읽을 수 있게 합니다(VS Code, Gemini CLI).
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        // 한글 경로가 \uXXXX 로 깨져 보이지 않도록 합니다.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>현재 실행 중인 exe 의 경로. 단일 파일로 배포해도 올바른 값을 돌려줍니다.</summary>
    public static string ExecutablePath =>
        Environment.ProcessPath ?? throw new InvalidOperationException("실행 파일 경로를 확인할 수 없습니다.");

    /// <summary>
    /// 이 PC 에서 등록 가능한 AI 클라이언트 목록을 찾습니다.
    /// </summary>
    /// <param name="appDataOverride">테스트용 %APPDATA% 대체 경로.</param>
    /// <param name="userProfileOverride">테스트용 사용자 폴더 대체 경로.</param>
    public static IReadOnlyList<AiClientTarget> Discover(
        string? appDataOverride = null,
        string? userProfileOverride = null)
    {
        var appData = appDataOverride
            ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var userProfile = userProfileOverride
            ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        return new[]
        {
            Build(AiClientKind.ClaudeDesktop, "Claude Desktop",
                Path.Combine(appData, "Claude"), "claude_desktop_config.json",
                serversProperty: "mcpServers", requiresTypeField: false),

            Build(AiClientKind.VisualStudioCode, "VS Code (Copilot)",
                Path.Combine(appData, "Code", "User"), "mcp.json",
                serversProperty: "servers", requiresTypeField: true,
                // Code\User 는 항상 있으므로 상위 Code 폴더로 설치를 판단합니다.
                installMarker: Path.Combine(appData, "Code")),

            Build(AiClientKind.Cursor, "Cursor",
                Path.Combine(userProfile, ".cursor"), "mcp.json",
                serversProperty: "mcpServers", requiresTypeField: false),

            Build(AiClientKind.GeminiCli, "Gemini CLI",
                Path.Combine(userProfile, ".gemini"), "settings.json",
                serversProperty: "mcpServers", requiresTypeField: false),
        };
    }

    private static AiClientTarget Build(
        AiClientKind kind,
        string displayName,
        string configDirectory,
        string fileName,
        string serversProperty,
        bool requiresTypeField,
        string? installMarker = null)
        => new(
            kind,
            displayName,
            Path.Combine(configDirectory, fileName),
            serversProperty,
            requiresTypeField,
            Directory.Exists(installMarker ?? configDirectory));

    /// <summary>
    /// 대상 클라이언트의 설정 파일에 이 앱을 MCP 서버로 등록합니다.
    /// </summary>
    public static AiClientRegistrationResult Register(AiClientTarget target, string? executablePath = null)
    {
        var exePath = executablePath ?? ExecutablePath;

        try
        {
            JsonObject root;

            if (File.Exists(target.ConfigPath))
            {
                var text = File.ReadAllText(target.ConfigPath);

                if (string.IsNullOrWhiteSpace(text))
                {
                    root = new JsonObject();
                }
                else if (JsonNode.Parse(text, documentOptions: ReadOptions) is JsonObject parsed)
                {
                    root = parsed;
                }
                else
                {
                    return Failure(target,
                        $"{target.DisplayName} 설정 파일의 형식을 알 수 없어 건드리지 않았습니다.\n" +
                        $"아래 JSON 을 직접 넣어 주세요: {target.ConfigPath}");
                }
            }
            else
            {
                root = new JsonObject();
            }

            if (root[target.ServersProperty] is not JsonObject servers)
            {
                servers = new JsonObject();
                root[target.ServersProperty] = servers;
            }

            var entry = BuildServerEntry(exePath, target.RequiresTypeField);

            // 이미 같은 내용으로 등록돼 있으면 파일을 건드리지 않습니다.
            if (servers[McpServerRunner.ServerName] is JsonObject existing &&
                JsonNode.DeepEquals(existing, entry))
            {
                return new AiClientRegistrationResult(target, Changed: false, Succeeded: true,
                    $"{target.DisplayName}: 이미 등록되어 있습니다.");
            }

            servers[McpServerRunner.ServerName] = entry;

            Directory.CreateDirectory(Path.GetDirectoryName(target.ConfigPath)!);

            // 원본 백업 — 병합 과정에서 주석은 보존되지 않으므로 되돌릴 수 있게 남깁니다.
            if (File.Exists(target.ConfigPath))
                File.Copy(target.ConfigPath, target.ConfigPath + ".bak", overwrite: true);

            File.WriteAllText(target.ConfigPath, root.ToJsonString(WriteOptions) + Environment.NewLine);

            return new AiClientRegistrationResult(target, Changed: true, Succeeded: true,
                $"{target.DisplayName}: 등록했습니다. {target.DisplayName} 를 완전히 종료한 뒤 다시 실행하세요.");
        }
        catch (Exception ex)
        {
            return Failure(target, $"{target.DisplayName}: 등록 실패 — {ex.Message}");
        }
    }

    /// <summary>
    /// 이 앱이 대상 클라이언트에 이미 등록돼 있는지 확인합니다(설정 파일을 바꾸지 않습니다).
    /// </summary>
    public static bool IsRegistered(AiClientTarget target)
    {
        try
        {
            if (!File.Exists(target.ConfigPath)) return false;

            return JsonNode.Parse(File.ReadAllText(target.ConfigPath), documentOptions: ReadOptions)
                is JsonObject root
                && root[target.ServersProperty] is JsonObject servers
                && servers[McpServerRunner.ServerName] is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>설정 파일에서 이 앱의 등록을 제거합니다.</summary>
    public static AiClientRegistrationResult Unregister(AiClientTarget target)
    {
        try
        {
            if (!File.Exists(target.ConfigPath))
                return new AiClientRegistrationResult(target, Changed: false, Succeeded: true,
                    $"{target.DisplayName}: 등록된 적이 없습니다.");

            if (JsonNode.Parse(File.ReadAllText(target.ConfigPath), documentOptions: ReadOptions) is not JsonObject root ||
                root[target.ServersProperty] is not JsonObject servers ||
                !servers.Remove(McpServerRunner.ServerName))
            {
                return new AiClientRegistrationResult(target, Changed: false, Succeeded: true,
                    $"{target.DisplayName}: 등록된 적이 없습니다.");
            }

            File.Copy(target.ConfigPath, target.ConfigPath + ".bak", overwrite: true);
            File.WriteAllText(target.ConfigPath, root.ToJsonString(WriteOptions) + Environment.NewLine);

            return new AiClientRegistrationResult(target, Changed: true, Succeeded: true,
                $"{target.DisplayName}: 연결을 해제했습니다.");
        }
        catch (Exception ex)
        {
            return Failure(target, $"{target.DisplayName}: 해제 실패 — {ex.Message}");
        }
    }

    /// <summary>
    /// 자동 등록이 안 되는 AI 를 쓰는 교사가 직접 붙여넣을 수 있는 JSON 조각.
    /// </summary>
    public static string BuildManualSnippet(bool requiresTypeField = false, string? executablePath = null)
    {
        var servers = new JsonObject
        {
            [McpServerRunner.ServerName] = BuildServerEntry(executablePath ?? ExecutablePath, requiresTypeField),
        };
        var root = new JsonObject { ["mcpServers"] = servers };
        return root.ToJsonString(WriteOptions);
    }

    private static JsonObject BuildServerEntry(string exePath, bool requiresTypeField)
    {
        var entry = new JsonObject();

        // VS Code 는 항목에 전송 방식을 명시해야 합니다.
        if (requiresTypeField) entry["type"] = "stdio";

        entry["command"] = exePath;
        entry["args"] = new JsonArray(McpServerRunner.ModeArgument);
        return entry;
    }

    private static AiClientRegistrationResult Failure(AiClientTarget target, string message)
        => new(target, Changed: false, Succeeded: false, message);
}
