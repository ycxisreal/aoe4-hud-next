using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SherpaOnnx;

namespace Aoe4Hud.App;

// 预置短句直接读取，其他文本按需唤起本地模型。单个模型在后台串行推理，缓存只驻留内存。
internal sealed class MeloVoice(string folder) : IDisposable
{
    internal static readonly MeloVoice Shared = new(Path.Combine(AppContext.BaseDirectory, "voice"));
    private readonly Dictionary<(string, int), byte[]> cache = [];
    private OfflineTts? engine;

    // 文件名由提醒原文决定，规则被编辑后自动失效，用户输入不会成为路径。
    internal static string ClipName(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24] + ".wav";

    // 缓存标准音量的单声道波形，播放时再对副本调节音量。
    internal byte[] Wave(string text, int rate, int volume, CancellationToken token)
    {
        byte[] result;
        lock (cache)
        {
            token.ThrowIfCancellationRequested();
            if (!cache.TryGetValue((text, rate), out var source))
            {
                var file = Path.Combine(folder, "clips", ClipName(text));
                source = rate == 0 && File.Exists(file) ? File.ReadAllBytes(file) : Generate(text, rate);
                if (source.Length <= 44 || !source.AsSpan(0, 4).SequenceEqual("RIFF"u8))
                    throw new InvalidDataException("无效的语音文件。");
                if (cache.Count >= 48) cache.Remove(cache.Keys.First());
                cache[(text, rate)] = source;
            }
            result = (byte[])source.Clone();
        }
        var samples = MemoryMarshal.Cast<byte, short>(result.AsSpan(44));
        foreach (ref var sample in samples) sample = (short)(sample * volume / 100);
        return result;
    }

    // 仅在自定义文本或变速时装载模型，缺少任一必需文件时交给系统语音。
    private OfflineTts Load()
    {
        // 文件由安装包随附，在交给原生库之前拦截缺失或截断的模型资源。
        string Required(string name, long size)
        {
            var path = Path.Combine(folder, name);
            if (new FileInfo(path).Length != size) throw new InvalidDataException(name);
            return path;
        }
        var config = new OfflineTtsConfig();
        config.Model.Vits.Model = Required("model.int8.onnx", 53517430);
        config.Model.Vits.Tokens = Required("tokens.txt", 655);
        config.Model.Vits.Lexicon = Required("lexicon.txt", 6837671);
        config.Model.NumThreads = 2;
        config.RuleFsts = string.Join(",",
            Required("number.fst", 64482), Required("date.fst", 59154), Required("new_heteronym.fst", 21974));
        return new OfflineTts(config);
    }

    // 以模型速度参数保持音调。把浮点输出归一化为标准 PCM，留出约 10% 峰值余量。
    internal byte[] Generate(string text, int rate)
    {
        engine ??= Load();
        // 百分号在模型词典中没有读音，先转换成中文语序。
        text = System.Text.RegularExpressions.Regex.Replace(text, @"([0-9]+(?:\.[0-9]+)?)\s*[%％]", "百分之$1");
        var audio = engine.Generate(text, MathF.Pow(1.05f, rate), 0);
        var samples = audio.Samples;
        if (samples.Length == 0) throw new InvalidDataException("未合成有效语音。");
        var peak = samples.Max(x => Math.Abs(x));
        if (!(peak > 0)) throw new InvalidDataException("合成语音为空。");
        using var stream = new MemoryStream(44 + samples.Length * 2);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples.Length * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(audio.SampleRate);
        writer.Write(audio.SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples.Length * 2);
        foreach (var sample in samples) writer.Write((short)(sample * 29500 / peak));
        return stream.ToArray();
    }

    // 回收推理资源，避免与正在合成的线程并发释放。
    public void Dispose()
    {
        lock (cache)
        {
            engine?.Dispose();
            engine = null;
            cache.Clear();
        }
    }
}
