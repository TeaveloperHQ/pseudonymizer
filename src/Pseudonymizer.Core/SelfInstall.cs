using System.Security.Cryptography;

namespace Pseudonymizer.Core;

/// <summary>
/// '항상 켜 두기': 내려받은 exe 를 고정 위치에 복사해 두고 그 사본을 로그인 자동 실행에 쓴다.
/// 다운로드 폴더를 정리하거나 새 버전을 받아도 자동 실행이 끊기지 않게 한다(끊기면 Claude Code 가 연결되지 않는다).
/// 레지스트리·바로가기·프로세스는 App 이 맡고, 여기는 어떻게 할지 정하고 파일만 다룬다.
/// </summary>
public static class SelfInstall
{
    public enum Step
    {
        /// <summary>이 exe 가 그대로 돈다.</summary>
        RunHere,
        /// <summary>복사해 둔 사본이 같은 판이라 그것을 켜고 이 exe 는 물러난다.</summary>
        Launch,
        /// <summary>사본이 없거나 다른 판이라 이 exe 로 바꾼 뒤 켠다.</summary>
        ReplaceAndLaunch,
    }

    public static string DefaultTarget(string localAppData) =>
        Path.Combine(localAppData, "Programs", "TeaveloperPseudonymizer", "TeaveloperPseudonymizer.exe");

    public static Step Plan(string? self, string target, bool alwaysOn)
    {
        if (!alwaysOn || string.IsNullOrEmpty(self) || SamePath(self, target)) return Step.RunHere;
        // 개발 중 'dotnet 앱.dll' 로 띄운 것은 복사하지 않는다.
        if (Path.GetFileNameWithoutExtension(self).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return Step.RunHere;
        return File.Exists(target) && SameFile(self, target) ? Step.Launch : Step.ReplaceAndLaunch;
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static bool SameFile(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var x = File.OpenRead(a);
        using var y = File.OpenRead(b);
        return SHA256.HashData(x).AsSpan().SequenceEqual(SHA256.HashData(y));
    }

    /// <summary>
    /// 내용만 복사한다. File.Copy 는 '인터넷에서 받은 파일' 표시(Zone.Identifier)까지 옮겨 로그인할 때마다 경고가 뜰 수 있다.
    /// 다 쓴 뒤에 바꿔 끼우므로 도중에 실패해도 예전 사본은 남는다.
    /// </summary>
    public static void Copy(string self, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var tmp = target + ".new";
        using (var from = File.OpenRead(self))
        using (var to = File.Create(tmp)) from.CopyTo(to);
        File.Move(tmp, target, overwrite: true);
    }
}
