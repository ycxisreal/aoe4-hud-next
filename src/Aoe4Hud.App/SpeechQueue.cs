using Aoe4Hud.Core;

namespace Aoe4Hud.App;

internal sealed class SpeechQueue(EdgeSpeech? model = null)
{
    private readonly EdgeSpeech edge = model ?? EdgeSpeech.Shared;
    private CancellationTokenSource? session;
    private Task tail = Task.CompletedTask;
    private long retryAfter;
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

    // 在线合成和音频播放只在后台执行，取消后丢弃迟到的音频或错误。
    private async Task Deliver(Task previous, Preferences settings, string message,
        Action<string> report, CancellationToken token)
    {
        try
        {
            await previous;
            token.ThrowIfCancellationRequested();
            if (settings.UseEdge)
            {
                try
                {
                    await Task.Run(async () =>
                    {
                        var audio = await edge.Read(settings, message, token,
                            Environment.TickCount64 >= retryAfter);
                        await EdgeSpeech.Play(audio, settings.Volume, token);
                    }, token);
                    return;
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    // 连续断网时仍播放本地缓存，避免每条提醒都再等一次网络超时。
                    if (Environment.TickCount64 >= retryAfter) retryAfter = Environment.TickCount64 + 15000;
                    report("Edge TTS 暂不可用，本次使用 Windows 语音。");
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
        retryAfter = 0;
        tail = Task.CompletedTask;
        try { voice?.Speak("", 3); }
        catch (Exception) { voice = null; }
    }
}
