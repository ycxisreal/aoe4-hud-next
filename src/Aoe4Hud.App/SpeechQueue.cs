using System.IO;
using System.Media;
using Aoe4Hud.Core;

namespace Aoe4Hud.App;

internal sealed class SpeechQueue(MeloVoice? model = null)
{
    private readonly MeloVoice melo = model ?? MeloVoice.Shared;
    private CancellationTokenSource? session;
    private Task tail = Task.CompletedTask;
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

    // 界面线程按提交顺序串联任务。切换会话后，新提醒不再等待旧队列。
    internal Task Say(Preferences settings, string message, Action<string> report)
    {
        session ??= new();
        return tail = Deliver(tail, settings with { }, message, report, session.Token);
    }

    // 模型推理和同步播放只在后台执行，取消后丢弃迟到的音频或错误。
    private async Task Deliver(Task previous, Preferences settings, string message,
        Action<string> report, CancellationToken token)
    {
        try
        {
            await previous;
            token.ThrowIfCancellationRequested();
            if (settings.UseMelo)
            {
                try
                {
                    await Task.Run(() =>
                    {
                        byte[] wave = melo.Wave(message, settings.Rate, settings.Volume, token);
                        using var stream = new MemoryStream(wave);
                        using var player = new SoundPlayer(stream);
                        using var stop = token.Register(player.Stop);
                        token.ThrowIfCancellationRequested();
                        player.PlaySync();
                    }, token);
                    return;
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    report("MeloTTS 暂不可用，本次使用 Windows 语音。");
                }
            }
            token.ThrowIfCancellationRequested();
            SpeakWindows(settings, message);
            while (!voice!.WaitUntilDone(0)) await Task.Delay(40, token);
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception ex) { report("无法播放语音 · " + ex.Message); }
    }

    // Windows 语音也按纯文本提交，保留系统音色、语速和音量选择。
    private void SpeakWindows(Preferences settings, string message)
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
    }

    // 切换方案时中断旧语音并清除队列。
    internal void Stop()
    {
        session?.Cancel();
        session?.Dispose();
        session = null;
        tail = Task.CompletedTask;
        try { voice?.Speak("", 3); }
        catch (Exception) { voice = null; }
    }
}
