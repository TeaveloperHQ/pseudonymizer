using Avalonia;
using Pseudonymizer.Mcp;

namespace Pseudonymizer.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (McpServerRunner.IsRequested(args)) return McpServerRunner.RunAsync(args).GetAwaiter().GetResult();
        // 내려받은 exe 를 실행했으면 복사해 둔 사본으로 넘긴다(항상 켜 두기).
        if (Autostart.Handoff(args)) return 0;
        // 두 번째로 실행하면 먼저 떠 있는 쪽에 창을 열라고 알리고 물러난다.
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, OperatingSystem.IsWindows() ? @"Local\TeaveloperPseudonymizer.Show" : null, out var first);
        if (!first) { show.Set(); return 0; }
        App.ShowSignal = show;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
