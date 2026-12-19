using System.IO;
using System.Security.Cryptography;
using System.Text;
using Aoe4Hud.Core;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Novolis.Audio.Voice.EdgeTts;

namespace Aoe4Hud.App;

// 晓晓原速的预设优先使用随包音频，其他内容按需合成。自定义文本和音频只在本次运行中缓存。
internal sealed class EdgeSpeech(Func<string, string, int, CancellationToken, Task<byte[]>>? synthesize = null)
{
    internal static readonly EdgeSpeech Shared = new();
    internal static readonly EdgeVoiceEntry[] Voices = EdgeVoiceCatalog.All.Where(v => v.Locale == "zh-CN").ToArray();
    private readonly Dictionary<(string, string, int), byte[]> cache = [];
    private readonly Func<string, string, int, CancellationToken, Task<byte[]>> download = synthesize ?? Synthesize;

    // 使用原文摘要匹配预设，改过的提醒不会误播旧录音。
    internal static string ClipName(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24] + ".mp3";

    // 语速每档变化 5%，音量由本地播放器控制，调整音量无需重新请求。
    internal static async Task<byte[]> Synthesize(string text, string voice, int rate, CancellationToken token)
    {
        using var client = new EdgeTtsClient();
        var options = new EdgeTtsSynthesisOptions
        {
            Voice = EdgeVoiceCatalog.Parse(voice),
            Rate = new ProsodyPercent(rate * 5)
        };
        return await client.SynthesizeToMp3Async(text, options, token).ConfigureAwait(false);
    }

    // 先命中缓存和本地音频，网络超时交给调用方切换系统语音。
    internal async Task<byte[]> Read(Preferences settings, string text, CancellationToken token, bool allowNetwork = true)
    {
        token.ThrowIfCancellationRequested();
        var key = (text, settings.EdgeVoice, settings.Rate);
        lock (cache)
            if (cache.TryGetValue(key, out var cached)) return cached;
        var file = Path.Combine(AppContext.BaseDirectory, "voice", "clips", ClipName(text));
        byte[] bytes;
        if (settings.EdgeVoice == "zh-CN-XiaoxiaoNeural" && settings.Rate == 0 && File.Exists(file))
            bytes = await File.ReadAllBytesAsync(file, token).ConfigureAwait(false);
        else
        {
            if (!allowNetwork) throw new IOException("语音服务暂不可用。");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            bytes = await download(text, settings.EdgeVoice, settings.Rate, timeout.Token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        if (bytes.Length == 0) throw new InvalidDataException("未收到语音数据。");
        lock (cache)
        {
            if (cache.Count >= 48) cache.Remove(cache.Keys.First());
            cache[key] = bytes;
        }
        return bytes;
    }

    // 直接在内存中解码 MP3，仅调整此条音频的采样值，不改变系统音量。
    internal static async Task Play(byte[] bytes, int volume, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = new Mp3FileReaderBase(stream, format => new AcmMp3FrameDecompressor(format));
        var samples = new VolumeSampleProvider(reader.ToSampleProvider()) { Volume = volume / 100f };
        using var output = new WaveOutEvent { DesiredLatency = 100 };
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, e) =>
        {
            if (e.Exception != null) finished.TrySetException(e.Exception);
            else finished.TrySetResult();
        };
        output.Init(new SampleToWaveProvider16(samples));
        token.ThrowIfCancellationRequested();
        output.Play();
        using var stop = token.Register(output.Stop);
        await finished.Task.WaitAsync(token).ConfigureAwait(false);
    }
}
