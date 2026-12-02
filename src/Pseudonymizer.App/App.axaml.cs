using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Pseudonymizer.Core;
using Pseudonymizer.Gateway;

namespace Pseudonymizer.App;

public class App : Application
{
    public const string TrayArgument = "--tray";
    public static EventWaitHandle? ShowSignal { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var engine = new Engine(new Vault(), new Workspace());
            var gateway = new GatewayServer(engine.Vault);
            string? error = null;
            try { gateway.StartAsync().GetAwaiter().GetResult(); }
            catch (Exception ex) { error = ex.Message; }

            var window = new MainWindow(engine, gateway, error);
            // 창을 닫아도 관문은 계속 돈다. 끝내려면 트레이의 '종료'.
            window.Closing += (_, e) => { if (!window.Exiting) { e.Cancel = true; window.Hide(); } };
            void Show() { window.Show(); window.WindowState = WindowState.Normal; window.Activate(); }

            var menu = new NativeMenu();
            var open = new NativeMenuItem("열기");
            open.Click += (_, _) => Show();
            var quit = new NativeMenuItem("종료 (AI 연결이 끊깁니다)");
            async void Quit() { if (window.Exiting) return; window.Exiting = true; await gateway.DisposeAsync(); desktop.Shutdown(); }
            quit.Click += (_, _) => Quit();
            menu.Add(open); menu.Add(quit);
            var tray = new TrayIcon { Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://TeaveloperPseudonymizer/Assets/app.ico"))), ToolTipText = "Teaveloper 개인정보 가명처리기", Menu = menu };
            tray.Clicked += (_, _) => Show();
            TrayIcon.SetIcons(this, new TrayIcons { tray });

            if (ShowSignal is { } signal)
                new Thread(() => { while (signal.WaitOne()) Dispatcher.UIThread.Post(Show); }) { IsBackground = true }.Start();
            // 새 판을 받아 실행하면 그쪽이 사본을 바꿔 끼우려고 끄라고 알린다.
            if (OperatingSystem.IsWindows())
            {
                var stop = new EventWaitHandle(false, EventResetMode.AutoReset, Autostart.QuitEventName);
                new Thread(() => { stop.WaitOne(); Dispatcher.UIThread.Post(Quit); }) { IsBackground = true }.Start();
            }
            if (desktop.Args?.Contains(TrayArgument) != true) Show();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
