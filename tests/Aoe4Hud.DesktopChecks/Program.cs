using Aoe4Hud.App;
using Aoe4Hud.Core;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Text.Json;
using Color = System.Drawing.Color;
using Font = System.Drawing.Font;
using Size = System.Windows.Size;
using Region = Aoe4Hud.Core.Region;

internal static class Program
{
    // 仅在内存生成测试画面，真实主屏检查只确认可抓取及尺寸。
    [STAThread]
    private static void Main(string[] args)
    {
        // 只在显式要求时联网预生成标准方案的晓晓原速短句。
        if (args.FirstOrDefault(a => a.StartsWith("--bake=")) is string bake)
        {
            var path = Directory.CreateDirectory(bake[7..]).FullName;
            var settings = new Preferences();
            foreach (var rule in Workspace.Create().Profiles[0].Rules)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                var bytes = EdgeSpeech.Synthesize(rule.Message, settings.EdgeVoice, 0, timeout.Token).GetAwaiter().GetResult();
                File.WriteAllBytes(Path.Combine(path, EdgeSpeech.ClipName(rule.Message)), bytes);
                Console.WriteLine($"{rule.Message}   {bytes.Length}");
            }
            return;
        }
        using (var screen = ScreenReader.Capture())
            Check($"{screen.Width}×{screen.Height}" == ScreenReader.Signature, "主屏采集 " + ScreenReader.Signature);
        var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "aoe4-hud", "aoe4-hud.json");
        using var reader = new ScreenReader("");
        if (args.Contains("--legacy") && File.Exists(legacy))
        {
            var imported = Presets.Import(File.ReadAllText(legacy), "旧版");
            Check(imported.Variables.Count(v => v.Area != null) == 12 && imported.Variables[10].Area == imported.Variables[11].Area,
                "旧版 11 个框映射到 12 个变量 " + imported.Screen);
            if (args.Contains("--fixtures"))
            {
                using var sample = new Bitmap("../../FrontEnd/aoe4-hud/docs/images/标定.png");
                var result = reader.Read(sample, imported, default);
                int?[] actual = imported.Variables.Select(v => result[v.Id].Parse(v.Format)).ToArray();
                Check(actual.SequenceEqual(new int?[] { 100000,100000,100000,100000,null,null,null,null,null,9,7,10 }),
                    "旧标定截图的库存、时间和人口正确，遮挡项未知");
            }
        }
        if (args.Contains("--online"))
        {
            using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var cancel = new CancellationTokenSource();
            Match? current = null;
            try
            {
                new MatchClient(client,TimeProvider.System).Refresh("1270139", MatchQuery.Startup, (m, status) =>
                {
                    current = m;
                    Console.WriteLine(status);
                    cancel.Cancel();
                }, cancel.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { }
            Check(current != null && current.Allies.Any(p => p.Self), "AoE4World 在线读取与分组");
        }
        foreach (var gpu in new[] { true, false })
        {
            using var capture = new CaptureSession(gpu);
            var probe = Workspace.Create().Profiles[0];
            probe.Variables[0] = probe.Variables[0] with { Area = new Region(0, 0, 0.005, 0.01) };
            Check(capture.Read(reader, probe, default).Count == 1, "实际采集 " + capture.Method);
        }
        using var image = new Bitmap(600, 120);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.FromArgb(24, 37, 52));
            using var font = new Font("Arial", 22, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            g.DrawString("1250", font, Brushes.White, 10, 4);
            g.DrawString("09:42", font, Brushes.White, 10, 44);
            g.DrawString("38/40", font, Brushes.White, 10, 84);
        }
        var profile = Workspace.Create().Profiles[0];
        foreach (int i in new[] { 0, 9, 10, 11 })
            profile.Variables[i] = profile.Variables[i] with { Area = new Region(0, Math.Clamp(i-8,0,2)/3d, 0.17, 1/3d) };
        var scans = reader.Read(image, profile, default);
        Console.WriteLine(string.Join(" ", scans.Values));
        int[] expected = [1250, 582, 38, 40];
        int k = 0;
        foreach (var v in profile.Variables.Where(v => v.Area != null))
            Check(scans[v.Id].Parse(v.Format) == expected[k++], v.Name);
        foreach (var sample in new[] {"0", "1", "3", "7", "12", "200", "980", "12345"})
        {
            using (var g = Graphics.FromImage(image))
            {
                g.Clear(Color.FromArgb(24, 37, 52));
                using var font = new Font("Arial", 21, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
                g.DrawString(sample, font, Brushes.White, 9, 6);
            }
            var test = reader.Read(image, profile, default)[profile.Variables[0].Id];
            Check(test.Parse(ReadFormat.Integer) == int.Parse(sample), $"库存或人数 {sample}");
        }
        if (args.Contains("--ui")) Desktop(args);
    }

    private sealed class ImageSource : IFrameSource
    {
        private readonly Bitmap bitmap = new(600,120);
        public string Method => "回放";

        // 两个数字模拟两种资源位置，复用实际 Tesseract 和应用调度器。
        public Dictionary<Guid, Scan> Read(ScreenReader reader, Profile profile, CancellationToken token)
        {
            using (var g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.FromArgb(24, 37, 52));
                using var font = new Font("Arial", 22, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
                g.DrawString("1250", font, Brushes.White, 10, 4);
                g.DrawString("315", font, Brushes.White, 10, 44);
            }
            return reader.Read(bitmap, profile, token);
        }

        // 会话结束后立即回收回放画面。
        public void Dispose() => bitmap.Dispose();
    }

    // 实时从第一方案切换到第二方案，检查试算、读数和提醒没有串用。
    private static void Replay(string temp)
    {
        var state = Workspace.Create();
        state.Settings.Speech = false;
        state.Settings.Hz = 2;
        for (int i = 0; i < 2; i++)
        {
            var p = state.Profiles[i];
            var v = p.Variables[0];
            p.Variables[0] = v with { Area = new Region(0, i/3d, 0.17, 1/3d) };
            p.Rules.Clear();
            p.Rules.Add(new Rule(v.Id, "==", i == 0 ? 1250 : 315, "布局" + i, true) { Hold = 1 });
        }
        var w = new MainWindow(new WorkspaceStore(Path.Combine(temp,"replay.json")), state, () => new ImageSource());
        Check(w.Start(), "启动连续识别");
        for (int i = 0; i < 2; i++)
        {
            w.ProfileList.SelectedIndex = i;
            var limit = Environment.TickCount64 + 6000;
            while (w.Events.Items.Count == 0 && Environment.TickCount64 < limit)
            {
                w.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(20);
            }
            Check(w.Events.Items.Count == 1 && w.Events.Items[0].ToString()!.EndsWith("布局" + i), "连续采集到规则触发 " + i);
        }
        w.Stop();
        Check(w.LiveStatus.Text == "识别已停止", "停止识别");
    }

    // 只向测试控制台发送已注册的热键消息，避免对其他应用发送键盘输入。
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, int msg, nint wParam, nint lParam);

    private sealed class MatchTransport(params string[] responses) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        // 使用已结束的对局测试启动时的请求、阵容展示和历史姓名回填。
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add(request.RequestUri!.PathAndQuery);
            var body = responses.Length == 0
                ? """{"kind":"rm_1v1","teams":[[{"profile_id":12,"name":"当前玩家"}],[{"profile_id":34}]]}"""
                : responses[Math.Min(Requests.Count - 1, responses.Length - 1)];
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(body) });
        }
    }

    private sealed class TimerSource : IFrameSource
    {
        private readonly string[] times = ["01:04", "01:05", "", "00:15", "00:16", "00:17", "00:18", "00:02", "00:03"];
        private int index;
        public string Method => "计时回放";

        // 回放短暂结算画面、下一局和再次重开，最后停在第三局。
        public Dictionary<Guid, Scan> Read(ScreenReader reader, Profile profile, CancellationToken token)
        {
            var timer = profile.Variables.First(v => v.Format == ReadFormat.Timer);
            return new() { [timer.Id] = new(times[Math.Min(index++, times.Length - 1)], 99) };
        }

        // 内存数据源无需释放采集设备。
        public void Dispose() { }
    }

    // 经由真实调度器、控制台和 HUD 验证自动查询次数与旧阵容过滤。
    private static void VerifyRematch(string temp)
    {
        var model = Workspace.Create();
        model.Settings.PlayerId = "12";
        model.Settings.Hz = 2;
        model.Settings.Speech = false;
        var p = model.Profiles[0];
        p.Variables[9] = p.Variables[9] with { Area = new Region(0, 0, 0.1, 0.1) };
        // 启动快照与首局相同，第三局接口仍停留在第二局。
        string Game(int id) => JsonSerializer.Serialize(new { game_id = id, kind = "rm_1v1", ongoing = true,
            teams = new[] { 12, id }.Select(n => new[] { new { profile_id = n, name = $"玩家{n}", rating = 1300, mmr = 1400 } }) });
        var http = new MatchTransport(Game(100), Game(100), Game(101), Game(101));
        var console = new MainWindow(new WorkspaceStore(Path.Combine(temp, "rematch.json")), model, () => new TimerSource(), http);
        console.StartDesktop();
        var hud = Application.Current.Windows.OfType<Hud>().Single();
        hud.Run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var deadline = Environment.TickCount64 + 9000;
        // 等到指定计时帧已在界面显示，避免只检查后台识别结果。
        void WaitForTime(string time)
        {
            while (!console.LiveStatus.Text.Contains($"计时回放   ·   {time}") && Environment.TickCount64 < deadline)
            {
                console.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(10);
            }
            if (!console.LiveStatus.Text.Contains($"计时回放   ·   {time}")) throw new TimeoutException($"未收到计时帧 {time}");
        }
        WaitForTime("01:05");
        Check(http.Requests.Count == 2 && console.Teams.Text.Contains("玩家100"), "首局与启动快照相同仍展示");
        WaitForTime("00:18");
        Check(http.Requests.Count == 3 && console.Teams.Text.Contains("玩家101") && hud.Versus.IsVisible,
            "短局重开自动加载第二局，正常走时不重复查询");
        WaitForTime("00:03");
        Check(http.Requests.Count == 4 && console.Teams.Text == "" && hud.Notice.Text == "等待新对局",
            "再次重开不将第二局误作第三局");
        console.ExitDesktop();
    }

    // 从真实设置入口选择历史记录，验证删除、取消以及保存后重新加载的结果。
    private static void VerifyPlayers(string temp)
    {
        var store = new WorkspaceStore(Path.Combine(temp, "players.json"));
        var model = Workspace.Create();
        model.Settings.PlayerId = "12";
        model.Settings.History = [new("12", ""), new("34", "其他玩家"), new("345", "相似 ID")];
        var transport = new MatchTransport();
        var console = new MainWindow(store, model, () => new ImageSource(), transport) { Opacity = 0 };
        console.StartDesktop();
        var hud = Application.Current.Windows.OfType<Hud>().Single();
        Check(transport.Requests.SequenceEqual(["/api/v0/players/12/games/last?include_stats=true"]) &&
            hud.Versus.IsVisible && console.Teams.Text.Contains("当前玩家") &&
            store.Load().Settings.History.First().Name == "当前玩家", "启动按已保存的玩家 ID 拉取最近对局并回填姓名");
        console.Restore();

        // 在模态窗口消息循环中进行操作，避免接触实际用户配置。
        void EditPlayer(Action<Options> change)
        {
            console.Dispatcher.InvokeAsync(() =>
            {
                var dialog = Application.Current.Windows.OfType<Options>().Single();
                change(dialog);
                if (dialog.IsVisible) dialog.Close();
            }, DispatcherPriority.ApplicationIdle);
            console.OptionsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        EditPlayer(dialog =>
        {
            Check(dialog.DeletePlayer.IsEnabled, "打开设置时可直接删除当前玩家");
            dialog.Ids.SelectedIndex = 1;
            dialog.DeletePlayer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(dialog.Ids.Text == "12" && dialog.Draft.History.Select(p => p.Id).SequenceEqual(["12", "345"]),
                "删除选中 ID 保留当前玩家与相似 ID");
        });
        Check(model.Settings.History.Count == 3, "取消设置撤销历史删除");
        EditPlayer(dialog =>
        {
            dialog.Ids.SelectedIndex = 1;
            dialog.DeletePlayer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dialog.Submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        Check(store.Load().Settings.History.Select(p => p.Id).SequenceEqual(["12", "345"]) &&
            transport.Requests.Count == 1 && hud.Versus.IsVisible, "保存后仅移除所选历史，保留对局且不重复查询");
        EditPlayer(dialog =>
        {
            dialog.DeletePlayer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(dialog.Ids.Text == "" && !dialog.DeletePlayer.IsEnabled, "删除当前玩家后清空输入并禁用删除");
            dialog.Submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        var saved = store.Load().Settings;
        Check(saved.PlayerId == "" && saved.History.Single().Id == "345" && hud.Notice.IsVisible &&
            console.Teams.Text == "" && transport.Requests.Count == 1, "删除当前玩家后清除旧对局，不自动改用其他玩家");
        console.ExitDesktop();
    }

    // 验证首次启动、齿轮、关闭到托盘、隐藏期间的提醒和退出清理。
    private static void VerifyDesktopLifecycle(string temp)
    {
        var model = Workspace.Create();
        model.Settings.Locked = true;
        model.Settings.Speech = false;
        var p = model.Profiles[0];
        p.Variables[0] = p.Variables[0] with { Area = new Region(0, 0, 0.17, 1/3d) };
        p.Rules.Clear();
        p.Rules.Add(new Rule(p.Variables[0].Id, "==", 1250, "托盘识别", true));
        var console = new MainWindow(new WorkspaceStore(Path.Combine(temp, "session.json")), model, () => new ImageSource())
            { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        console.StartDesktop();
        var overlay = Application.Current.Windows.OfType<Hud>().Single();
        var hwnd = new WindowInteropHelper(overlay).Handle;
        Check(!console.IsVisible && overlay.IsVisible && !model.Settings.Locked &&
            (Hud.GetWindowLongW(hwnd, -20) & 0x8000020) == 0, "启动只显示未锁定 HUD，忽略旧锁定状态");
        Check(model.Settings.Height == 15 && Math.Abs(overlay.Height - SystemParameters.WorkArea.Height * 0.15) < 1,
            "默认悬浮窗高度为 15%");
        Check(overlay.Actions.Children.Count == 6 && overlay.Actions.Children.OfType<Button>().All(b => b.Content is System.Windows.Shapes.Path &&
            !string.IsNullOrWhiteSpace(b.ToolTip as string)), "六个图标按钮及操作提示");
        overlay.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(console.IsVisible, "齿轮打开控制台");
        var version = typeof(MainWindow).Assembly.GetName().Version!;
        Check(version == typeof(MatchClient).Assembly.GetName().Version &&
            console.Title.EndsWith($"v{version.ToString(3)}"), "控制台显示与核心库一致的发布版本");
        console.ProfileList.SelectedIndex = 1;
        console.Close();
        overlay.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(console.ProfileList.SelectedIndex == 1 && console.Status.Text.Contains("未保存"), "关闭到托盘保留未保存的方案选择");
        console.ProfileList.SelectedIndex = 0;
        console.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        console.Close();
        Check(!console.IsVisible && overlay.IsVisible, "关闭控制台保留 HUD");
        var host = new WindowInteropHelper(console).Handle;
        SendMessageW(host, 0x312, 308, 0);
        Check(model.Settings.Locked, "控制台隐藏期间响应锁定消息");
        SendMessageW(host, 0x312, 308, 0);
        Check(!model.Settings.Locked, "控制台隐藏期间解锁");
        overlay.Run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var deadline = Environment.TickCount64 + 6000;
        while (console.Events.Items.Count == 0 && Environment.TickCount64 < deadline)
        {
            console.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(20);
        }
        Check(!console.IsVisible && overlay.Alert.Text == "托盘识别" && overlay.LockState.Text.Contains("锁"),
            "控制台隐藏时识别与提醒正常，快捷键始终保留");
        overlay.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(console.IsVisible && console.Events.Items.Count == 1, "再次打开控制台保留同一会话");
        console.Close();
        overlay.ExitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!overlay.IsVisible && !Application.Current.Windows.Cast<Window>().Contains(console),
            "HUD 退出命令结束控制台与悬浮窗");
        var emptyTransport = new MatchTransport();
        var fresh = new MainWindow(new WorkspaceStore(Path.Combine(temp, "fresh.json")), Workspace.Create(), () => new ImageSource(), emptyTransport);
        fresh.StartDesktop();
        Check(emptyTransport.Requests.Count == 0 && fresh.MatchStatus.Text.Contains("玩家 ID"), "未填写 ID 时启动不查对局");
        var freshHud = Application.Current.Windows.OfType<Hud>().Single();
        freshHud.ExitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!freshHud.IsVisible && !Application.Current.Windows.Cast<Window>().Contains(fresh), "未打开控制台时也能直接退出");
    }

    // 通过可替换的下载函数验证离线短句、合成参数、内存缓存、回退和取消。
    private static void VerifySpeech(string temp, bool online)
    {
        var workspace = Workspace.Create();
        var reports = new List<string>();
        var prefs = new Preferences { Volume = 0 };
        var windows = prefs with { UseEdge = false };
        var remote = prefs with { EdgeVoice = "zh-CN-YunxiNeural", Rate = 2 };
        int calls = 0;
        var edge = new EdgeSpeech((text, voice, rate, token) =>
        {
            calls++;
            if (voice != remote.EdgeVoice || rate != 2) throw new IOException("离线测试");
            return File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "voice", "clips",
                EdgeSpeech.ClipName("请注意人口")), token);
        });
        foreach (var rule in workspace.Profiles[0].Rules)
        {
            var audio = edge.Read(prefs, rule.Message, default).GetAwaiter().GetResult();
            using var reader = new NAudio.Wave.Mp3FileReaderBase(new MemoryStream(audio),
                fmt => new NAudio.Wave.AcmMp3FrameDecompressor(fmt));
            Check(reader.TotalTime.TotalSeconds > 0.3 && calls == 0, "原速预设无需联网 " + rule.Message);
        }
        var first = edge.Read(remote, "自定义", default).GetAwaiter().GetResult();
        var second = edge.Read(remote with { Volume = 60 }, "自定义", default).GetAwaiter().GetResult();
        Check(calls == 1 && ReferenceEquals(first, second), "传递音色与语速，改变音量复用缓存");
        var speaker = new SpeechQueue(edge);
        WaitForSpeech(speaker.Say(windows, "请注意人口", reports.Add));
        Check(speaker.Names().Length > 0 && reports.Count == 0 && calls == 1, "本机静音播报不联网");
        WaitForSpeech(speaker.Say(prefs, "请注意人口", reports.Add));
        Check(reports.Count == 0, "晓晓预设静音播放");
        WaitForSpeech(speaker.Say(prefs, "离线测试", reports.Add));
        Check(reports.Count == 1 && reports[0].Contains("Windows"), "网络不可用时回退系统语音");
        WaitForSpeech(speaker.Say(prefs, "第二条离线提醒", reports.Add));
        Check(calls == 2 && reports.Count == 2, "离线期间不重复等待网络请求");
        speaker.Stop();
        reports.Clear();
        var started = new ManualResetEventSlim();
        var slow = new SpeechQueue(new EdgeSpeech(async (_, _, _, token) =>
        {
            started.Set();
            await Task.Delay(30000, token);
            return [];
        }));
        _ = slow.Say(prefs, "合成中", reports.Add);
        var pending = slow.Say(prefs, "排队中", reports.Add);
        Check(started.Wait(2000), "模拟在线语音请求");
        slow.Stop();
        WaitForSpeech(pending);
        Check(reports.Count == 0, "取消未完成请求与排队提醒，无迟到回退");
        var file = Path.Combine(temp, "voice.json");
        var store = new WorkspaceStore(file);
        workspace.Settings = remote;
        store.Save(workspace);
        var loaded = store.Load().Settings;
        Check(loaded.UseEdge && loaded.EdgeVoice == remote.EdgeVoice, "保存并恢复 Edge 音色");
        string json = File.ReadAllText(file);
        Check(!json.Contains("useMelo"), "不再写入旧引擎字段");
        foreach (var use in new[] { true, false })
        {
            File.WriteAllText(file, json.Replace("\"useEdge\": true", "\"useMelo\": " + (use ? "true" : "false")));
            Check(store.Load().Settings.UseEdge == use, "迁移原配置并保留离线偏好 " + use);
        }
        if (!online) return;
        var live = new SpeechQueue();
        WaitForSpeech(live.Say(remote, "请注意黄金库存", reports.Add));
        Check(reports.Count == 0, "真实联网合成云希变速中文并静音播放，无系统语音回退");
        live.Stop();
    }

    // 处理调度器中的异步操作，超时让测试失败。
    private static void WaitForSpeech(Task playback)
    {
        var deadline = Environment.TickCount64 + 10000;
        while (!playback.IsCompleted && Environment.TickCount64 < deadline)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(10);
        }
        if (!playback.IsCompleted) throw new TimeoutException("语音播放超时");
        playback.GetAwaiter().GetResult();
    }

    // 独立工作区测试，不保存玩家信息。
    private static void Desktop(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources = new ResourceDictionary { Source = new Uri("/Aoe4Hud.App;component/Theme.xaml", UriKind.Relative) };
        var model = Workspace.Create();
        var temp = Directory.CreateTempSubdirectory();
        VerifyDesktopLifecycle(temp.FullName);
        VerifyPlayers(temp.FullName);
        VerifyRematch(temp.FullName);
        var window = new MainWindow(new WorkspaceStore(Path.Combine(temp.FullName, "test.json")), model);
        new WindowInteropHelper(window).EnsureHandle();
        Replay(temp.FullName);
        var selector = (ComboBox)window.FindName("ProfileList");
        selector.SelectedIndex = 1;
        Check(model.ActiveId == model.Profiles[1].Id && window.VariableGrid.Items.Count == 13, "切换方案");
        selector.SelectedIndex = 0;
        var wizard = new CalibrationWindow(model.Profiles[0]);
        Check(wizard.Draft.Count == 12, "连续标定");
        var editor = new Editor(window, "编辑", "提醒内容", "检查", []);
        VerifyForms(wizard, editor, model);
        var options = new Options(model.Settings, _ => { });
        VerifySpeech(temp.FullName, args.Contains("--edge-online"));
        var hud = new Hud(_ => { });
        hud.Layout(model.Settings);
        hud.SetLocked(true, "Alt+W");
        var handle = new WindowInteropHelper(hud).Handle;
        Check(!hud.Actions.IsHitTestVisible && hud.Actions.Children.OfType<Button>().All(b =>
            b.Background is System.Windows.Media.SolidColorBrush { Color.A: 0 }), "锁定时六个图标全部无底色，禁止悬停高亮");
        Check((Hud.GetWindowLongW(handle, -20) & 0x8000020) == 0x8000020, "鼠标穿透与不激活");
        hud.SetLocked(false, "Alt+W");
        Check(hud.Actions.IsHitTestVisible && (Hud.GetWindowLongW(handle, -20) & 0x8000020) == 0, "解除穿透");
        hud.FoldButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        // 非整数 DPI 会对窗口取整，允许一个物理像素以内的高度偏差。
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(hud).DpiScaleY;
        Check(hud.Body.Visibility == Visibility.Collapsed && Math.Abs(hud.Height-46)*dpi <= 1, "悬浮窗收起");
        hud.FoldButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(hud.Body.Visibility == Visibility.Visible && hud.Height > 46, "悬浮窗展开");
        hud.Report(true, null);
        Check(hud.LockState.Text == "Alt+W切换锁定" && hud.Alert.Visibility == Visibility.Collapsed &&
            hud.Footer.Visibility == Visibility.Visible, "快捷键单独显示在工具栏上方");
        if (args.Contains("--fixtures"))
        {
            foreach (var file in Directory.GetFiles("../../FrontEnd/aoe4-hud/doc/接口数据", "*.json"))
            {
                var raw = File.ReadAllText(file);
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.GetProperty("teams")[1].GetArrayLength() == 0)
                {
                    try { Match.Parse(raw, "1"); throw new Exception("未拒绝空对手"); }
                    catch (InvalidDataException) { Check(true, "旧版 4v4 样本缺少对手，拒绝残缺阵容"); }
                    continue;
                }
                var id = doc.RootElement.GetProperty("teams")[1][0].GetProperty("profile_id").ToString();
                var match = Match.Parse(raw, id);
                Check(match.Allies[0].Self && match.Kind is "RM_1V1" or "RM_4V4", "旧版对局样本 " + match.Kind);
                if (match.Kind == "RM_1V1") Check(match.Allies[0].Percent != null && match.Allies[0].Peak != null, "单排统计");
            }
        }
        if (args.FirstOrDefault(a => a.StartsWith("--render=")) is string output)
        {
            var dir = output[9..];
            Directory.CreateDirectory(dir);
            var left = new Player("1", "青山之外", true, 1345, 1430, 1568, 1248, 812, 710, 53.35);
            var right = new Player("2", "The Last Archer", false, 1426, 1491, 1620, 982, 1267, 890, 58.7);
            hud.ShowTeams(new Match("RM_1V1", true, [left], [right]), "对局进行中");
            Render(hud, dir, "solo", 778, 165);
            var team = new Hud(_ => { });
            team.Layout(new Preferences());
            team.SetLocked(true, "Alt+W");
            team.Report(true, "请注意人口");
            team.ShowTeams(new Match("RM_4V4", true, [left,right,left,right], [right,right,right,right]), "对局进行中");
            Render(team, dir, "team", 730, 154);
            Render(window, dir, "main", 1070, 768);
            var rules = new MainWindow(new WorkspaceStore(Path.Combine(temp.FullName, "extra.json")), model);
            rules.Pages.SelectedIndex = 1;
            Render(rules, dir, "rules", 880, 575);
            var players = new Options(new Preferences { PlayerId = "12345", History = [new("12345", "示例玩家")] }, _ => { });
            Render(players, dir, "players", 540, 575);
            options.Pages.SelectedIndex = 1;
            Render(options, dir, "layout", 540, 575);
            var speech = new Options(model.Settings, _ => { });
            speech.Pages.SelectedIndex = 2;
            speech.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
            Render(speech, dir, "speech", 540, 575);
        }
        app.Shutdown();
        temp.Delete(true);
    }

    // 自动完成对话框，用实际 WPF 路由事件检查标定、公式、历史和布局预览。
    private static void VerifyForms(CalibrationWindow wizard, Editor editor, Workspace model)
    {
        var profile = model.Profiles[0];
        wizard.Opacity = 0;
        wizard.Topmost = false;
        wizard.Loaded += (_, _) =>
        {
            wizard.ApplyDrag(new(202, 84), new(100, 50));
            wizard.NextButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wizard.ViewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(wizard.Saved.Children.Count == 1 && wizard.Draft[0].Area != null && profile.Variables[0].Area == null, "标定回显和草稿隔离");
            var area = wizard.Draft[0].Area!;
            Check(Math.Abs(area.Width*wizard.Surface.ActualWidth-102) < 0.01 &&
                Math.Abs(area.Y*wizard.Surface.ActualHeight-50) < 0.01, "按逻辑尺寸反向拖动");
            wizard.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        Check(wizard.ShowDialog() == true, "完成批量框选");
        editor.Opacity = 0;
        editor.Loaded += (_, _) =>
        {
            editor.Expression.Text = "[采金人数] > 7 && [黄金] < 100";
            editor.Cooldown.Text = "22";
            editor.Submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (editor.IsVisible) editor.Close();
        };
        var rule = editor.AskRule(profile,profile.Rules[2]);
        Check(rule?.Cooldown == 22 && rule.Uses(profile.Variables[2].Id), "编辑器保存多变量规则");
        var prefs = new Preferences { PlayerId="12", History=[new("345", "测试玩家")] };
        int width = 0;
        var settings = new Options(prefs, v => width = v.Width) { Opacity = 0 };
        settings.Loaded += (_, _) =>
        {
            settings.Pages.SelectedIndex = 2;
            Check(settings.Engine.SelectedIndex == 0 && settings.EdgeVoices.SelectedIndex == 0 &&
                settings.EdgeVoices.Items.Count == 4 && settings.VoicePanel.Visibility == Visibility.Collapsed, "默认 Edge TTS 晓晓，提供四种普通话音色");
            settings.EdgeVoices.SelectedIndex = 1;
            Check(settings.Draft.EdgeVoice == "zh-CN-YunxiNeural", "更换为云希");
            settings.Engine.SelectedIndex = 1;
            settings.UpdateLayout();
            settings.HudRate.Value = 3;
            settings.HudVolume.Value = 65;
            Check(settings.RateLabel.Text == "3" && settings.VolumeLabel.Text == "65%" &&
                settings.Draft.Rate == 3 && settings.Draft.Volume == 65, "语音滑块与读数同步");
            Check(!settings.Draft.UseEdge && settings.VoicePanel.IsVisible, "切换到 Windows 后可选择本机语音");
            settings.Ids.SelectedIndex = 0;
            settings.Pages.SelectedIndex = 1;
            settings.UpdateLayout();
            settings.HudHeight.Value = 33;
            settings.HudWidth.Value = 54;
            settings.HudLeft.Value = 16;
            settings.HudTop.Value = 23;
            settings.HudOpacity.Value = 80;
            Check(settings.WidthLabel.Text == "54%" && settings.HeightLabel.Text == "33%" &&
                settings.LeftLabel.Text == "16%" && settings.TopLabel.Text == "23%" && settings.OpacityLabel.Text == "80%",
                "拖动五个布局滑块时右侧百分比同步");
            settings.ResetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(settings.HeightLabel.Text == "15%" && settings.Draft.Height == 15 && settings.WidthLabel.Text == "38%" &&
                settings.LeftLabel.Text == "5%" && settings.TopLabel.Text == "0%" && settings.OpacityLabel.Text == "90%",
                "恢复默认布局同时更新数值与百分比");
            settings.HudWidth.Value = 50;
            settings.Dispatcher.InvokeAsync(() =>
            {
                Check(settings.Ids.Text == "345", "玩家历史点击回填");
                settings.Submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }, DispatcherPriority.ApplicationIdle);
        };
        Check(settings.ShowDialog() == true && width == 50 && settings.Draft.Width == 50 &&
            !settings.Draft.UseEdge && prefs.UseEdge && settings.Draft.PlayerId == "345" && prefs.Width == 38 && prefs.PlayerId == "12", "设置预览与保存前副本隔离");
    }

    // 用实际 WPF 控件树生成预览，模拟不同大小的客户区。
    private static void Render(Window window, string dir, string name, int width, int height)
    {
        var root = (FrameworkElement)window.Content;
        window.Content = null;
        root.DataContext = window.DataContext;
        root.Resources.MergedDictionaries.Add(window.Resources);
        root.Resources.MergedDictionaries.Add(Application.Current.Resources);
        root.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, window.FontFamily);
        root.SetValue(System.Windows.Documents.TextElement.FontSizeProperty, window.FontSize);
        if (window is Hud) root.Height = height;
        var size = new Size(width, height);
        for (int i = 0; i < 2; i++)
        {
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            root.Dispatcher.Invoke(() => {}, DispatcherPriority.ApplicationIdle);
        }
        var bitmap = new RenderTargetBitmap(width,height,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(size));
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(root),null,new Rect(root.Margin.Left,root.Margin.Top,root.ActualWidth,root.ActualHeight));
        }
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(dir, name+".png"));
        encoder.Save(output);
    }

    // 失败时直接让测试进程返回错误。
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        Console.WriteLine("通过 " + name);
    }
}
