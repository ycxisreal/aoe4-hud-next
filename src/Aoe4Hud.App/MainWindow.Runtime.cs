using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Aoe4Hud.Core;
using Frame = Aoe4Hud.Core.Frame;

namespace Aoe4Hud.App;

public partial class MainWindow
{
    private readonly SpeechQueue speaker = new();
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private CancellationTokenSource? running, fetching;
    private Hud? hud;
    private string shortcut = "控制台";
    private Match? match;
    private string? lastAlert;
    private long alertUntil, lastTimeSeen;
    private bool calibrating, configuring, inGame;
    private string? lastValid;
    private nint window;
    private const int KeyId = 308;

    // 主窗口持有全局热键。抢占失败时提供备用组合及控制台入口。
    private void RegisterKeys(object? sender, EventArgs e)
    {
        window = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(window).AddHook(HandleMessage);
        if (RegisterHotKey(window, KeyId, 0x4001, 0x57)) shortcut = "Alt + W";
        else if (RegisterHotKey(window, KeyId, 0x4005, 0x57)) shortcut = "Alt + Shift + W";
        else Status.Text = "热键被占用，请从控制台切换悬浮窗锁定。";
    }

    // 标定中不接收穿透切换，防止悬浮窗遮住框选区域。
    private nint HandleMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x312 && wParam == KeyId && !calibrating && !configuring && IsEnabled)
        {
            if (hud?.IsVisible != true) ShowHud();
            ToggleLock();
            handled = true;
        }
        return 0;
    }

    // 根据当前配置显示或复用悬浮窗。
    private void ShowHud()
    {
        if (hud == null)
        {
            hud = new Hud(HudAction);
            hud.Closed += (_, _) => { hud = null; HudButton.Content = "显示悬浮窗"; };
        }
        hud.Layout(workspace.Settings);
        if (!hud.IsVisible) hud.Show();
        hud.SetLocked(workspace.Settings.Locked, shortcut);
        hud.ShowTeams(match, MatchStatus.Text);
        HudButton.Content = "悬浮窗  ⌄";
        Report();
    }

    // 控制台保留隐藏和解锁入口，热键不可用时仍能操作。
    private void HudClick(object sender, RoutedEventArgs e)
    {
        if (hud?.IsVisible != true) { ShowHud(); return; }
        var menu = new ContextMenu();
        var toggle = new MenuItem { Header = workspace.Settings.Locked ? "解锁悬浮窗" : "锁定悬浮窗" };
        toggle.Click += (_, _) => ToggleLock();
        var hide = new MenuItem { Header = "隐藏悬浮窗" };
        hide.Click += (_, _) => HideHud();
        menu.Items.Add(toggle);
        menu.Items.Add(hide);
        menu.PlacementTarget = HudButton;
        menu.IsOpen = true;
    }

    // 隐藏不停止识别。
    private void HideHud()
    {
        hud?.Hide();
        HudButton.Content = "显示悬浮窗";
    }

    // 切换当前窗口的鼠标穿透。
    private void ToggleLock()
    {
        workspace.Settings.Locked = !workspace.Settings.Locked;
        hud?.SetLocked(workspace.Settings.Locked, shortcut);
        if (!dirty) Save();
    }

    // 悬浮窗与控制台调用同一组操作。
    private void HudAction(string command)
    {
        if (calibrating || configuring) return;
        switch (command)
        {
            case "main": Restore(); break;
            case "run": ToggleRun(this, new()); break;
            case "wizard": WizardClick(this, new()); break;
            case "match": RefreshMatch(false); break;
            case "lock": ToggleLock(); break;
            case "options": OptionsClick(this, new()); break;
            case "close": Restore(); Close(); break;
            case "help":
                var answer = MessageBox.Show(hud!, $"用 {shortcut} 切换锁定。锁定时鼠标直接操作游戏。\n\n标定  ·  依次框选游戏数字\n刷新  ·  查询最近对局\n设置  ·  玩家、识别、语音与窗口\n控制台  ·  管理方案与提醒\n\n打开作者的 GitHub 主页？",
                    "使用帮助", MessageBoxButton.YesNo);
                if (answer == MessageBoxResult.Yes)
                {
                    try { Process.Start(new ProcessStartInfo("https://github.com/ycxisreal") { UseShellExecute = true }); }
                    catch (Win32Exception ex) { Info(ex.Message); }
                }
                break;
        }
    }

    // 第二次启动或从悬浮窗返回控制台。
    internal void Restore()
    {
        if (calibrating) return;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    // 生成不与现有方案冲突的名称。
    private string Unique(string name)
    {
        var result = name;
        for (var i = 2; workspace.Profiles.Any(p => p.Name.Equals(result, StringComparison.OrdinalIgnoreCase)); i++)
            result = $"{name} {i}";
        return result;
    }

    // 在按钮下展开创建菜单。
    private void OpenMenu(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.ContextMenu.PlacementTarget = button;
        button.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        button.ContextMenu.IsOpen = true;
    }

    // 旧工作区可以随时新增完整预设，保留原有规则。
    private void StandardProfile(object sender, RoutedEventArgs e)
    {
        var profile = Workspace.Create().Profiles[0];
        profile.Name = Unique("标准布局");
        AddProfile(profile);
    }

    // 仅导入标定，不读取旧服务地址和其他运行选项。
    private void ImportProfile(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "aoe4-hud"),
            FileName = "aoe4-hud.json", Filter = "旧版标定文件|*.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        try { AddProfile(Presets.Import(File.ReadAllText(dialog.FileName), Unique("旧版布局"))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            InvalidOperationException or KeyNotFoundException or JsonException or FormatException)
        { Info($"无法导入，请检查旧版标定和屏幕签名。\n{ex.Message}"); }
    }

    // 加入列表并切换会话。
    private void AddProfile(Profile profile)
    {
        workspace.Profiles.Add(profile);
        RefreshProfiles();
        ProfileList.SelectedItem = profile;
    }

    // 恢复原布局或保存预览设置。
    private void OptionsClick(object sender, RoutedEventArgs e)
    {
        var old = workspace.Settings;
        var visible = hud?.IsVisible == true;
        configuring = true;
        try
        {
            var dialog = new Options(old, p =>
            {
                if (hud?.IsVisible != true) ShowHud();
                hud?.Layout(p);
            }) { Owner = WindowState == WindowState.Minimized && visible ? hud : this };
            if (dialog.Owner == hud) dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            if (dialog.ShowDialog() == true)
            {
                // 设置打开期间查询可能刚刚补全姓名，将新名称带回同一玩家的草稿。
                if (old.PlayerId == dialog.Draft.PlayerId && match?.Allies.FirstOrDefault(p => p.Self) is { } self)
                    dialog.Draft.Remember(self.Name);
                workspace.Settings = dialog.Draft;
                if (old.PlayerId != dialog.Draft.PlayerId || (inGame && match == null))
                {
                    CancelMatch();
                    if (inGame) RefreshMatch(true);
                    else UpdateMatch(null, "玩家已切换，点击刷新查询。");
                }
                dirty = true;
                Save();
                speaker.Stop();
                if (running != null && (old.Hz != dialog.Draft.Hz || old.OcrFolder != dialog.Draft.OcrFolder)) Restart();
            }
        }
        finally
        {
            configuring = false;
            if (visible) ShowHud();
            else HideHud();
        }
    }

    // 批量标定入口。
    private void WizardClick(object sender, RoutedEventArgs e)
    {
        if (Current.Variables.Count == 0) { Info("请先添加变量。"); return; }
        CalibrateScreen(new CalibrationWindow(Current), null);
    }

    // 标定期间暂停采集和播报，确认后只应用对应方案的数据。
    private void CalibrateScreen(CalibrationWindow selector, Variable? item)
    {
        bool resume = running != null, visible = hud?.IsVisible == true;
        var state = WindowState;
        calibrating = true;
        Stop();
        HideHud();
        Hide();
        try
        {
            if (selector.ShowDialog() != true) return;
            Current.Screen = ScreenReader.Signature;
            if (item != null) ReplaceVariable(item with { Area = selector.Result });
            else
            {
                Current.Variables.Clear();
                Current.Variables.AddRange(selector.Draft);
                Changed();
                Save();
            }
        }
        finally
        {
            calibrating = false;
            Show();
            WindowState = state;
            if (visible) ShowHud();
            if (resume) Start();
        }
    }

    // 启动时自动打开悬浮窗。
    private void ToggleRun(object sender, RoutedEventArgs e)
    {
        if (running != null) Stop();
        else if (Start()) ShowHud();
    }

    // 修改方案时使旧令牌立即失效，重新加载不可变数据快照。
    private void Restart()
    {
        Stop();
        Start();
    }

    // 未标定方案不启动空采集。
    internal bool Start()
    {
        if (Current.Variables.All(v => v.Area == null))
        {
            Status.Text = "请先框选区域，或用「新建」导入旧版标定。";
            hud?.Report(false, Status.Text, null);
            return false;
        }
        running = new();
        Events.Items.Clear();
        LiveStatus.Text = "识别器启动中";
        Report();
        RunLoop(Current.Copy(Current.Name), workspace.Settings, running.Token);
        return true;
    }

    // 采集、裁剪和 OCR 全部在后台运行，界面更新通过调度器串行交付。
    private async void RunLoop(Profile profile, Preferences settings, CancellationToken token)
    {
        try
        {
            await Task.Run(async () =>
            {
                using var reader = new ScreenReader(settings.OcrFolder);
                using var capture = openCapture();
                var recognition = new Recognition(profile);
                using var ticker = new PeriodicTimer(TimeSpan.FromSeconds(1d / settings.Hz));
                do
                {
                    token.ThrowIfCancellationRequested();
                    Dictionary<Guid, Scan> scans;
                    try
                    {
                        scans = capture.Read(reader, profile, token);
                    }
                    catch (Win32Exception) { scans = []; }
                    var frame = recognition.Push(scans, Environment.TickCount64);
                    await Dispatcher.InvokeAsync(() => { if (!token.IsCancellationRequested) Receive(frame, capture.Method); });
                } while (await ticker.WaitForNextTickAsync(token));
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            Stop();
            Status.Text = "识别停止 · " + ex.Message;
            hud?.Report(false, Status.Text, null);
            Info(Status.Text);
        }
    }

    // 每次停止都清空读数、队列及待处理的自动请求。
    internal void Stop()
    {
        running?.Cancel();
        running?.Dispose();
        running = null;
        inGame = false;
        CancelMatch();
        speaker.Stop();
        lastAlert = lastValid = null;
        foreach (var row in rows) row.Update(null);
        LiveStatus.Text = "识别已停止";
        Report();
    }

    // 计时稳定后刷新对局，文字和语音共享同一组命中记录。
    private void Receive(Frame frame, string method)
    {
        foreach (var row in rows) row.Update(frame);
        if (frame.Values.Count > 0) lastValid = frame.Stamp.ToString("HH:mm:ss");
        var clock = frame.Timer is int n ? $"{n/60:00}:{n%60:00}   ·   " : "";
        LiveStatus.Text = frame.Scans.Count == 0 ? "抓屏失败，正在重试" :
            $"{method}   ·   {clock}有效 {frame.Values.Count}/{frame.Scans.Count}   ·   最近读数 {lastValid ?? "—"}";
        if (frame.NewGame)
        {
            speaker.Stop();
            lastAlert = null;
            Events.Items.Clear();
        }
        if (frame.Timer.HasValue && (frame.NewGame || !inGame)) RefreshMatch(true);
        if (inGame && !frame.Timer.HasValue && lastTimeSeen + 6000 < Environment.TickCount64) CancelMatch();
        if (frame.Timer.HasValue) lastTimeSeen = Environment.TickCount64;
        inGame = frame.Timer.HasValue || (inGame && lastTimeSeen + 6000 >= Environment.TickCount64);
        foreach (var rule in frame.Alerts)
        {
            Events.Items.Insert(0, $"{frame.Stamp:HH:mm:ss}     {rule.Message}");
            if (Events.Items.Count > 100) Events.Items.RemoveAt(100);
            if (workspace.Settings.Speech && speaker.Say(workspace.Settings, rule.Message) is { } error)
                Status.Text = error;
        }
        if (frame.Alerts.Length > 0)
        {
            lastAlert = string.Join("   ·   ", frame.Alerts.Select(a => a.Message));
            alertUntil = Environment.TickCount64 + 6000;
        }
        Report();
    }

    // 将同一运行状态同步到两个窗口。
    private void Report()
    {
        RunButton.Content = running == null ? "▶   开始识别" : "■   停止识别";
        hud?.Report(running != null, $"{Current.Name}    ·    {LiveStatus.Text}",
            Environment.TickCount64 < alertUntil ? lastAlert : null);
    }

    // 手动刷新即使没有计时也可用。
    private void RefreshClick(object sender, RoutedEventArgs e) => RefreshMatch(false);

    // 取消当前对局的请求与延时重试。
    private void CancelMatch()
    {
        fetching?.Cancel();
        fetching?.Dispose();
        fetching = null;
    }

    // 请求代次由取消令牌隔离，网络故障不会终止采集。
    private async void RefreshMatch(bool automatic)
    {
        CancelMatch();
        fetching = new();
        var token = fetching.Token;
        if (automatic) UpdateMatch(null, "正在查询当前对局…");
        try
        {
            await new MatchClient(http, TimeProvider.System).Refresh(workspace.Settings.PlayerId, automatic,
                (data, status) => { if (!token.IsCancellationRequested) UpdateMatch(data, status); }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    // 同步游戏窗口与控制台，自动补全玩家历史。
    private void UpdateMatch(Match? data, string status)
    {
        match = data;
        MatchStatus.Text = status;
        hud?.ShowTeams(data, status);
        Teams.Text = "";
        if (data == null) return;
        Teams.Text = data.Kind + "\n" + string.Join("\n", data.Allies.Concat(data.Opponents)
            .Select(p => $"{(data.Allies.Contains(p) ? "我方" : "对手")}    {p.Name}    {p.RatingLabel}    {p.MmrLabel}    {p.Record}"));
        if (data.Allies.FirstOrDefault(p => p.Self) is not { } player) return;
        var options = workspace.Settings;
        if (options.PlayerId != player.Id || options.History.Find(p => p.Id == player.Id)?.Name == player.Name) return;
        options.Remember(player.Name);
        if (!dirty) Save();
    }

    // 窗口关闭后释放系统热键及所有后台任务。
    private void Release(object? sender, EventArgs e)
    {
        Stop();
        UnregisterHotKey(window, KeyId);
        http.Dispose();
        hud?.Close();
    }

    // 默认组合键与备用组合键只在控制台存活期间注册。
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd, int id);
}
