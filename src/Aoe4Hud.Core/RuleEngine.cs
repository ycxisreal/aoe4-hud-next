using System.Globalization;
using System.Text.RegularExpressions;

namespace Aoe4Hud.Core;

public delegate bool Condition(IReadOnlyDictionary<Guid, int> values);

public static class RuleEngine
{
    public static IReadOnlyList<string> Operators { get; } = ["<", "<=", "==", "!=", ">=", ">"];
    private static readonly Regex Reference = new(@"\[((?:[^\]]|\]\])*)\]");

    // 变量名中的右方括号写两次，支持自由命名。
    public static string Label(Variable v) => "[" + v.Name.Replace("]", "]]") + "]";

    // 将界面公式转换成稳定标识。条件仅允许声明式运算，不执行脚本。
    public static Rule Bind(Profile profile, string expression, Rule rule)
    {
        Guid? first = null;
        var formula = Reference.Replace(expression, m =>
        {
            var item = profile.Variables.Find(v => Label(v) == m.Value)
                ?? throw new InvalidDataException($"找不到变量 {m.Value}");
            first ??= item.Id;
            return $"[{item.Id}]";
        });
        var result = rule with { Formula = formula, VariableId = first ?? throw new InvalidDataException("公式请至少引用一个变量。") };
        Compile(profile, result);
        return result;
    }

    // 将稳定标识还原为可编辑的条件。
    public static string Display(Profile profile, Rule rule) => rule.Formula is null
        ? $"{Label(profile.Variables.Single(v => v.Id == rule.VariableId))} {rule.Operator} {rule.Threshold}"
        : Reference.Replace(rule.Formula, m => Label(profile.Variables.Single(v => $"[{v.Id}]" == m.Value)));

    // 先解析各个比较式，且优先于或。除零、缺值或溢出时当前分支不成立。
    public static Condition Compile(Profile profile, Rule rule)
    {
        if (rule.Formula is null)
            return values => values.TryGetValue(rule.VariableId, out int n) && Compare(n, rule.Operator, rule.Threshold);
        if (rule.Formula.Length > 8192 || !rule.Formula.Contains($"[{rule.VariableId}]"))
            throw new InvalidDataException("公式过长或缺少主变量。");
        var alternatives = rule.Formula.Split("||").Select(group =>
            group.Split("&&").Select(term => new Parser(profile, term).Parse()).ToArray()).ToArray();
        return values => alternatives.Any(group => group.All(test => test(values)));
    }

    // 试算检查当前帧，不等待持续时间和冷却。
    public static IEnumerable<Rule> Evaluate(Profile profile, IReadOnlyDictionary<Guid, int> values)
    {
        foreach (var rule in profile.Rules)
            if (rule.Enabled && Compile(profile, rule)(values) &&
                (rule.Times() is not [var first, ..] || values.TryGetValue(rule.VariableId, out var n) && n >= first))
                yield return rule;
    }

    // 所有比较共用十进制运算，避免比例边界出现二进制误差。
    private static bool Compare(decimal a, string op, decimal b) => op switch
    {
        "<" => a < b, "<=" => a <= b, "==" => a == b, "!=" => a != b, ">=" => a >= b, ">" => a > b,
        _ => throw new InvalidDataException("不支持的比较符。")
    };

    private delegate decimal? Value(IReadOnlyDictionary<Guid, int> values);

    // 递归下降解析算术表达式，限制嵌套深度与输入长度。
    private sealed class Parser(Profile profile, string input)
    {
        private int pos;

        // 要求恰好一个比较符，拒绝剩余字符。
        public Condition Parse()
        {
            var left = Sum(0);
            var op = Operators.OrderByDescending(s => s.Length).FirstOrDefault(Take)
                ?? throw new InvalidDataException("每个条件需要一个比较符。");
            var right = Sum(0);
            if (pos != input.Length) throw new InvalidDataException("条件之间请使用 && 或 ||。");
            return values =>
            {
                try { return left(values) is decimal a && right(values) is decimal b && Compare(a, op, b); }
                catch (ArithmeticException) { return false; }
            };
        }

        // 跳过空格后精确匹配符号。
        private bool Take(string symbol)
        {
            while (pos < input.Length && char.IsWhiteSpace(input[pos])) pos++;
            if (!input.AsSpan(pos).StartsWith(symbol, StringComparison.Ordinal)) return false;
            pos += symbol.Length;
            return true;
        }

        // 加减运算按从左至右结合。
        private Value Sum(int level)
        {
            var result = Product(level);
            while (Take("+") || Take("-"))
            {
                var add = input[pos - 1] == '+';
                var left = result;
                var right = Product(level);
                result = v => add ? left(v) + right(v) : left(v) - right(v);
            }
            return result;
        }

        // 乘除优先于加减。
        private Value Product(int level)
        {
            var result = Atom(level);
            while (Take("*") || Take("/"))
            {
                var multiply = input[pos - 1] == '*';
                var left = result;
                var right = Atom(level);
                result = v => multiply ? left(v) * right(v) : left(v) / right(v);
            }
            return result;
        }

        // 只接受数字、括号和本方案的变量。
        private Value Atom(int level)
        {
            if (level > 24) throw new InvalidDataException("公式嵌套过深。");
            if (Take("("))
            {
                var inner = Sum(level + 1);
                if (!Take(")")) throw new InvalidDataException("缺少右括号。");
                return inner;
            }
            if (Take("["))
            {
                var end = input.IndexOf(']', pos);
                if (end < 0 || !Guid.TryParseExact(input[pos..end], "D", out var id) ||
                    input[pos..end] != id.ToString() || !profile.Variables.Any(v => v.Id == id))
                    throw new InvalidDataException("公式引用了无效变量。");
                pos = end + 1;
                return v => v.TryGetValue(id, out var n) ? n : null;
            }
            var start = pos;
            while (pos < input.Length && (char.IsAsciiDigit(input[pos]) || input[pos] == '.')) pos++;
            if (!decimal.TryParse(input[start..pos], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                throw new InvalidDataException("请使用数字或 [变量名]，用括号调整算术顺序。");
            return _ => number;
        }
    }
}

public sealed class RuleSession
{
    private sealed class State(Rule rule, Condition test, int? target)
    {
        private long? since;
        private long last = long.MinValue / 2;
        private long extra;
        private bool fired;

        // 持续命中时递增冷却，中断时清除累计量并保留基础节流。
        public Rule? Tick(IReadOnlyDictionary<Guid, int> values, long ms)
        {
            if (fired || !test(values) || (target.HasValue &&
                (!values.TryGetValue(rule.VariableId, out int now) || now < target.Value)))
            {
                since = null;
                extra = 0;
                return null;
            }
            since ??= ms;
            if (ms - since < rule.Hold * 1000L || ms - last < rule.Cooldown * 1000L + extra) return null;
            if (last >= since) extra += rule.Increment * 1000L;
            last = ms;
            fired = rule.Once || target.HasValue;
            return rule;
        }
    }

    private readonly List<State> states = [];

    // 每个时间点独立计时，切换对局或方案时创建新会话。
    public RuleSession(Profile profile)
    {
        foreach (var rule in profile.Rules.Where(r => r.Enabled))
        {
            var test = RuleEngine.Compile(profile, rule);
            var times = rule.Times();
            if (times.Length == 0) states.Add(new(rule, test, null));
            foreach (var point in times) states.Add(new(rule, test, point));
        }
    }

    // 一帧只推进一次，传入单调时钟毫秒数。
    public Rule[] Tick(IReadOnlyDictionary<Guid, int> values, long ms) =>
        states.Select(state => state.Tick(values, ms)).OfType<Rule>().ToArray();
}
