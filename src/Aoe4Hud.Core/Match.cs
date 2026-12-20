using System.Text.Json;

namespace Aoe4Hud.Core;

public sealed record Player(string Id, string Name, bool Self, int? Rating, int? Mmr, int? Peak,
    int? Rank, int? Wins, int? Losses, double? Percent)
{
    private static readonly int[] Floors = [0,400,450,500,600,650,700,800,900,1000,1100,1150,1200,1300,1350,1400,1500,1600];
    private static readonly string[] Levels = ["青铜","白银","黄金","白金","钻石","征服者"];
    private static readonly string[] Keys = ["bronze","silver","gold","platinum","diamond","conqueror"];
    private static readonly string[] Colors = ["#B98255","#C48C5D","#D49A67","#C3CED9","#D3DDE8","#E0E9F4",
        "#F1D275","#ECCC5F","#FFD500","#E8EDED","#E6F3F1","#EEF6F5","#9BD0FF","#6FB1F4","#2691F8","#FFAB7D","#FF7669","#FF5F57"];

    // 按旧版段位阈值映射图标、颜色和历史最高段位。
    private static int Tier(int score) => Math.Max(0, Array.FindLastIndex(Floors, n => score >= n));

    // 战绩保持单行，超过一千场时向下取整。
    private static string Count(int? n) => n > 1000 ? $"{n/1000}k" : n?.ToString() ?? "—";

    public string Record => $"胜 {Count(Wins)}   负 {Count(Losses)}   {(Percent.HasValue ? $"{Percent:0.##}%" : "—")}";
    public string PeakLabel => Peak is int n ? $"最高 {n}  ·  {Levels[Tier(n)/3]}{Tier(n)%3+1}" : "最高 —";
    public string RatingColor => Rating.HasValue ? Colors[Tier(Rating.Value)] : "#D6DFEF";
    public string PeakColor => Peak.HasValue ? Colors[Tier(Peak.Value)] : "#B9C5D2";
    public string? Icon => Rating is int n ? $"/Aoe4Hud.App;component/Ranks/solo_{Keys[Tier(n)/3]}_{Tier(n)%3+1}.png" : null;
    public string RatingLabel => Rating?.ToString() ?? "—";
    public string MmrLabel => Mmr is int n ? $"E {n}" : "";
    public string RankLabel => Rank is int n ? $"#{n}" : "";
    public string NameColor => Self ? "#6EE7CD" : "#F3F6FA";
}

public sealed record Match(string Kind, bool Ongoing, Player[] Allies, Player[] Opponents)
{
    public long? GameId { get; init; }
    public bool Missing => Allies.Concat(Opponents).Any(p => p.Mmr == null || p.Rating == null);

    // 单次解析要求双方阵容完整。
    public static Match Parse(string json, string id) =>
        ParseAvailable(json, id) ?? throw new InvalidDataException("暂无双方对局数据。");

    // 兼容缺少分数或模式统计的对局，自己所在队伍始终在左。
    internal static Match? ParseAvailable(string json, string id)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var kind = Field(root, "kind").ToString().ToLowerInvariant();
        var teams = Field(root, "teams");
        if (kind.Contains("ffa")) throw new InvalidDataException("自由混战暂不展示双方阵容。");
        if (kind.Length == 0 || teams.ValueKind != JsonValueKind.Array || teams.GetArrayLength() != 2 ||
            teams.EnumerateArray().Any(t => t.ValueKind != JsonValueKind.Array || t.GetArrayLength() == 0))
            return null;
        var players = teams.EnumerateArray().Select(team => team.EnumerateArray().Select(p =>
        {
            var pid = Field(p, "profile_id").ToString();
            var name = Field(p, "name").ToString();
            var modes = Field(p, "modes");
            var stats = Field(modes, kind.StartsWith("rm_") ? kind + "_elo" : kind);
            var pct = Field(stats, "win_rate");
            return new Player(pid, name == "" ? pid : name, pid == id, Int(p, "rating"), Int(p, "mmr"),
                Int(Field(modes, "rm_solo"), "max_rating"), Int(stats, "rank"), Int(stats, "wins_count"),
                Int(stats, "losses_count"), pct.ValueKind == JsonValueKind.Number ? pct.GetDouble() : null);
        }).ToArray()).ToArray();
        var left = players[1].Any(p => p.Self) ? 1 : 0;
        return new(kind.ToUpperInvariant(), Field(root, "ongoing").ValueKind == JsonValueKind.True, players[left], players[1-left])
        {
            GameId = long.TryParse(Field(root, "game_id").ToString(), out var gameId) ? gameId : null
        };
    }

    // 缺字段时保留未知值。
    private static JsonElement Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;

    // 不将 null 分数显示成零。
    private static int? Int(JsonElement obj, string key)
    {
        var n = Field(obj, key);
        return n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out int value) ? value : null;
    }
}

// 启动只取一次快照，手动刷新可补分，识别到新局时还会等待对局更新。
public enum MatchQuery { Startup, Manual, InGame }

public sealed class MatchClient(HttpClient client, TimeProvider time)
{
    private static readonly string UserAgent = $"Aoe4Hud/{typeof(MatchClient).Assembly.GetName().Version!.ToString(3)}";

    // 对局未开始最多补查五次，分数缺失在一分钟内最多补查六次。
    public async Task Refresh(string id, MatchQuery query, Action<Match?, string> update, CancellationToken token,
        long? previousGameId = null)
    {
        if (string.IsNullOrEmpty(id) || !id.All(char.IsAsciiDigit)) { update(null, "请在设置中填写玩家 ID。"); return; }
        int awaiting = 0, metrics = 0;
        long? first = null;
        Match? match = null;
        while (!token.IsCancellationRequested)
        {
            string status;
            bool retry;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"https://aoe4world.com/api/v0/players/{id}/games/last?include_stats=true");
                request.Headers.UserAgent.ParseAdd(UserAgent);
                using var response = await client.SendAsync(request, token);
                token.ThrowIfCancellationRequested();
                if ((int)response.StatusCode == 429) { update(match, "请求过于频繁，请稍后刷新。"); return; }
                response.EnsureSuccessStatusCode();
                var latest = Match.ParseAvailable(await response.Content.ReadAsStringAsync(token), id);
                // 计时已重开时，上局可能仍标记为进行中，新局也可能暂缺对手。沿用有限补查，避免展示旧阵容。
                if (query == MatchQuery.InGame && (latest == null || !latest.Ongoing ||
                    (previousGameId.HasValue && latest.GameId == previousGameId)))
                {
                    retry = awaiting++ < 5;
                    status = retry ? "等待新对局" : "新对局暂未同步，请稍后刷新。";
                }
                else if (latest == null)
                {
                    update(null, "暂无双方对局数据。");
                    return;
                }
                else if (latest.Ongoing && latest.Missing)
                {
                    match = latest;
                    first ??= time.GetTimestamp();
                    retry = query != MatchQuery.Startup && metrics++ < 6 && time.GetElapsedTime(first.Value).TotalSeconds <= 52;
                    status = retry ? "等待分数更新" : "部分分数暂缺";
                }
                else
                {
                    match = latest;
                    retry = false;
                    status = match.Ongoing ? "对局进行中" : "最近一局已结束";
                }
            }
            catch (InvalidDataException e) { update(null, e.Message); return; }
            catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                retry = query == MatchQuery.InGame && awaiting++ < 5;
                status = retry ? "查询失败，稍后重试" : "对局查询失败，请检查网络或玩家 ID。";
            }
            token.ThrowIfCancellationRequested();
            update(match, status);
            if (!retry) return;
            await Task.Delay(TimeSpan.FromSeconds(8), time, token);
            if (first.HasValue && time.GetElapsedTime(first.Value).TotalSeconds > 60) return;
        }
    }
}
