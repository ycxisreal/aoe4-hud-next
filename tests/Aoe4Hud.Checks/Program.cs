using System.Text.Json;
using Aoe4Hud.Core;

namespace Aoe4Hud.Checks;

internal static partial class Program
{
    private static int passed;

    // 使用临时目录验证配置往返，不读取真实玩家的方案。
    private static void Main()
    {
        var temp = Directory.CreateTempSubdirectory("Aoe4HudChecks-");
        try
        {
            var path = Path.Combine(temp.FullName, "profiles.json");
            var store = new WorkspaceStore(path);
            var workspace = store.Load();
            workspace.Validate();
            var original = workspace.Profiles[0];
            var copy = original.Copy("测试文明");
            var idle = original.Variables.Single(v => v.Name == "空闲村民");
            var region = Region.FromDrag(200, 300, 0, 100, 400, 400);
            Check(region == new Region(0, 0.25, 0.5, 0.5), "反向拖动与归一化");
            Reject<InvalidDataException>(() => Region.FromDrag(0, 0, 0, 1, 10, 10), "空区域");
            Reject<InvalidDataException>(() => Region.FromDrag(0, 0, 15, 1, 10, 10), "越界区域");

            copy.Variables[copy.Variables.IndexOf(idle)] = idle with { Name = "未工作村民", Area = region };
            copy.Rules.Clear();
            Check(original.Variables.Contains(idle) && original.Rules.Count == 17, "复制方案后独立编辑");
            foreach (var op in RuleEngine.Operators)
                copy.Rules.Add(new(idle.Id, op, 5, "测试" + op, true));
            copy.Rules.Add(new(idle.Id, ">=", 0, "已停用", false));
            Check(!RuleEngine.Evaluate(copy, new Dictionary<Guid, int>()).Any(), "缺失读数跳过比较");
            foreach (var (value, expected) in new[] { (4, "< <= !="), (5, "<= == >="), (6, "!= >= >") })
            {
                var hits = RuleEngine.Evaluate(copy, new Dictionary<Guid, int> { [idle.Id] = value });
                Check(string.Join(" ", hits.Select(h => h.Operator)) == expected, $"比较运算与停用规则，输入 {value}");
            }

            store.Save(workspace);
            workspace.Profiles.Add(copy);
            workspace.ActiveId = copy.Id;
            store.Save(workspace);
            var loaded = store.Load();
            Check(loaded.ActiveId == copy.Id && loaded.Profiles.Last().Variables.SequenceEqual(copy.Variables)
                && loaded.Profiles.Last().Rules.SequenceEqual(copy.Rules), "当前方案、规则、区域与中文配置往返");
            Check(new WorkspaceStore(path + ".bak").Load().ActiveId == original.Id, "备份上一版本");
            copy.Variables.RemoveAll(v => v.Id == idle.Id);
            Reject<InvalidDataException>(() => store.Save(workspace), "拒绝悬空规则引用");
            Check(store.Load().ActiveId == copy.Id, "无效保存保留原文件");
            File.WriteAllText(path, "{");
            Reject<JsonException>(() => store.Load(), "拒绝损坏配置");
            Check(File.ReadAllText(path) == "{", "读取损坏配置不覆盖");
            CheckRules();
            CheckRecognition();
            CheckMatches().GetAwaiter().GetResult();
            Console.WriteLine($"通过 {passed} 项检查。");
        }
        finally { temp.Delete(true); }
    }

    // 任一检查失败时以非零状态退出。
    private static void Check(bool success, string name)
    {
        if (!success) throw new InvalidOperationException(name);
        Console.WriteLine($"通过  {name}");
        passed++;
    }

    // 验证无效输入抛出预期异常。
    private static void Reject<T>(Action action, string name) where T : Exception
    {
        try { action(); }
        catch (T) { Check(true, name); return; }
        throw new InvalidOperationException(name);
    }
}
