using System.Windows;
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
        Voices.Items.Add("自动选择");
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

    // 提交前试听当前参数。
    private void Listen(object sender, RoutedEventArgs e)
    {
        Draft.Voice = Voices.SelectedIndex > 0 ? (string)Voices.SelectedItem : "";
        if (speaker.Say(Draft, "请注意人口") is { } error) MessageBox.Show(this, error);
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

internal sealed class SpeechQueue
{
    private dynamic? voice;

    // 通过 Windows SAPI 枚举本机语音，允许没有安装语音的系统继续使用文字提醒。
    internal string[] Names()
    {
        try
        {
            voice ??= Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice", true)!);
            var names = new List<string>();
            foreach (dynamic item in voice!.GetVoices()) names.Add(item.GetDescription());
            return names.ToArray();
        }
        catch (Exception) { return []; }
    }

    // 异步顺序播放纯文本，避免等待语音时阻塞界面。
    internal string? Say(Preferences settings, string message)
    {
        try
        {
            voice ??= Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpVoice", true)!);
            foreach (dynamic item in voice!.GetVoices())
            {
                string name = item.GetDescription();
                if (settings.Voice.Length == 0 ? !name.Contains("Chinese") && !name.Contains("中文") : name != settings.Voice)
                    continue;
                voice.Voice = item;
                break;
            }
            voice.Rate = settings.Rate;
            voice.Volume = settings.Volume;
            voice.Speak(message, 17);
            return null;
        }
        catch (Exception ex) { return "无法播放语音 · " + ex.Message; }
    }

    // 切换方案时中断旧语音并清除队列。
    internal void Stop()
    {
        try { voice?.Speak("", 3); }
        catch (Exception) { voice = null; }
    }
}
