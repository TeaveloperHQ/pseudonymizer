using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Pseudonymizer.Core;

namespace Pseudonymizer.App;

/// <summary>
/// 항상 켜 두기 — 이 컴퓨터에 복사해 둔 사본을 로그인할 때 트레이로 켠다(수업 메모 도구와 같은 방식).
/// 관리자 권한이 필요 없는 현재 사용자 항목만 쓴다. 처음 실행하면 켜진 상태로 시작한다.
/// </summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string SettingKey = @"Software\Teaveloper\Pseudonymizer";
    private const string Name = "TeaveloperPseudonymizer";
    public const string QuitEventName = @"Local\TeaveloperPseudonymizer.Quit";

    public static string Target => SelfInstall.DefaultTarget(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    private static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Teaveloper 가명처리기.lnk");

    public static bool Enabled => OperatingSystem.IsWindows() && Setting() != 0;

    /// <summary>
    /// Program.Main 에서 맨 먼저 부른다. 내려받은 exe 를 실행했으면 사본을 최신으로 맞추고 사본을 켠 뒤 true(이 프로세스는 끝낸다).
    /// 무엇이든 실패하면 false — 이 exe 가 그대로 돌아 보호는 이어진다.
    /// </summary>
    public static bool Handoff(string[] args)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var self = Environment.ProcessPath;
            var step = SelfInstall.Plan(self, Target, Enabled);
            if (step == SelfInstall.Step.RunHere) return false;
            if (step == SelfInstall.Step.ReplaceAndLaunch) { StopTarget(); SelfInstall.Copy(self!, Target); }
            Register();
            var psi = new ProcessStartInfo(Target) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Target)! };
            foreach (var a in args) psi.ArgumentList.Add(a);
            Process.Start(psi);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>보호 탭의 '항상 켜 두기'.</summary>
    public static void Set(bool on)
    {
        if (!OperatingSystem.IsWindows()) return;
        using (var k = Registry.CurrentUser.CreateSubKey(SettingKey)) k.SetValue("AlwaysOn", on ? 1 : 0, RegistryValueKind.DWord);
        if (!on) { using var run = Registry.CurrentUser.CreateSubKey(RunKey); run.DeleteValue(Name, false); return; }
        var self = Environment.ProcessPath!;
        if (!SelfInstall.SamePath(self, Target) && !(File.Exists(Target) && SelfInstall.SameFile(self, Target))) { StopTarget(); SelfInstall.Copy(self, Target); }
        Register();
    }

    [SupportedOSPlatform("windows")]
    private static int Setting()
    {
        using var k = Registry.CurrentUser.OpenSubKey(SettingKey);
        return k?.GetValue("AlwaysOn") is int v ? v : 1;
    }

    [SupportedOSPlatform("windows")]
    private static void Register()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) k.SetValue(Name, $"\"{Target}\" {App.TrayArgument}");
        MakeShortcut();
    }

    /// <summary>복사해 둔 사본이 돌고 있으면 끄라고 알리고, 끝나지 않으면 끝낸다. 바꿔 끼우려면 파일이 풀려야 한다.</summary>
    [SupportedOSPlatform("windows")]
    private static void StopTarget()
    {
        var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Target))
            .Where(p => { try { return p.Id != Environment.ProcessId && SelfInstall.SamePath(p.MainModule?.FileName ?? "", Target); } catch (Exception) { return false; } }).ToList();
        if (running.Count == 0) return;
        try { using var quit = EventWaitHandle.OpenExisting(QuitEventName); quit.Set(); } catch (Exception) { }
        foreach (var p in running)
            using (p)
                try { if (!p.WaitForExit(8000)) { p.Kill(); p.WaitForExit(5000); } } catch (Exception) { }
    }

    /// <summary>시작 메뉴 바로가기. 마우스 오른쪽 → '작업 표시줄에 고정' 할 수 있다.</summary>
    [SupportedOSPlatform("windows")]
    private static void MakeShortcut()
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            var shell = Activator.CreateInstance(shellType)!;
            var sc = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { Shortcut })!;
            void Put(string prop, string val) => sc.GetType().InvokeMember(prop, System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { val });
            Put("TargetPath", Target);
            Put("WorkingDirectory", Path.GetDirectoryName(Target)!);
            Put("Description", "Teaveloper 개인정보 가명처리기 — AI로 나가는 개인정보를 가명으로");
            sc.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
        }
        catch (Exception) { /* 바로가기가 없어도 자동 실행은 된다 */ }
    }
}
