using System.Windows;
using System.Windows.Controls;
using Aoe4Hud.Core;

namespace Aoe4Hud.App;

public partial class Options : Window
{
    internal Preferences Draft { get; }
    private readonly Action<Preferences> preview;
    private readonly SpeechQueue speaker = new();

    // 设置窗口只修改副本，布局即时预览。
    internal Options(Preferences current, Action<Preferences> preview)
    {
        InitializeComponent();
        this.preview = preview;
        Draft = current with { History = [..current.History] };
        DataContext = Draft;
        Ids.ItemsSource = Draft.History;
        Ids.Text = Draft.PlayerId;
        Frequency.SelectedIndex = Draft.Hz - 1;
        Engine.SelectedIndex = Draft.UseMelo ? 0 : 1;
        Voices.Items.Add("自动选择中文");
        foreach (var name in speaker.Names()) Voices.Items.Add(name);
        Voices.SelectedIndex = Math.Max(0, Voices.Items.IndexOf(Draft.Voice));
        Closed += (_, _) => speaker.Stop();
    }

    // 滑块在绑定回写后再刷新位置。
    private void PreviewLayout(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded) Dispatcher.InvokeAsync(() => { if (IsVisible) preview(Draft); });
    }

    // 恢复默认窗口比例，保留玩家与语音输入。
    private void Reset(object sender, RoutedEventArgs e)
    {
        var defaults = new Preferences();
        HudWidth.Value = defaults.Width;
        HudHeight.Value = defaults.Height;
        HudLeft.Value = defaults.Left;
        HudTop.Value = defaults.Top;
        HudOpacity.Value = defaults.Opacity;
    }

    // 从历史移除当前选项。
    private void Remove(object sender, RoutedEventArgs e)
    {
        Draft.History.RemoveAll(p => p.Id == Ids.Text.Trim());
        Ids.Items.Refresh();
        Ids.Text = "";
    }

    // 选择原生库和语言文件所在目录。
    private void Browse(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog();
        if (dialog.ShowDialog(this) != true) return;
        Draft.OcrFolder = dialog.FolderName;
        DataContext = null;
        DataContext = Draft;
    }

    // 系统音色独立保存，切换模式不清空原来的选择。
    private void ChangeEngine(object sender, SelectionChangedEventArgs e)
    {
        speaker.Stop();
        Draft.UseMelo = Engine.SelectedIndex == 0;
        VoicePanel.Visibility = Draft.UseMelo ? Visibility.Collapsed : Visibility.Visible;
        VoiceInfo.Text = Draft.UseMelo ? "离线中文神经语音。自定义提醒首次合成需要几秒钟。" : "使用 Windows 已安装的语音，默认优先选择中文。";
    }

    // 提交前试听当前参数。
    private void Listen(object sender, RoutedEventArgs e)
    {
        Draft.Voice = Voices.SelectedIndex > 0 ? (string)Voices.SelectedItem : "";
        speaker.Stop();
        _ = speaker.Say(Draft, "请注意人口", error => VoiceInfo.Text = error);
    }

    // 校验玩家 ID 和其余控制项。
    private void Confirm(object sender, RoutedEventArgs e)
    {
        Draft.PlayerId = Ids.Text.Trim();
        Draft.Hz = Frequency.SelectedIndex + 1;
        Draft.Voice = Voices.SelectedIndex > 0 ? (string)Voices.SelectedItem : "";
        try { Draft.Validate(); }
        catch (System.IO.InvalidDataException ex) { MessageBox.Show(this, ex.Message); return; }
        Draft.Remember();
        DialogResult = true;
    }
}
