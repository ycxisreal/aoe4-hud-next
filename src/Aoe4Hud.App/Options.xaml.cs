using System.Windows;
using System.Windows.Controls;
using Aoe4Hud.Core;

namespace Aoe4Hud.App;

public partial class Options : Window
{
    internal Preferences Draft { get; }
    private readonly Action<Preferences> preview;
    private readonly SpeechQueue speaker = new();
    private int previewId;

    // 设置窗口只修改副本，布局即时预览。
    internal Options(Preferences current, Action<Preferences> preview)
    {
        InitializeComponent();
        this.preview = preview;
        Draft = current with { History = [..current.History] };
        EdgeVoices.ItemsSource = EdgeSpeech.Voices;
        if (!EdgeSpeech.Voices.Any(v => v.ShortName == Draft.EdgeVoice)) Draft.EdgeVoice = new Preferences().EdgeVoice;
        DataContext = Draft;
        Ids.ItemsSource = Draft.History;
        Ids.Text = Draft.PlayerId;
        Frequency.SelectedIndex = Draft.Hz - 1;
        Engine.SelectedIndex = Draft.UseEdge ? 0 : 1;
        Voices.Items.Add("自动选择中文");
        foreach (var name in speaker.Names()) Voices.Items.Add(name);
        Voices.SelectedIndex = Math.Max(0, Voices.Items.IndexOf(Draft.Voice));
        Closed += (_, _) => StopPreview();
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

    // 可编辑下拉框在手输时可能保留旧选项，只允许删除完整匹配的历史 ID。
    private void PlayerChanged(object sender, TextChangedEventArgs e)
    {
        if (e.OriginalSource is TextBox input)
            DeletePlayer.IsEnabled = Draft.History.Exists(p => p.Id == input.Text.Trim());
    }

    // 删掉其他玩家后回到原账号，删掉当前账号则留空。所有变化仅作用于草稿。
    private void Remove(object sender, RoutedEventArgs e)
    {
        var id = Ids.Text.Trim();
        if (Draft.History.RemoveAll(p => p.Id == id) == 0) return;
        if (Draft.PlayerId == id) Draft.PlayerId = "";
        Ids.Items.Refresh();
        Ids.Text = Draft.PlayerId;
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
        StopPreview();
        Draft.UseEdge = Engine.SelectedIndex == 0;
        EdgePanel.Visibility = Draft.UseEdge ? Visibility.Visible : Visibility.Collapsed;
        VoicePanel.Visibility = Draft.UseEdge ? Visibility.Collapsed : Visibility.Visible;
        VoiceInfo.Text = Draft.UseEdge ? "晓晓原速预设可离线播放。其余文本发送至微软合成，失败时用系统语音。" : "使用 Windows 已安装的语音，默认优先选择中文。";
    }

    // 选择新音色时取消前一条试听，避免把迟到的网络响应当成新音色。
    private void ChangeVoice(object sender, SelectionChangedEventArgs e)
    {
        StopPreview();
    }

    // 使过期试听不能改写后续的进度提示。
    private void StopPreview()
    {
        previewId++;
        speaker.Stop();
        PreviewStatus.Text = "";
    }

    // 提交前试听当前参数。
    private async void Listen(object sender, RoutedEventArgs e)
    {
        Draft.Voice = Voices.SelectedIndex > 0 ? (string)Voices.SelectedItem : "";
        StopPreview();
        var current = previewId;
        PreviewStatus.Text = "正在试听…";
        await speaker.Say(Draft, "请注意人口", error => PreviewStatus.Text = error);
        if (current == previewId && PreviewStatus.Text == "正在试听…") PreviewStatus.Text = "";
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
