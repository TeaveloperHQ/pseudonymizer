using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Pseudonymizer.Core;
using Pseudonymizer.Gateway;
using Pseudonymizer.Mcp;

namespace Pseudonymizer.App;

public class MainWindow : Window
{
    private readonly Engine _engine;
    private readonly GatewayServer _gateway;
    private readonly string? _error;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
    private readonly TextBlock _headline = new() { Foreground = Brushes.White, FontSize = 14 };
    private readonly ContentControl _page = new();
    private readonly TabControl _tabs = new() { Padding = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock _seen = new() { FontWeight = FontWeight.SemiBold };
    public bool Exiting { get; set; }

    public MainWindow(Engine engine, GatewayServer gateway, string? error)
    {
        _engine = engine; _gateway = gateway; _error = error;
        Title = "Teaveloper · 개인정보 가명처리기";
        Width = 980; Height = 700; MinWidth = 760; MinHeight = 520;
        FontFamily = new FontFamily("Malgun Gothic, Noto Sans CJK KR, Nanum Gothic, sans-serif");
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://TeaveloperPseudonymizer/Assets/app.ico")));

        var header = new Border
        {
            Background = (IBrush)Application.Current!.FindResource("TeavelBrandGradient")!, Padding = new Thickness(24, 16),
            Child = new DockPanel
            {
                Children =
                {
                    Dock(new LineIcon { Kind = "shield", Stroke = Brushes.White, Width = 34, Height = 34, Margin = new Thickness(0, 0, 14, 0) }, Avalonia.Controls.Dock.Left),
                    new StackPanel { Spacing = 2, Children = { new TextBlock { Text = "개인정보 가명처리기", Foreground = Brushes.White, FontSize = 22, FontWeight = FontWeight.Bold }, _headline } },
                },
            },
        };
        _tabs.Items.Add(Tab("shield", "보호", Protect));
        _tabs.Items.Add(Tab("eye", "AI가 보는 내용", Seen));
        _tabs.Items.Add(Tab("users", "명단", Roster));
        _tabs.Items.Add(Tab("edit", "빠른 가명", Quick));
        _tabs.Items.Add(Tab("file", "문서 사본", Files));
        _tabs.Items.Add(Tab("info", "정보", Info));
        _tabs.SelectionChanged += (_, e) => { if (e.Source == _tabs) Reload(); };
        Content = new DockPanel
        {
            Children =
            {
                Dock(header, Avalonia.Controls.Dock.Top),
                Dock(new Border { Classes = { "card" }, CornerRadius = new CornerRadius(0), Padding = new Thickness(24, 10), Child = _status }, Avalonia.Controls.Dock.Bottom),
                new Border { Margin = new Thickness(18, 8), Child = _tabs },
            },
        };
        Say("준비됨");
        Reload();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => Head();
        timer.Start();
    }

    public void Select(int i) { _tabs.SelectedIndex = i; Reload(); }

    // ── 공통 ──

    private static T Dock<T>(T c, Dock side) where T : Control { DockPanel.SetDock(c, side); return c; }
    private static TabItem Tab(string icon, string text, Func<Control> build) => new()
    {
        Tag = build,
        Header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new LineIcon { Kind = icon }, new TextBlock { Text = text, FontSize = 16, VerticalAlignment = VerticalAlignment.Center } } },
    };
    private static Border Card(params Control[] rows)
    {
        var p = new StackPanel { Spacing = 10 };
        p.Children.AddRange(rows);
        return new Border { Classes = { "card" }, Padding = new Thickness(18), Child = p };
    }
    private static Control Page(params Control[] cards)
    {
        var p = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 12, 12) };
        p.Children.AddRange(cards);
        return new ScrollViewer { Content = p, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }
    private static TextBlock H(string s) => new() { Text = s, FontSize = 16, FontWeight = FontWeight.SemiBold };
    private static TextBlock P(string s) => new() { Text = s, TextWrapping = TextWrapping.Wrap, Classes = { "muted" }, LineHeight = 21 };
    private static StackPanel Row(params Control[] c) { var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }; p.Children.AddRange(c); return p; }
    private Button Btn(string text, string cls, Func<Task> act)
    {
        var b = new Button { Content = text, Classes = { cls }, Padding = new Thickness(16, 8) };
        b.Click += async (_, _) =>
        {
            b.IsEnabled = false;
            try { await act(); }
            catch (DocumentException ex) { Say(ex.Message, true); }
            catch (Exception ex) { Say($"처리하지 못했습니다: {ex.Message}", true); }
            finally { b.IsEnabled = true; }
        };
        return b;
    }
    private Button Btn(string text, string cls, Action act) => Btn(text, cls, () => { act(); return Task.CompletedTask; });
    private void Say(string s, bool bad = false) { _status.Text = s; _status.Foreground = (IBrush)Application.Current!.FindResource(bad ? "TeavelDangerBrush" : "TeavelInkMutedBrush")!; }
    private void Reload() { if (_tabs.SelectedItem is TabItem { Tag: Func<Control> build } t) { try { t.Content = build(); } catch (Exception ex) { t.Content = P($"열 수 없습니다: {ex.Message}"); } } Head(); }
    private int People() => _engine.Vault.Read().Known.Count(e => Detector.IsPerson(e.Category));
    private void Head()
    {
        _seen.Text = "마지막으로 지나간 요청: " + (_gateway.LastRequest?.ToString("HH:mm:ss") ?? "아직 없음");
        try
        {
            _headline.Text = _error != null ? "관문을 열지 못했습니다. AI 연결이 차단된 상태입니다."
                : People() == 0 ? "명단이 비어 있습니다. 명단을 넣기 전에는 AI로 아무것도 보내지 않습니다."
                : !GatewayInstaller.IsInstalled(GatewayInstaller.SettingsPath()) ? "Claude Code 가 연결되지 않았습니다. 지금은 가리지 않고 나갑니다."
                : $"관문 켜짐 · 명단 {People()}명 · 지금까지 {_gateway.Masked:N0}곳을 가렸습니다";
        }
        catch (Exception) { _headline.Text = "가명 대응표를 열 수 없습니다. AI 연결이 차단된 상태입니다."; }
    }
    private async Task<IReadOnlyList<string>> Pick(string title, string? folder = null, bool many = true)
    {
        var start = folder == null ? null : await StorageProvider.TryGetFolderFromPathAsync(folder);
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = many, SuggestedStartLocation = start,
            FileTypeFilter = new[] { new FilePickerFileType("문서") { Patterns = Document.Extensions.Select(e => "*" + e).ToList() } } });
        return files.Select(f => f.TryGetLocalPath()).Where(p => p != null).Select(p => p!).ToList();
    }
    private void OpenFolder(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    private async Task<bool> Confirm(string message, string yes)
    {
        var w = new Window { Title = "확인", Width = 440, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false, FontFamily = FontFamily };
        w.Content = new StackPanel { Margin = new Thickness(24), Spacing = 18, Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            Row(Btn(yes, "primary", () => w.Close(true)), Btn("취소", "outline", () => w.Close(false))) } };
        return await w.ShowDialog<bool>(this);
    }

    // ── 보호 ──

    private Control Protect()
    {
        (_seen.Parent as Panel)?.Children.Remove(_seen);
        var path = GatewayInstaller.SettingsPath();
        var on = GatewayInstaller.IsInstalled(path);
        var auto = new CheckBox { Content = "항상 켜 두기 — 로그인하면 작업 표시줄 트레이에서 저절로 켜집니다", IsChecked = Autostart.Enabled, IsEnabled = OperatingSystem.IsWindows() };
        auto.IsCheckedChanged += (_, _) =>
        {
            try
            {
                Autostart.Set(auto.IsChecked == true);
                if (auto.IsChecked == true) Say("항상 켜 둡니다. 이 컴퓨터에 복사해 두고 로그인할 때마다 트레이에서 켭니다. 시작 메뉴의 'Teaveloper 가명처리기'를 작업 표시줄에 고정할 수 있습니다.");
                else Say("껐습니다. 다음 로그인부터는 직접 켜야 하며, 꺼져 있는 동안 Claude Code 는 AI에 연결되지 않습니다.", true);
            }
            catch (Exception ex) { Say($"바꾸지 못했습니다: {ex.Message}", true); }
        };
        var clients = new StackPanel { Spacing = 8 };
        foreach (var c in AiClientRegistrar.Discover())
        {
            var reg = c.IsInstalled && AiClientRegistrar.IsRegistered(c);
            var add = Btn(reg ? "다시 연결" : "연결", "outline", () => { var r = AiClientRegistrar.Register(c); Reload(); Say(r.Message, !r.Succeeded); });
            var del = Btn("해제", "outline", () => { var r = AiClientRegistrar.Unregister(c); Reload(); Say(r.Message, !r.Succeeded); });
            add.IsEnabled = c.IsInstalled; del.IsEnabled = reg;
            clients.Children.Add(Row(new TextBlock { Text = c.DisplayName, Width = 170, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = !c.IsInstalled ? "설치되지 않음" : reg ? "연결됨" : "연결 안 됨", Width = 110, Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center }, add, del));
        }
        return Page(
            Card(H("Claude Code 보호"),
                P("AI로 나가는 요청 전체를 이 컴퓨터에서 먼저 가립니다. 한글(COM)·엑셀·명령·붙여넣기 등 어떤 방법으로 읽었든 같습니다. 이 프로그램이 꺼져 있으면 요청이 나가지 않습니다."),
                new TextBlock { Text = on ? "설정됨" : "연결 안 됨 — 지금은 가리지 않고 나갑니다", FontWeight = FontWeight.SemiBold, Foreground = (IBrush)Application.Current!.FindResource(on ? "TeavelSuccessBrush" : "TeavelDangerBrush")! },
                _seen,
                P("Claude 데스크톱 앱은 이 설정을 따르지 않아 보호되지 않습니다. 터미널이나 VS Code 의 Claude Code 를 쓰고, 첫 질문 뒤에 '마지막으로 지나간 요청' 시각이 바뀌는지 꼭 확인해 주세요."),
                Row(Btn(on ? "다시 연결" : "연결", "primary", () => { GatewayInstaller.Install(path, _engine.Vault.Dir); Reload(); Say("연결했습니다. Claude Code 를 모두 닫고 다시 실행해 주세요."); }),
                    Btn("연결 해제", "outline", async () => { if (!await Confirm("연결을 해제하면 개인정보가 가려지지 않고 AI로 나갑니다. 해제할까요?", "해제")) return; GatewayInstaller.Uninstall(path, _engine.Vault.Dir); Reload(); Say("해제했습니다. 이제 가려지지 않습니다.", true); })),
                auto),
            Card(H("다른 AI (보조 방식)"),
                P("아래 AI는 요청 자체를 가릴 수 없습니다. '문서 사본' 탭에서 만든 가명 문서만 읽도록 연결합니다. 이 AI에 직접 붙여넣거나 첨부한 내용은 가려지지 않습니다."), clients));
    }

    // ── AI가 보는 내용 ──

    private Control Seen()
    {
        var cards = new List<Control>();
        var history = _gateway.History.Items;
        var list = new List<Control> { H("실제로 나간 내용"), P(history.Count == 0 ? "아직 없습니다." : "AI에게는 이렇게 보였습니다. 최근 것만 보이고 프로그램을 끄면 사라집니다."), Row(Btn("새로 고침", "outline", Reload)) };
        foreach (var s in history.Take(10))
            list.Add(new Expander { HorizontalAlignment = HorizontalAlignment.Stretch, Header = $"{s.Time:HH:mm:ss} · 이 대화에서 가린 곳 {s.Masked}",
                Content = new TextBox { Text = s.Text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 220 } });
        cards.Add(Card(list.ToArray()));
        return Page(cards.ToArray());
    }

    // ── 명단 ──

    private Control Roster()
    {
        var entries = _engine.Vault.Read().Known;
        var box = new TextBox { AcceptsReturn = true, Height = 110, Watermark = "한 줄에 하나씩" };
        var role = new ComboBox { ItemsSource = Detector.Kinds, SelectedIndex = 0, Width = 120 };
        var list = new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 170, IsVisible = false, Text = string.Join("\n", entries.Select(e => $"{e.Category}\t{e.Value}")) };
        return Page(
            Card(H($"등록된 항목 {entries.Count}개"),
                P(string.Join(" · ", entries.GroupBy(e => e.Category).Select(g => $"{g.Key} {g.Count()}"))),
                P("명단은 이 컴퓨터에 암호화해 두며, 이 Windows 계정으로만 열립니다. 명단에 있는 사람은 어디에 나와도 가립니다."),
                Row(Btn("명단 파일 넣기", "primary", async () => { var n = 0; foreach (var f in await Pick("명단 파일")) n += _engine.ImportRoster(f); Reload(); Say(n > 0 ? $"{n}개를 등록했습니다." : "새로 등록한 것이 없습니다. '이름'·'학번' 같은 제목 칸이 있는지 확인해 주세요.", n == 0); }),
                    Btn("보기 / 숨기기", "outline", () => { list.IsVisible = !list.IsVisible; }),
                    Btn("전체 비우기", "dangerText", async () => { if (!await Confirm("명단과 가명 대응표를 모두 지웁니다. 이미 만든 가명 문서는 실명으로 되돌릴 수 없게 됩니다.", "모두 지우기")) return; _engine.Vault.Reset(); Reload(); Say("비웠습니다."); })),
                list),
            Card(H("직접 넣기"), Row(new TextBlock { Text = "구분", VerticalAlignment = VerticalAlignment.Center }, role), box,
                Row(Btn("등록", "outline", () =>
                {
                    var kind = Detector.Kinds[Math.Max(0, role.SelectedIndex)];
                    var names = Lines(box.Text, kind != "기타");
                    _engine.Vault.Update(s => { foreach (var n in names) s.Add(kind, n); });
                    Reload(); Say($"{names.Count}개를 등록했습니다.");
                }), Btn("빼기", "outline", async () =>
                {
                    var names = Lines(box.Text, Detector.Kinds[Math.Max(0, role.SelectedIndex)] != "기타");
                    if (names.Count == 0 || !await Confirm($"{string.Join(", ", names.Take(10))}\n명단에서 빼면 앞으로 가리지 않습니다. 잘못 들어간 말일 때만 쓰세요.", "빼기")) return;
                    var n = _engine.Vault.Update(s => names.Count(s.Remove));
                    Reload(); Say(n > 0 ? $"{n}개를 뺐습니다." : "명단에 없는 말입니다.", n == 0);
                }))));
    }

    // 사람은 쉼표로도 나눈다. '기타'는 주소처럼 쉼표가 든 말도 있어 줄로만 나눈다.
    private static List<string> Lines(string? text, bool comma) =>
        (text ?? "").Split(comma ? new[] { '\n', ',' } : new[] { '\n' }).Select(s => Detector.Normalize(s).Trim()).Where(s => s.Length >= 2).Distinct().ToList();

    // ── 빠른 가명 ──

    private Control Quick()
    {
        var src = new TextBox { AcceptsReturn = true, Height = 170, TextWrapping = TextWrapping.Wrap, Watermark = "글을 붙여넣으세요" };
        var dst = new TextBox { AcceptsReturn = true, Height = 170, TextWrapping = TextWrapping.Wrap, IsReadOnly = true };
        return Page(Card(H("글 바꾸기"), P("웹 브라우저의 AI처럼 관문을 쓸 수 없는 곳에 붙여넣을 글을 만듭니다. 복사하기 전에 결과를 눈으로 확인해 주세요."), src,
            Row(Btn("가명으로", "primary", () =>
                {
                    var found = 0;
                    dst.Text = _engine.Vault.Update(s =>
                    {
                        var t = Detector.Normalize(src.Text ?? "");
                        foreach (var c in new Detector(s).Discover(t, s).Where(c => c.Sure)) s.Register(c.Role, c.Name);
                        var d = new Detector(s);
                        found = d.Detect(t, false).Count;
                        return d.Mask(t, s, s.Manual(), false);
                    });
                    Say($"{found}곳을 가렸습니다. 명단에 없는 이름이 남지 않았는지 확인해 주세요.");
                }),
                Btn("실명으로", "outline", () => { dst.Text = Vault.Restore(_engine.Vault.Read(), src.Text ?? ""); Say("실명으로 되돌렸습니다. AI에 붙여넣지 마세요.", true); }),
                Btn("결과 복사", "outline", async () => { if (Clipboard != null) await Clipboard.SetTextAsync(dst.Text ?? ""); Say("복사했습니다."); })), dst));
    }

    // ── 문서 사본 ──

    private Control Files()
    {
        (_page.Parent as Panel)?.Children.Remove(_page);
        _page.Content = null;
        return Page(
            Card(H("가명 사본 만들기"), P("xlsx · docx · pptx · hwpx · csv · txt · pdf(글자만). 확인한 사본만 AI에게 보입니다."),
                Row(Btn("문서 고르기", "primary", async () => { var f = await Pick("가명 사본을 만들 문서", _engine.Workspace.Originals, false); if (f.Count > 0) Review(f[0]); }),
                    Btn("새 작업", "outline", () => { _engine.Vault.Update(s => s.NewManual()); Say("다음 사본부터 새 가명을 씁니다. 함께 분석할 문서는 같은 작업에서 만들어 주세요."); }),
                    Btn("AI작업 폴더", "outline", () => OpenFolder(_engine.Workspace.Shared)))),
            _page,
            Card(H("실명으로 되돌리기"), P("AI가 만든 결과의 가명을 실제 이름으로 바꿔 '3_실명복원' 폴더에 저장합니다."),
                Row(Btn("문서 고르기", "outline", async () =>
                {
                    foreach (var f in await Pick("실명으로 되돌릴 문서", _engine.Workspace.Shared)) { var r = _engine.Restore(f); Say($"{r.Replaced}곳을 되돌렸습니다. {string.Join(" ", r.Notes)}"); }
                }), Btn("실명복원 폴더", "outline", () => OpenFolder(_engine.Workspace.Restored)))));
    }

    public void Review(string path)
    {
        var p = _engine.Analyze(path);
        var boxes = p.Candidates.Select(c => (c, new CheckBox { Content = $"{c.Name} ({c.Role})", IsChecked = c.Sure, Margin = new Thickness(0, 0, 14, 0) })).ToList();
        var wrap = new WrapPanel();
        foreach (var (_, b) in boxes) wrap.Children.Add(b);
        List<Candidate> Accepted() => boxes.Where(b => b.Item2.IsChecked == true).Select(b => b.c).ToList();
        var preview = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 190 };
        var go = Btn("사본 만들기", "primary", () => { var r = _engine.Convert(path, Accepted()); _page.Content = null; Say($"{r.Replaced}곳을 가린 사본을 만들었습니다: {Path.GetFileName(r.OutputPath)} {string.Join(" ", r.Notes)}"); });
        var ok = new CheckBox { Content = "미리보기에서 실명이 남지 않은 것을 확인했습니다" };
        go.IsEnabled = false;
        ok.IsCheckedChanged += (_, _) => go.IsEnabled = ok.IsChecked == true;
        void Draw() { preview.Text = _engine.Analyze(path, Accepted()).Masked; ok.IsChecked = false; }
        foreach (var (_, b) in boxes) b.IsCheckedChanged += (_, _) => Draw();
        Draw();
        _page.Content = Card(H("확인"), P(p.Counts.Count == 0 ? "찾은 개인정보가 없습니다." : "찾은 것: " + string.Join(" · ", p.Counts.Select(x => $"{x.Key} {x.Value}"))),
            P(boxes.Count == 0 ? "명단에 없는 이름 후보는 없습니다." : "명단에 없는 이름 후보입니다. 사람 이름이면 체크해 주세요."), wrap, preview, ok, Row(go));
    }

    // ── 정보 ──

    private Control Info() => Page(
        Card(H("가리지 못하는 것"),
            P("· 명단에 없는 이름\n· 보통말과 같은 이름을 성 없이 쓴 것(지원, 하늘)\n· 명단에 '기타'로 넣지 않은 별명·메일 주소\n· 이름 없이 사람을 알아볼 수 있는 사연(건강·가정사 등)\n· 이 관문을 거치지 않는 AI에 직접 붙여넣거나 첨부한 내용\n· AI가 실행한 인터넷 통신 프로그램이 직접 보내는 파일\n그림·스캔은 글자를 가릴 수 없어 AI에게 보내지 않습니다.")),
        Card(H("가명처리는 익명처리가 아닙니다"),
            P("대응표가 있으면 되돌릴 수 있으므로 법에서는 여전히 개인정보로 봅니다. 학교의 개인정보 처리 방침을 함께 지켜 주세요.")),
        Card(H("보관 위치"), P($"작업 폴더: {_engine.Workspace.Root}\n대응표(암호화): {_engine.Vault.Dir}"), P("MIT License © 2026 TeaveloperHQ")));
}
