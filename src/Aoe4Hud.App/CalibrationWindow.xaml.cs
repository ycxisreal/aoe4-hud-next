using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Aoe4Hud.Core;

namespace Aoe4Hud.App;

public partial class CalibrationWindow : Window
{
    private Point? start;
    internal List<Variable> Draft { get; } = [];
    private int index;
    private bool viewAll;
    public Region? Result { get; private set; }

    // 仅覆盖主屏，使用与 WPF 鼠标事件相同的逻辑坐标系。
    public CalibrationWindow(Variable variable)
    {
        InitializeComponent();
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;
        Instructions.Text = $"拖动框选「{variable.Name}」 · 松开确认 · Esc 或右键取消";
        if (variable.Area is { } area)
            Draw(new Rect(area.X * Width, area.Y * Height, area.Width * Width, area.Height * Height));
    }

    // 批量标定在副本上进行，取消时整批丢弃。
    public CalibrationWindow(Profile profile) : this(profile.Variables[0])
    {
        Draft.AddRange(profile.Variables);
        Toolbar.Visibility = Visibility.Visible;
        Step(0);
    }

    // 切换步骤时显示已保存的位置和完成数量。
    private void Step(int next)
    {
        index = Math.Clamp(next, 0, Draft.Count - 1);
        var item = Draft[index];
        Instructions.Text = $"{index+1} / {Draft.Count}    框选「{item.Name}」    ·    已标定 {Draft.Count(v => v.Area != null)}    ·    Tab 移动工具栏，Esc 取消";
        Result = item.Area;
        Draw(Result == null ? new Rect() : Project(Result));
        Saved.Children.Clear();
        if (!viewAll) return;
        foreach (var v in Draft.Where(v => v.Area != null))
        {
            var rect = Project(v.Area!);
            var border = new Border { Width = rect.Width, Height = rect.Height, BorderBrush = System.Windows.Media.Brushes.Gold,
                BorderThickness = new Thickness(1), Background = System.Windows.Media.Brushes.MidnightBlue, Opacity = 0.8,
                Child = new TextBlock { Text = v.Name, Foreground = System.Windows.Media.Brushes.White, FontSize = 10 } };
            Canvas.SetLeft(border, rect.Left);
            Canvas.SetTop(border, rect.Top);
            Saved.Children.Add(border);
        }
    }

    // 恢复逻辑坐标用于回显。
    private Rect Project(Region r) => new(r.X * Width, r.Y * Height, r.Width * Width, r.Height * Height);

    // 上一步放弃尚未确认的临时框。
    private void Previous(object sender, RoutedEventArgs e) => Step(index - 1);

    // 保留原区域并跳到下一步。
    private void Skip(object sender, RoutedEventArgs e) => Step(index + 1);

    // 已用人口和上限默认共享同一区域，仍允许分别重画。
    private void Commit()
    {
        if (Result == null) return;
        var item = Draft[index];
        Draft[index] = item with { Area = Result };
        if (item.Format == ReadFormat.PopulationUsed && index + 1 < Draft.Count &&
            Draft[index+1].Format == ReadFormat.PopulationLimit && Draft[index+1].Area == item.Area)
            Draft[index+1] = Draft[index+1] with { Area = Result };
    }

    // 确认当前区域，最后一步仍可返回检查。
    private void Accept(object sender, RoutedEventArgs e)
    {
        if (Result == null) { Instructions.Text = "请先拖动框选，或点击跳过。"; return; }
        Commit();
        Step(index + 1);
    }

    // 切换全部区域回显时保留未确认的框。
    private void ToggleSaved(object sender, RoutedEventArgs e)
    {
        var pending = Result;
        viewAll = !viewAll;
        Step(index);
        Result = pending;
        Draw(pending == null ? new Rect() : Project(pending));
    }

    // 最后一次框选一并保存。
    private void Finish(object sender, RoutedEventArgs e) { Commit(); DialogResult = true; }

    // 退出批量标定。
    private void Exit(object sender, RoutedEventArgs e) => DialogResult = false;

    // 将鼠标限制在遮罩范围内，支持拖到相邻屏幕后松开。
    private Point Position(MouseEventArgs e)
    {
        var point = e.GetPosition(Surface);
        return new(Math.Clamp(point.X, 0, Surface.ActualWidth), Math.Clamp(point.Y, 0, Surface.ActualHeight));
    }

    // 捕获鼠标，并隐藏可能挡住游戏数字的说明。
    private void BeginSelection(object sender, MouseButtonEventArgs e)
    {
        if (Toolbar.IsMouseOver) return;
        start = Position(e);
        CaptureMouse();
        Hint.Visibility = Visibility.Collapsed;
        Draw(new Rect(start.Value, start.Value));
    }

    // 实时展示框选位置。
    private void UpdateSelection(object sender, MouseEventArgs e)
    {
        if (start is { } origin) Draw(new Rect(origin, Position(e)));
    }

    // 刷新已有区域或拖动预览。
    private void Draw(Rect rect)
    {
        Canvas.SetLeft(Box, rect.Left);
        Canvas.SetTop(Box, rect.Top);
        Box.Width = rect.Width;
        Box.Height = rect.Height;
    }

    // 过滤误点击，并按当前屏幕尺寸保存比例。
    private void EndSelection(object sender, MouseButtonEventArgs e)
    {
        if (start is not { } origin) return;
        start = null;
        ReleaseMouseCapture();
        ApplyDrag(origin, Position(e));
    }

    // 独立处理逻辑坐标，方便在不同缩放下验证保存和回显。
    internal void ApplyDrag(Point origin, Point end)
    {
        var rect = new Rect(origin, end);
        if (rect.Width < 3 || rect.Height < 3)
        {
            Hint.Visibility = Visibility.Visible;
            Draw(Result == null ? new Rect() : Project(Result));
            return;
        }
        Draw(rect);
        Result = Region.FromDrag(origin.X, origin.Y, end.X, end.Y, Surface.ActualWidth, Surface.ActualHeight);
        if (Draft.Count == 0) DialogResult = true;
        else Hint.Visibility = Visibility.Visible;
    }

    // 键盘取消时保留上一次标定。
    private void CancelOnEscape(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab)
        {
            Toolbar.VerticalAlignment = Hint.VerticalAlignment = Hint.VerticalAlignment == VerticalAlignment.Top
                ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            Toolbar.Margin = new Thickness(0, 92, 0, 92);
            e.Handled = true;
        }
        if (e.Key == Key.Escape) DialogResult = false;
    }

    // 支持鼠标右键取消。
    private void CancelSelection(object sender, MouseButtonEventArgs e) => DialogResult = false;
}
