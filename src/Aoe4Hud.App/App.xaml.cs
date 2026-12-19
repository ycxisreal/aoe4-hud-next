using System.IO;
using System.Text.Json;
using System.Windows;
using Aoe4Hud.Core;

namespace Aoe4Hud.App;

public partial class App : Application
{
    private Mutex? single;
    private EventWaitHandle? signal;
    private RegisteredWaitHandle? listener;
    private bool owns;

    // 统一装配单进程应用。读取失败时停止启动，不覆盖已有配置。
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        single = new Mutex(true, @"Local\Aoe4Hud.Desktop", out owns);
        signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Aoe4Hud.Activate");
        if (!owns)
        {
            signal.Set();
            Shutdown();
            return;
        }
        listener = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
            Dispatcher.InvokeAsync(() => (MainWindow as MainWindow)?.Restore()), null, Timeout.Infinite, false);
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Aoe4Hud", "profiles.json");
        var store = new WorkspaceStore(path);
        try
        {
            var console = new MainWindow(store, store.Load());
            MainWindow = console;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            console.StartDesktop();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            MessageBox.Show($"无法读取配置，请检查文件或使用 .bak 副本恢复。\n{path}\n\n{ex.Message}",
                "AoE4 HUD", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
    // 退出后立即允许新的实例启动。
    protected override void OnExit(ExitEventArgs e)
    {
        listener?.Unregister(null);
        signal?.Dispose();
        if (owns) single?.ReleaseMutex();
        single?.Dispose();
        base.OnExit(e);
    }
}
