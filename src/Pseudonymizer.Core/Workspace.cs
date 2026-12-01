using System.Security.Cryptography;

namespace Pseudonymizer.Core;

/// <summary>원본·AI작업·실명복원 세 폴더. AI에게는 가운데 폴더만 보인다.</summary>
public sealed class Workspace
{
    public const string RootVariable = "TEAVELOPER_PSEUDONYMIZER_ROOT";
    public string Root { get; }
    public string Originals => Path.Combine(Root, "1_원본");
    public string Shared => Path.Combine(Root, "2_AI작업");
    public string Restored => Path.Combine(Root, "3_실명복원");

    public Workspace(string? root = null)
    {
        var custom = root ?? Environment.GetEnvironmentVariable(RootVariable);
        Root = Path.GetFullPath(!string.IsNullOrWhiteSpace(custom) ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Teaveloper Pseudonymizer"));
        foreach (var d in new[] { Originals, Shared, Restored }) Directory.CreateDirectory(d);
    }

    /// <summary>AI가 준 이름을 AI작업 폴더 안의 파일로 바꾼다. 폴더 구분자·링크는 거부한다.</summary>
    public string InShared(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || name.StartsWith('.'))
            throw new DocumentException("파일 이름만 쓸 수 있습니다(폴더 경로 불가).");
        var full = Path.Combine(Shared, name);
        if (File.Exists(full) && new FileInfo(full).LinkTarget != null) throw new DocumentException("바로 가기(링크) 파일은 열 수 없습니다.");
        return full;
    }

    public static string Unique(string path)
    {
        if (!File.Exists(path)) return path;
        for (var i = 2; ; i++)
        {
            var p = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} ({i}){Path.GetExtension(path)}");
            if (!File.Exists(p)) return p;
        }
    }

    public static string Hash(string path) { using var s = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(s)); }
}
