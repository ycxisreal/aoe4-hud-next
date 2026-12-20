using System.Net;
using System.Text.Json;
using Aoe4Hud.Core;

namespace Aoe4Hud.Checks;

internal static partial class Program
{
    // 覆盖 17 个预设的阈值、持续、基础冷却、递增冷却及单次行为。
    private static void CheckRules()
    {
        var profile = Workspace.Create().Profiles[0];
        (int Hold, int Cooldown, int Step, int[] Values, int Change, int Fail)[] cases =
        [
            (2,15,0,[0,0,0,0,1,0,0,0,0,10],4,0),
            (6,120,15,[0,0,0,901],3,900),
            (12,45,15,[500,1001,600,0,0,0,0,0,0,540],9,900),
            (5,35,10,[600,0,1001,0,0,7,0,3,0,480],7,2),
            (12,30,15,[901,600,600,0,0,9,10,1,0,540],0,900),
            (15,90,0,[299,0,0,0,0,0,0,0,0,420],9,720),
            (15,90,0,[0,0,199,0,0,0,0,0,0,420],2,200),
            (20,90,0,[0,0,499,0,0,0,0,0,0,360],7,1),
            (10,90,0,[0,0,0,0,1,1,5,1,1,540],6,4),
            (10,90,0,[0,0,0,0,1,5,1,1,1,540],5,4),
            (10,90,0,[0,0,0,0,1,1,1,5,1,540],7,4),
            (15,120,0,[500,751,400,0,0,0,0,0,0,900],1,750),
            (3,40,0,[0,0,0,0,0,0,0,0,0,120,37,40],10,36),
            (2,15,0,[0,0,0,0,0,0,0,0,0,60,40,40],10,39),
            (2,0,0,[0,0,0,0,0,0,0,0,0,600],9,599),
            (2,0,0,[0,0,0,0,0,0,0,0,0,720],9,719),
            (2,0,0,[0,0,0,0,0,0,0,0,0,900],9,899)
        ];
        for (int i = 0; i < cases.Length; i++)
        {
            var c = cases[i];
            var item = profile.Rules[i];
            var p = profile.Copy("单项");
            p.Rules.Clear();
            p.Rules.Add(item);
            var values = p.Variables.Zip(c.Values).ToDictionary(pair => pair.First.Id, pair => pair.Second);
            var failed = new Dictionary<Guid,int>(values) { [p.Variables[c.Change].Id] = c.Fail };
            var timer = new RuleSession(p);
            long hold = c.Hold * 1000, cd = c.Cooldown * 1000, third = hold + 2*cd + c.Step * 1000;
            Check(!RuleEngine.Evaluate(p, failed).Any() && RuleEngine.Evaluate(p, values).Single() == item &&
                timer.Tick(values, 0).Length == 0 && timer.Tick(values, hold-1).Length == 0 &&
                timer.Tick(values, hold).Single() == item && timer.Tick(values, hold+1).Length == 0 &&
                (cd == 0 ? timer.Tick(values, hold+99999).Length == 0 :
                    timer.Tick(values,hold+cd-1).Length == 0 && timer.Tick(values,hold+cd).Length == 1 &&
                    timer.Tick(values,third-1).Length == 0 && timer.Tick(values,third).Length == 1), item.Message);
            if (i == 14)
            {
                values[p.Variables[9].Id] = 780;
                Check(timer.Tick(values,110000).Length == 0 && timer.Tick(values,112000).Single() == item,
                    "13 分钟独立第二次拉墙提醒");
            }
        }
        var allZero = profile.Variables.ToDictionary(v => v.Id, v => v.Format == ReadFormat.Timer ? 540 : 0);
        Check(!RuleEngine.Compile(profile, profile.Rules[8])(allZero), "采集人数分母为零");
        var custom = RuleEngine.Bind(profile, "[木材] > [食物]*2 || [黄金] == 0", profile.Rules[0]);
        profile.Variables[2] = profile.Variables[2] with { Name = "金矿" };
        Check(RuleEngine.Display(profile, custom).Contains("[金矿]") &&
            RuleEngine.Compile(profile,custom)(allZero) && custom.Uses(profile.Variables[2].Id), "或条件与变量重命名");
        Reject<InvalidDataException>(() => RuleEngine.Bind(profile, "[木材] > System.IO", custom), "拒绝脚本");
        Reject<InvalidDataException>(() => RuleEngine.Bind(profile, "[不存在] == 1", custom), "拒绝未知变量");
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new WorkspaceStore(Path.Combine(dir.FullName, "m0.json"));
            var minimal = """
                {"version":1,"activeId":"11111111-1111-4111-8111-111111111111","profiles":[
                {"id":"11111111-1111-4111-8111-111111111111","name":"旧方案","variables":[
                {"id":"22222222-2222-4222-8222-222222222222","name":"油","format":"Integer","area":null}],
                "rules":[{"variableId":"22222222-2222-4222-8222-222222222222","operator":">=","threshold":500,
                "message":"检查石油","enabled":true}]}]}
                """;
            File.WriteAllText(Path.Combine(dir.FullName, "m0.json"), minimal);
            var old = store.Load();
            Check(old.Settings.Hz == 1 && old.Profiles[0].Rules.Single().Threshold == 500, "M0 实际旧格式兼容");
            old.Settings.PlayerId = "1234567";
            old.Settings.Remember("测试");
            store.Save(old);
            Check(store.Load().Settings.History.Single().Name == "测试", "玩家姓名与设置持久化");
        }
        finally { dir.Delete(true); }
    }

    // 计时器遮挡、重开、三帧投票及异常读数。
    private static void CheckRecognition()
    {
        Check(new Scan("12:60",99).Parse(ReadFormat.Timer) == null && new Scan("41/40",95).Parse(ReadFormat.PopulationLimit) == null
            && new Scan("0",10).Parse(ReadFormat.Integer) == null, "无效时间、人口与低置信度");
        var p = Workspace.Create().Profiles[0];
        var shared = new Region(0.1,0.2,0.1,0.1);
        p.Variables[10] = p.Variables[10] with { Area = shared };
        p.Variables[11] = p.Variables[11] with { Area = shared };
        var votes = new Recognition(p);
        Frame? result = null;
        foreach (var pair in new[] { "40/50", "40/45", "28/30" })
        {
            var scan = new Scan(pair,99);
            result = votes.Push(new() { [p.Variables[10].Id] = scan, [p.Variables[11].Id] = scan }, 100);
        }
        Check(result!.Values.Count == 0, "人口跨帧投票后再次校验");
        p.Variables[9] = p.Variables[9] with { Area = new Region(0,0,0.1,0.1) };
        var engine = new Recognition(p);
        var timer = p.Variables[9].Id;
        var food = p.Variables[0].Id;
        var idle = p.Variables[4].Id;
        Dictionary<Guid,Scan> scans = new() { [timer] = new("10:00",95),[food] = new("880",95),[idle] = new("1",96) };
        Check(engine.Push(scans,0).Timer == null && engine.Push(scans,1000).NewGame, "两帧确认进入游戏");
        scans[food] = new("90",95);
        Check(engine.Push(scans,2000).Values[food] == 90, "新局无历史污染");
        scans[food] = new("880",95);
        var third = engine.Push(scans,3000);
        Check(third.Values[food] == 880 && third.Alerts.Length == 2, "投票与持续触发");
        Check(engine.Push([],4000).Values.Count == 0 && engine.Push(scans,5000).Alerts.Length == 0 &&
            engine.Push(scans,7000).Alerts.Length == 0, "遮挡不保留旧值、不重复单次提醒");
        scans[timer] = new("00:02",99);
        Check(!engine.Push(scans,8000).NewGame && engine.Push(scans,9000).NewGame &&
            engine.Push(scans,11000).Alerts.Single().Message == "有闲置村民","时间回退触发新局并清除冷却");

        // 按每秒一次的实际采集频率回放，覆盖短局重开、单帧误读和局间等待。
        engine = new Recognition(p);
        Frame ReadClock(string text, long ms) => engine.Push(new() { [timer] = new(text, 99) }, ms);
        ReadClock("01:01", 0);
        ReadClock("01:02", 1000);
        Check(ReadClock("00:12", 2000).Timer == null && !ReadClock("01:04", 3000).NewGame &&
            !ReadClock("01:02", 4000).NewGame && !ReadClock("01:05", 5000).NewGame, "单帧误读和两秒抖动不重开");
        Check(ReadClock("00:15", 6000).Timer == null && ReadClock("00:16", 7000).NewGame &&
            !ReadClock("00:17", 8000).NewGame, "回退不足九十秒且错过开局十秒仍只触发一次");
        engine.Push([], 9000);
        Check(ReadClock("00:03", 90000).Timer == null && ReadClock("00:04", 91000).NewGame,
            "长时间停留在结算或大厅后确认新局");
        ReadClock("00:05", 92000);
        Check(ReadClock("00:02", 93000).Timer == null && ReadClock("00:03", 94000).NewGame,
            "确认帧进入两秒容差时保留首帧回退判断");
    }

    private sealed class FakeHttp(params string[] bodies) : HttpMessageHandler
    {
        public int Count;
        // 模拟成功、缺失和延迟补全，检查请求参数。
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken token)
        {
            if (r.RequestUri?.PathAndQuery != "/api/v0/players/5/games/last?include_stats=true") throw new Exception("接口路径");
            var version = typeof(MatchClient).Assembly.GetName().Version!.ToString(3);
            if (r.Headers.UserAgent.ToString() != $"Aoe4Hud/{version}") throw new Exception("对局请求版本不一致");
            var body = bodies[Math.Min(Count++, bodies.Length - 1)];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    // 直接推进虚拟时间，检查补拉上限。
    private sealed class Clock : TimeProvider
    {
        private long ticks;
        // 时间戳与虚拟时间同速。
        public override long GetTimestamp() => ticks;
        // 将定时器延迟折算到虚拟时钟。
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ticks += (long)(dueTime.TotalSeconds * TimestampFrequency);
            return TimeProvider.System.CreateTimer(callback, state, TimeSpan.FromMilliseconds(1), period);
        }
    }

    // 模拟四对四的第二队包含我方，排名分与隐藏分独立处理。
    private static async Task CheckMatches()
    {
        var teams = Enumerable.Range(1,8).Select(n => new { profile_id = n, name = "测试"+n, rating = 1400,
            modes = new { rm_4v4_elo = new { wins_count = 1256, losses_count = 31, win_rate = 91.2 } } }).Chunk(4).ToArray();
        foreach (bool ongoing in new[] { true, false })
        {
            var body = JsonSerializer.Serialize(new { kind = "rm_4v4", ongoing, teams });
            var match = Match.Parse(body, "5");
            Check(match.Allies.Length == 4 && match.Opponents.Length == 4 && match.Allies[0].Self &&
                match.Allies[0].Record.Contains("1k") && match.Missing && match.Allies[0].Rating == 1400,
                "4v4 分组、场次缩写及分数缺失");
            var transport = new FakeHttp(body);
            using var http = new HttpClient(transport);
            await new MatchClient(http,new Clock()).Refresh("5", MatchQuery.InGame, (_,_) => {}, default);
            Check(transport.Count == (ongoing ? 7 : 6), ongoing ? "缺分限六次补查" : "等待对局限五次补查");
            transport.Count = 0;
            await new MatchClient(http,new Clock()).Refresh("5", MatchQuery.Startup, (_,_) => {}, default);
            Check(transport.Count == 1, ongoing ? "启动查询缺分不补查" : "启动查询已结束的对局不重试");
        }
        // 同一局的旧缓存依然标记进行中，随后短暂缺队，最终返回新阵容。
        string Game(long gameId) => JsonSerializer.Serialize(new { game_id = gameId, kind = "rm_4v4", ongoing = true,
            teams = teams.Select(t => t.Select(p => new { p.profile_id, p.rating, mmr = 1500 })) });
        var sync = new FakeHttp(Game(100), """{"kind":"rm_4v4","ongoing":true,"teams":[[],[]]}""", Game(101));
        using var session = new HttpClient(sync);
        var updates = new List<long?>();
        await new MatchClient(session, new Clock()).Refresh("5", MatchQuery.InGame,
            (m, _) => updates.Add(m?.GameId), default, previousGameId: 100);
        Check(sync.Count == 3 && updates.SequenceEqual([null, null, 101L]), "旧局仍进行中或缺队时补查，直到新阵容同步");
        sync.Count = 0;
        updates.Clear();
        await new MatchClient(session, new Clock()).Refresh("5", MatchQuery.Manual,
            (m, _) => updates.Add(m?.GameId), default, previousGameId: 100);
        Check(sync.Count == 1 && updates.Single() == 100, "手动刷新不排除最近一局");
        Reject<InvalidDataException>(() => Match.Parse("""{"kind":"qm_ffa"}""","5"), "混战不展示");
    }
}
