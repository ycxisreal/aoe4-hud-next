using System.Globalization;

namespace Aoe4Hud.Core;

public sealed record Scan(string Raw, int Confidence)
{
    // 时间统一转换为秒，同一个人口框拆成两个独立数值。
    public int? Parse(ReadFormat format)
    {
        if (Confidence < 25) return null;
        var parts = Raw.Split(format == ReadFormat.Timer ? ':' : '/');
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int a)) return null;
        if (format == ReadFormat.Integer) return parts.Length == 1 ? a : null;
        if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int b))
            return null;
        if (format == ReadFormat.Timer)
            return parts[1].Length == 2 && b < 60 && a < 10000 ? a * 60 + b : null;
        if (b <= 0 || a > b) return null;
        return format == ReadFormat.PopulationUsed ? a : b;
    }
}

public sealed record Frame(DateTime Stamp, Dictionary<Guid, Scan> Scans, Dictionary<Guid, int> Values,
    Rule[] Alerts, bool NewGame, int? Timer);

public sealed class Recognition(Profile profile)
{
    private RuleSession session = new(profile);
    private readonly Dictionary<Guid, Queue<int>> history = [];
    private readonly Variable? clock = profile.Variables.FirstOrDefault(v => v.Format == ReadFormat.Timer && v.Area != null);
    private int? lastTime, candidate;
    private long lastSeen, previousFrame;

    // 计时跳变需连续两帧确认。短暂遮挡立即停止计时相关规则，保留本局单次状态。
    private (int? timer, bool restart) Observe(int? seconds, long ms)
    {
        if (seconds is not int n) { candidate = null; return (null, false); }
        var delta = n - lastTime;
        var confirmed = candidate is int first && n >= first && n <= first + 5;
        // 首帧回退超过两秒，次帧仍早于上一局即可确认，避免短局或漏读开局时错过刷新。
        var rollback = delta < -2 || (confirmed && candidate < lastTime - 2 && delta < 0);
        var unusual = lastTime == null || rollback || delta > 5 + (ms - lastSeen) / 500;
        if (unusual && !confirmed)
        {
            candidate = n;
            return (null, false);
        }
        var restart = lastTime == null || rollback;
        candidate = null;
        lastTime = n;
        lastSeen = ms;
        return (n, restart);
    }

    // 三帧投票，同票优先最新值。缺失时不沿用历史数值。
    private int? Smooth(Guid id, int? next)
    {
        if (next is not int n) { history.Remove(id); return null; }
        if (!history.TryGetValue(id, out var q)) history[id] = q = new();
        if (q.Count > 0 && Math.Abs((long)q.Last() - n) > 99999) { q.Clear(); return null; }
        if (q.Count == 3) q.Dequeue();
        q.Enqueue(n);
        return q.Count == 3 && q.Peek() == q.ElementAt(1) ? q.Peek() : n;
    }

    // 每帧评估一次，重开时先清除投票和定时状态，避免跨局提醒。
    public Frame Push(Dictionary<Guid, Scan> scans, long ms)
    {
        var (timer, restart) = Observe(clock == null ? null : scans.GetValueOrDefault(clock.Id)?.Parse(clock.Format), ms);
        if (restart)
        {
            session = new(profile);
            history.Clear();
        }
        else if (ms - previousFrame > 3500)
        {
            session.Tick(new Dictionary<Guid, int>(), ms);
            history.Clear();
        }
        previousFrame = ms;
        var values = new Dictionary<Guid, int>();
        foreach (var item in profile.Variables)
        {
            int? n = scans.GetValueOrDefault(item.Id)?.Parse(item.Format);
            if (item == clock) n = timer;
            else if (item.Format != ReadFormat.Timer) n = Smooth(item.Id, n);
            if (n.HasValue) values.Add(item.Id, n.Value);
        }
        // 多帧独立投票可能把旧人数和新上限拼成非法组合，出现这种情况舍弃整组。
        foreach (var used in profile.Variables.Where(v => v.Area != null && v.Format == ReadFormat.PopulationUsed))
        {
            foreach (var cap in profile.Variables.Where(v => v.Area == used.Area && v.Format == ReadFormat.PopulationLimit))
            {
                if (!values.TryGetValue(used.Id, out int current) || !values.TryGetValue(cap.Id, out int maximum) ||
                    current <= maximum) continue;
                values.Remove(used.Id);
                values.Remove(cap.Id);
                history.Remove(used.Id);
                history.Remove(cap.Id);
            }
        }
        // 已配置计时器时，以有效游戏画面作为自动播报的前提。
        var alerts = session.Tick(clock != null && timer == null ? new Dictionary<Guid, int>() : values, ms);
        return new(DateTime.Now, scans, values, alerts, restart, timer);
    }
}
