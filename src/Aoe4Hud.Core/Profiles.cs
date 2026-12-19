namespace Aoe4Hud.Core;

// 坐标相对于当前整屏，原点在左上。未标定用 null 表示。
public sealed record Region(double X, double Y, double Width, double Height)
{
    // 从任意拖拽方向计算归一化矩形，拒绝越界或空框。
    public static Region FromDrag(double x1, double y1, double x2, double y2, double width, double height)
    {
        var result = new Region(Math.Min(x1, x2) / width, Math.Min(y1, y2) / height,
            Math.Abs(x2 - x1) / width, Math.Abs(y2 - y1) / height);
        result.Validate();
        return result;
    }

    // 浮点误差允许贴近右边界或下边界。
    public void Validate()
    {
        if (!(X >= 0 && Y >= 0 && Width > 0 && Height > 0 &&
              X + Width <= 1.000000001 && Y + Height <= 1.000000001))
            throw new InvalidDataException("标定区域为空或超出了屏幕。");
    }
}

public enum ReadFormat { Integer, Timer, PopulationUsed, PopulationLimit }

public sealed record Variable(Guid Id, string Name, ReadFormat Format, Region? Area);
public sealed record Rule(Guid VariableId, string Operator, int Threshold, string Message, bool Enabled)
{
    public string? Formula { get; init; }
    public int Hold { get; init; }
    public int Cooldown { get; init; } = 15;
    public int Increment { get; init; }
    public bool Once { get; init; }
    public string Targets { get; init; } = "";

    // 多个目标时间点各自维护单局状态，使用逗号分隔的秒数。
    public int[] Times()
    {
        if (Targets == "") return [];
        var result = new SortedSet<int>();
        foreach (var part in (Targets ?? "?").Split(','))
            if (!int.TryParse(part, out var n) || n < 0 || !result.Add(n))
                throw new InvalidDataException("时间点应为不重复的非负秒数，用逗号分隔。");
        return result.ToArray();
    }

    // 条件中的变量按标识存储，变量改名不会导致引用丢失。
    public bool Uses(Guid id) => VariableId == id || Formula?.Contains($"[{id}]") == true;
}

public sealed class Profile
{
    public required Guid Id { get; init; }
    public required string Name { get; set; }
    public required List<Variable> Variables { get; init; }
    public string? Screen { get; set; }
    public required List<Rule> Rules { get; init; }

    // 复制时保留方案内部引用。变量、区域、规则均为不可变记录，编辑时只替换本方案的元素。
    public Profile Copy(string name) => new()
    {
        Id = Guid.NewGuid(), Name = name, Screen = Screen, Variables = [.. Variables], Rules = [.. Rules]
    };

    // 检查标识、名称、区域与规则引用，允许在首次标定前保存草稿。
    public void Validate()
    {
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || Variables is null || Rules is null)
            throw new InvalidDataException("方案缺少必要信息。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<Guid>();
        foreach (var v in Variables)
        {
            if (v is null || v.Id == Guid.Empty || !ids.Add(v.Id) || !Enum.IsDefined(v.Format)
                || string.IsNullOrWhiteSpace(v.Name) || !names.Add(v.Name.Trim()))
                throw new InvalidDataException($"方案「{Name}」存在无效或重名变量。");
            v.Area?.Validate();
        }
        foreach (var rule in Rules)
        {
            if (rule is null || !ids.Contains(rule.VariableId) || !RuleEngine.Operators.Contains(rule.Operator)
                || rule.Hold < 0 || rule.Cooldown < 0 || rule.Increment < 0
                || string.IsNullOrWhiteSpace(rule.Message) || rule.Threshold < 0)
                throw new InvalidDataException($"方案「{Name}」存在无效规则，请检查变量、条件与提示语。");
            RuleEngine.Compile(this, rule);
            rule.Times();
        }
    }
}

public sealed class Workspace
{
    public Preferences Settings { get; set; } = new();
    public required int Version { get; init; }
    public required Guid ActiveId { get; set; }
    public required List<Profile> Profiles { get; init; }

    // 首次启动只提供示例数据，不预设玩家的屏幕布局。
    public static Workspace Create()
    {
        var standard = new Profile { Id = Guid.NewGuid(), Name = "标准布局", Variables = [], Rules = [] };
        foreach (var name in new[] { "食物", "木材", "黄金", "石料", "空闲村民", "采食人数", "伐木人数", "采金人数", "采石人数" })
            standard.Variables.Add(new(Guid.NewGuid(), name, ReadFormat.Integer, null));
        standard.Variables.Add(new(Guid.NewGuid(), "对局时间", ReadFormat.Timer, null));
        standard.Variables.Add(new(Guid.NewGuid(), "已用人口", ReadFormat.PopulationUsed, null));
        standard.Variables.Add(new(Guid.NewGuid(), "人口上限", ReadFormat.PopulationLimit, null));
        standard.Rules.AddRange(Presets.Load(standard));
        var extra = standard.Copy("扩展资源示例");
        extra.Variables.Add(new(Guid.NewGuid(), "额外资源", ReadFormat.Integer, null));
        return new() { Version = 1, ActiveId = standard.Id, Profiles = [standard, extra] };
    }

    // 读取、保存时使用同一组约束，防止覆盖未知版本的数据。
    public void Validate()
    {
        if (Settings is null) throw new InvalidDataException("缺少设置。");
        Settings.Validate();
        if (Version != 1 || Profiles is null || Profiles.Count == 0)
            throw new InvalidDataException("配置版本不支持或未找到方案。");
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in Profiles)
        {
            if (profile is null) throw new InvalidDataException("方案内容为空。");
            profile.Validate();
            if (!ids.Add(profile.Id) || !names.Add(profile.Name.Trim()))
                throw new InvalidDataException("方案名称或标识重复。");
        }
        if (!ids.Contains(ActiveId)) throw new InvalidDataException("找不到当前方案。");
    }
}
