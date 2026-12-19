using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aoe4Hud.Core;

public sealed record PlayerEntry(string Id, string Name)
{
    public override string ToString() => $"{Id}   {Name}";
}

public sealed record Preferences
{
    public string PlayerId { get; set; } = "";
    public List<PlayerEntry> History { get; set; } = [];
    public int Hz { get; set; } = 1;
    public bool Speech { get; set; } = true;
    public int Rate { get; set; }
    public int Volume { get; set; } = 100;
    public bool UseEdge { get; set; } = true;
    public string EdgeVoice { get; set; } = "zh-CN-XiaoxiaoNeural";

    // 旧版使用本机语音的用户继续离线播报，保存时只输出新版字段。
    [JsonPropertyName("useMelo"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyMelo
    {
        get => null;
        set { if (value.HasValue) UseEdge = value.Value; }
    }

    public string Voice { get; set; } = "";
    public int Width { get; set; } = 38;
    public int Height { get; set; } = 15;
    public int Left { get; set; } = 5;
    public int Top { get; set; }
    public int Opacity { get; set; } = 90;
    public bool Locked { get; set; }
    public string OcrFolder { get; set; } = "";

    // 限制地址拼接使用的标识，校验窗口范围和语音参数。
    public void Validate()
    {
        if (PlayerId == null || !PlayerId.All(char.IsAsciiDigit) || PlayerId.Length > 20 || History == null ||
            History.Any(p => p == null || string.IsNullOrEmpty(p.Id) || !p.Id.All(char.IsAsciiDigit)) ||
            Hz is < 1 or > 2 || Volume is < 0 or > 100 || Rate is < -10 or > 10 ||
            Width is < 20 or > 80 || Height is < 10 or > 50 || Opacity is < 20 or > 100 ||
            Left is < 0 or > 80 || Top is < 0 or > 90 || string.IsNullOrWhiteSpace(EdgeVoice) || Voice == null || OcrFolder == null)
            throw new InvalidDataException("请检查玩家 ID、识别频率、语音和窗口设置。");
    }

    // 将当前玩家移到历史首位，接口返回时补全名称。
    public void Remember(string? name = null)
    {
        if (PlayerId.Length == 0) return;
        var old = History.Find(p => p.Id == PlayerId);
        History.RemoveAll(p => p.Id == PlayerId);
        History.Insert(0, new(PlayerId, name ?? old?.Name ?? ""));
    }
}

public static class Presets
{
    private sealed record Entry(string Message, string Expression, int Hold, int Cooldown, int Increment, string Targets);

    // 首次启动时从资源读取规则模板，保存后每个方案可独立编辑。
    public static IEnumerable<Rule> Load(Profile profile)
    {
        using var stream = typeof(Presets).Assembly.GetManifestResourceStream("Aoe4Hud.Core.Presets.json")!;
        foreach (var item in JsonSerializer.Deserialize<Entry[]>(stream)!)
            yield return RuleEngine.Bind(profile, item.Expression, new Rule(Guid.Empty, ">=", 0, item.Message, true)
            {
                Hold = item.Hold, Cooldown = item.Cooldown, Increment = item.Increment, Targets = item.Targets
            });
    }

    // 读取旧版逻辑像素坐标，归一化时仅以同一坐标系的屏幕签名为准。
    public static Profile Import(string json, string name)
    {
        using var doc = JsonDocument.Parse(json);
        var calibration = doc.RootElement.GetProperty("calibration");
        var screen = calibration.GetProperty("signature");
        double w = screen.GetProperty("width").GetDouble(), h = screen.GetProperty("height").GetDouble();
        var scale = screen.TryGetProperty("dpiScale", out var dpi) ? dpi.GetDouble() : 1;
        if (w <= 0 || h <= 0 || scale <= 0) throw new InvalidDataException("屏幕签名无效。");
        var profile = Workspace.Create().Profiles[0];
        profile.Name = name;
        profile.Screen = $"{w * scale:0}×{h * scale:0}";
        string[] keys = ["res_food","res_wood","res_gold","res_stone","idle","gather_food","gather_wood",
            "gather_gold","gather_stone","timer","population","population"];
        foreach (var roi in calibration.GetProperty("rois").EnumerateArray())
        {
            var key = roi.GetProperty("kind").GetString();
            var box = roi.GetProperty("rect");
            var region = new Region(box.GetProperty("x").GetDouble()/w, box.GetProperty("y").GetDouble()/h,
                box.GetProperty("w").GetDouble()/w, box.GetProperty("h").GetDouble()/h);
            for (int i = 0; i < keys.Length; i++)
                if (keys[i] == key) profile.Variables[i] = profile.Variables[i] with { Area = region };
        }
        if (profile.Variables.All(v => v.Area is null)) throw new InvalidDataException("未找到旧版标定区域。");
        profile.Validate();
        return profile;
    }
}
