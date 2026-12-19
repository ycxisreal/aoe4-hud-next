using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Aoe4Hud.Core;

namespace Aoe4Hud.App;

public partial class Hud : Window
{
    private static readonly Geometry PlayShape = Geometry.Parse("M5 2.5 L15.5 9 L5 15.5 Z");
    private static readonly Geometry StopShape = Geometry.Parse("M4 4 H14 V14 H4 Z");
    private readonly Action<string> action;
    private bool folded;
    private Preferences settings = new();

    // 悬浮窗通过命令回调共享主窗口的会话与配置。
    internal Hud(Action<string> action)
    {
        InitializeComponent();
        this.action = action;
    }

    // 使用工作区百分比定位并限制在屏幕内，收起态只占用按钮行。
    internal void Layout(Preferences p)
    {
        settings = p;
        var bounds = SystemParameters.WorkArea;
        Width = bounds.Width * p.Width / 100;
        Height = folded ? 46 : Math.Max(90, bounds.Height * p.Height / 100);
        Panel.Height = Height;
        Left = Math.Min(bounds.Right - Width, bounds.Left + bounds.Width * p.Left / 100);
        Top = Math.Min(bounds.Bottom - Height, bounds.Top + bounds.Height * p.Top / 100);
        Opacity = p.Opacity / 100d;
    }

    // 透明分层窗口添加穿透与禁止激活标志，解锁时仅移除这两个标志。
    internal void SetLocked(bool locked, string? shortcut)
    {
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        const int flags = 0x20 | 0x08000000;
        int style = GetWindowLongW(hwnd, -20);
        SetWindowLongW(hwnd, -20, locked ? style | flags : style & ~flags);
        LockState.Text = shortcut == null ? "热键被占用，请从托盘解锁" : $"{shortcut}切换锁定";
        Actions.IsHitTestVisible = !locked;
        LockButton.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        Panel.Background = locked ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(247, 15, 32, 48));
        Panel.BorderBrush = locked ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(72, 81, 128, 143));
        Panel.Effect = locked ? new System.Windows.Media.Effects.DropShadowEffect
            { Color = Colors.Black, ShadowDepth = 1, BlurRadius = 3, Opacity = 1 } : null;
    }

    // 展示本局或最近一局阵容。
    internal void ShowTeams(Match? match, string status)
    {
        Notice.Visibility = match == null ? Visibility.Visible : Visibility.Collapsed;
        Versus.Visibility = match == null ? Visibility.Collapsed : Visibility.Visible;
        Notice.Text = status;
        if (match == null) return;
        Mode.Text = match.Kind;
        Phase.Text = status;
        LeftTeam.ItemTemplate = RightTeam.ItemTemplate = (DataTemplate)FindResource(match.Kind == "RM_1V1" ? "Solo" : "Team");
        LeftTeam.ItemsSource = match.Allies;
        RightTeam.ItemsSource = match.Opponents;
    }

    // 工具栏仅用图标表示启停，行内保留快捷键和正在生效的提醒。
    internal void Report(bool active, string? alert)
    {
        Run.ToolTip = active ? "停止识别" : "开始识别";
        RunIcon.Data = active ? StopShape : PlayShape;
        Alert.Text = alert ?? "";
        Alert.Visibility = string.IsNullOrEmpty(alert) ? Visibility.Collapsed : Visibility.Visible;
    }

    // 收起后仍保留全部操作按钮。
    private void Fold(object sender, RoutedEventArgs e)
    {
        folded = !folded;
        FoldButton.ToolTip = folded ? "展开" : "收起";
        FoldIcon.RenderTransform = folded ? new RotateTransform(180, 10, 10) : Transform.Identity;
        Body.Visibility = Footer.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        Layout(settings);
    }

    // 派发控制命令。
    private void ActionClick(object sender, RoutedEventArgs e) => action((string)((Button)sender).Tag);

    // 窗口扩展样式访问。
    [DllImport("user32.dll")] internal static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLongW(nint hwnd, int index, int style);
}
