using System.Windows;
using Aoe4Hud.Core;

namespace Aoe4Hud.App;

public partial class Editor : Window
{
    internal static readonly Dictionary<ReadFormat, string> Formats = new()
    {
        [ReadFormat.Integer] = "整数", [ReadFormat.Timer] = "时间（秒）",
        [ReadFormat.PopulationUsed] = "已用人口", [ReadFormat.PopulationLimit] = "人口上限"
    };
    private readonly IEnumerable<string> taken;
    private Profile? source;
    private Rule? result;

    // 复用名称输入区域。只有确认后才由调用方替换数据。
    public Editor(Window owner, string title, string label, string value, IEnumerable<string> taken)
    {
        InitializeComponent();
        Owner = owner;
        Title = title;
        Label.Text = label;
        Input.Text = value;
        this.taken = taken;
        Input.SelectAll();
        Input.Focus();
    }

    // 获取唯一名称，取消不修改原值。
    public string? AskName() => ShowDialog() == true ? Input.Text.Trim() : null;

    // 变量改名时保留标识及区域，避免规则失效。
    public Variable? AskVariable(Variable? old)
    {
        VariableOptions.Visibility = Visibility.Visible;
        Format.ItemsSource = Formats;
        Format.SelectedValue = old?.Format ?? ReadFormat.Integer;
        return AskName() is { } name
            ? new(old?.Id ?? Guid.NewGuid(), name, (ReadFormat)Format.SelectedValue, old?.Area)
            : null;
    }

    // 限制为当前方案内的变量和允许的比较符。
    public Rule? AskRule(Profile profile, Rule? old)
    {
        RuleOptions.Visibility = Visibility.Visible;
        VariableList.ItemsSource = profile.Variables;
        VariableList.SelectedValue = old?.VariableId ?? profile.Variables[0].Id;
        Operator.ItemsSource = RuleEngine.Operators;
        Operator.SelectedItem = old?.Operator ?? ">=";
        Threshold.Text = (old?.Threshold ?? 1).ToString();
        Enabled.IsChecked = old?.Enabled ?? true;
        source = profile;
        MaxHeight = SystemParameters.WorkArea.Height - 30;
        Width = 532;
        Hold.Text = (old?.Hold ?? 2).ToString();
        Cooldown.Text = (old?.Cooldown ?? 15).ToString();
        Increment.Text = (old?.Increment ?? 0).ToString();
        Once.IsChecked = old?.Once ?? false;
        Targets.Text = old?.Targets ?? "";
        Advanced.IsChecked = old?.Formula != null;
        if (old != null) Expression.Text = RuleEngine.Display(profile, old);
        ChangeMode(this, new RoutedEventArgs());
        return AskName() != null ? result : null;
    }

    // 保留当前简单条件作为组合公式的起点。
    private void ChangeMode(object sender, RoutedEventArgs e)
    {
        bool advanced = Advanced.IsChecked == true;
        Simple.Visibility = advanced ? Visibility.Collapsed : Visibility.Visible;
        Complex.Visibility = Insert.Visibility = advanced ? Visibility.Visible : Visibility.Collapsed;
        if (advanced && Expression.Text.Length == 0 && VariableList.SelectedItem is Variable v)
            Expression.Text = $"{RuleEngine.Label(v)} {Operator.SelectedItem} {Threshold.Text}";
    }

    // 在光标处插入变量名。
    private void InsertVariable(object sender, RoutedEventArgs e)
    {
        if (VariableList.SelectedItem is not Variable item) return;
        Expression.SelectedText = RuleEngine.Label(item);
        Expression.CaretIndex = Expression.SelectionStart + Expression.SelectionLength;
        Expression.Focus();
    }

    // 校验并编译完整条件后才允许关闭。
    private Rule Build(string message)
    {
        if (!int.TryParse(Hold.Text, out var hold) || !int.TryParse(Cooldown.Text, out var cooldown) ||
            !int.TryParse(Increment.Text, out var increment) || Math.Min(hold, Math.Min(cooldown,increment)) < 0)
            throw new System.IO.InvalidDataException("持续、冷却与递增应为非负整数。");
        var advanced = Advanced.IsChecked == true;
        if (!int.TryParse(advanced ? "0" : Threshold.Text, out var n) || n < 0)
            throw new System.IO.InvalidDataException("阈值应为非负整数。");
        var rule = new Rule((Guid)VariableList.SelectedValue, (string)Operator.SelectedItem, n, message, Enabled.IsChecked == true)
        {
            Hold = hold, Cooldown = cooldown, Increment = increment, Once = Once.IsChecked == true,
            Targets = Targets.Text.Trim().Replace('，', ',')
        };
        rule.Times();
        return advanced ? RuleEngine.Bind(source!, Expression.Text.Trim().Replace('−','-'), rule) : rule;
    }

    // 在弹窗内展示输入错误，保留未完成的编辑。
    private void Confirm(object sender, RoutedEventArgs e)
    {
        var value = Input.Text.Trim();
        if (value.Length == 0) Error.Text = "内容不能为空。";
        else if (taken.Contains(value, StringComparer.OrdinalIgnoreCase)) Error.Text = "名称已存在。";
        else
        {
            try
            {
                if (source != null) result = Build(value);
                DialogResult = true;
            }
            catch (System.IO.InvalidDataException ex) { Error.Text = ex.Message; }
        }
    }
}
