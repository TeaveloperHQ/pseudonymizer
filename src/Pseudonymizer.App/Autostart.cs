using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Pseudonymizer.App;

/// <summary>로그인할 때 트레이로 시작. 관리자 권한이 필요 없는 현재 사용자 항목만 쓴다.</summary>
public static class Autostart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "TeaveloperPseudonymizer";

    public static bool Enabled => OperatingSystem.IsWindows() && Get() != null;
    public static void Set(bool on) { if (OperatingSystem.IsWindows()) Write(on); }

    [SupportedOSPlatform("windows")]
    private static object? Get() { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue(Name); }

    [SupportedOSPlatform("windows")]
    private static void Write(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key);
        if (on) k.SetValue(Name, $"\"{Environment.ProcessPath}\" {App.TrayArgument}");
        else k.DeleteValue(Name, false);
    }
}
