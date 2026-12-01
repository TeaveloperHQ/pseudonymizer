using Avalonia;
using Pseudonymizer.Mcp;

namespace Pseudonymizer.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (McpServerRunner.IsRequested(args)) return McpServerRunner.RunAsync(args).GetAwaiter().GetResult();
        // 두 번째로 실행하면 먼저 떠 있는 쪽에 창을 열라고 알리고 물러난다.
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, OperatingSystem.IsWindows() ? @"Local\TeaveloperPseudonymizer.Show" : null, out var first);
        if (!first) { show.Set(); return 0; }
        App.ShowSignal = show;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
