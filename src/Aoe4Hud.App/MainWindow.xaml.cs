using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Aoe4Hud.Core;
using Frame = Aoe4Hud.Core.Frame;

namespace Aoe4Hud.App;

public partial class MainWindow : Window
{
    private readonly Func<IFrameSource> openCapture;
    private readonly WorkspaceStore store;
    private readonly Workspace workspace;
    private Profile Current => workspace.Profiles.Single(p => p.Id == workspace.ActiveId);
    private bool dirty;
    private List<VariableRow> rows = [];

    // 试算值仅保存在当前界面，切换方案时清空，不写入配置。
    private sealed class VariableRow(Variable item, string sample) : INotifyPropertyChanged
    {
        public Variable Item { get; } = item;
        public string Sample { get; set; } = sample;
        public string Live { get; private set; } = "—";
        public string Detail { get; private set; } = "尚无读数";
        public event PropertyChangedEventHandler? PropertyChanged;

        // 更新读数时保留试算框的焦点和手填内容。
        public void Update(Frame? frame)
        {
            var scan = frame?.Scans.GetValueOrDefault(Item.Id);
            Live = frame != null && frame.Values.TryGetValue(Item.Id, out var n)
                ? Item.Format == ReadFormat.Timer ? $"{n/60:00}:{n%60:00}" : n.ToString() : "—";
            Detail = scan == null ? "尚无读数" : $"{frame!.Stamp:HH:mm:ss}   原文 {scan.Raw}   置信度 {scan.Confidence}%";
            PropertyChanged?.Invoke(this, new(nameof(Live)));
            PropertyChanged?.Invoke(this, new(nameof(Detail)));
        }

        public string Format => Editor.Formats[Item.Format];
        public string Location => Item.Area is { } r
            ? $"{r.X:P2}   {r.Y:P2}   {r.Width:P2}   {r.Height:P2}" : "未标定";
    }

    // 初始化配置编辑会话。
    public MainWindow(WorkspaceStore store, Workspace workspace) : this(store, workspace, () => new CaptureSession()) { }

    // 实时采集与截图回放共用窗口、调度和规则逻辑。
    internal MainWindow(WorkspaceStore store, Workspace workspace, Func<IFrameSource> openCapture,
        HttpMessageHandler? transport = null)
    {
        http = transport == null ? new HttpClient() : new HttpClient(transport);
        http.Timeout = TimeSpan.FromSeconds(10);
        this.openCapture = openCapture;
        InitializeComponent();
        Title += $"  ·  v{typeof(MainWindow).Assembly.GetName().Version!.ToString(3)}";
        this.store = store;
        this.workspace = workspace;
        RefreshProfiles();
        Status.Text = "选择变量框选，或从「新建」导入旧版标定。";
        SourceInitialized += RegisterKeys;
        Closed += Release;
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
    }

    // 使用快照更新列表，避免重建下拉框时意外触发切换。
    private void RefreshProfiles()
    {
        ProfileList.ItemsSource = workspace.Profiles.ToArray();
        ProfileList.SelectedItem = Current;
        RefreshTables();
    }

    // 按变量标识保留当前方案内的手动输入，同时刷新规则引用的名称。
    private void RefreshTables()
    {
        var samples = rows.ToDictionary(row => row.Item.Id, row => row.Sample);
        rows = Current.Variables.Select(v => new VariableRow(v, samples.GetValueOrDefault(v.Id, ""))).ToList();
        VariableGrid.ItemsSource = rows;
        Counts.Text = $"已标定 {rows.Count(r => r.Item.Area != null)} / {rows.Count}    ·    已启用 {Current.Rules.Count(r => r.Enabled)} 条规则";
        if (Current.Screen != null && Current.Screen != ScreenReader.Signature)
            Counts.Text = $"原屏幕 {Current.Screen}，请复核标定";
        RuleGrid.ItemsSource = Current.Rules.Select(rule => new
        {
            State = rule.Enabled ? "启用" : "停用",
            Condition = RuleEngine.Display(Current, rule) + (rule.Targets.Length > 0 ? $"  @ {rule.Targets}s" : ""),
            Timing = rule.Once || rule.Targets.Length > 0 ? $"{rule.Hold}s  /  单次" : $"{rule.Hold}s  /  {rule.Cooldown}s  /  +{rule.Increment}s",
            rule.Message
        }).ToList();
    }

    // 汇总修改状态，保存前只更新内存。
    private void Changed()
    {
        dirty = true;
        Status.Text = "有未保存的修改";
        RefreshTables();
        if (running != null) Restart();
        else Report();
    }

    // 切换时只重置临时读数，保留其他方案未保存的编辑。
    private void SwitchProfile(object sender, SelectionChangedEventArgs e)
    {
        if (ProfileList.SelectedItem is not Profile selected || selected.Id == workspace.ActiveId) return;
        workspace.ActiveId = selected.Id;
        rows.Clear();
        Changed();
    }

    // 创建空白方案。
    private void NewProfile(object sender, RoutedEventArgs e) => CreateProfile(false);

    // 复制当前方案，保留变量、标定和规则。
    private void CopyProfile(object sender, RoutedEventArgs e) => CreateProfile(true);

    // 新建后立即切换到新方案。
    private void CreateProfile(bool copy)
    {
        var name = new Editor(this, copy ? "复制方案" : "新建方案", "方案名称",
            copy ? Current.Name + " 副本" : "", workspace.Profiles.Select(p => p.Name)).AskName();
        if (name is null) return;
        var profile = copy ? Current.Copy(name) :
            new Profile { Id = Guid.NewGuid(), Name = name, Variables = [], Rules = [] };
        AddProfile(profile);
    }

    // 修改方案显示名，仍通过原标识选中。
    private void RenameProfile(object sender, RoutedEventArgs e)
    {
        var name = new Editor(this, "重命名方案", "方案名称", Current.Name,
            workspace.Profiles.Where(p => p != Current).Select(p => p.Name)).AskName();
        if (name is null) return;
        Current.Name = name;
        RefreshProfiles();
        Changed();
    }

    // 至少保留一个方案，删除前确认影响范围。
    private void DeleteProfile(object sender, RoutedEventArgs e)
    {
        if (workspace.Profiles.Count == 1) { Info("至少保留一个方案。"); return; }
        if (!Confirm($"删除「{Current.Name}」及其全部变量、标定与规则？")) return;
        workspace.Profiles.Remove(Current);
        workspace.ActiveId = workspace.Profiles[0].Id;
        rows.Clear();
        RefreshProfiles();
        Changed();
    }

    // 读取当前变量行，在未选择时提示。
    private Variable? SelectedVariable()
    {
        if (VariableGrid.SelectedItem is VariableRow row) return row.Item;
        Info("请先选中一个变量。");
        return null;
    }

    // 添加没有预设区域的变量。
    private void AddVariable(object sender, RoutedEventArgs e) => UpdateVariable(null);

    // 打开选中变量的属性。
    private void EditVariable(object sender, RoutedEventArgs e)
    {
        if (SelectedVariable() is { } variable) UpdateVariable(variable);
    }

    // 变量名称在方案内唯一。
    private void UpdateVariable(Variable? old)
    {
        var editor = new Editor(this, old is null ? "添加变量" : "编辑变量", "变量名称", old?.Name ?? "",
            Current.Variables.Where(v => v != old).Select(v => v.Name));
        if (editor.AskVariable(old) is { } variable) ReplaceVariable(variable);
    }

    // 提交变量变更并滚动到目标行，方便连续标定。
    private void ReplaceVariable(Variable variable)
    {
        var index = Current.Variables.FindIndex(v => v.Id == variable.Id);
        if (index < 0) Current.Variables.Add(variable);
        else Current.Variables[index] = variable;
        Changed();
        VariableGrid.SelectedItem = rows.Single(r => r.Item.Id == variable.Id);
        VariableGrid.ScrollIntoView(VariableGrid.SelectedItem);
    }

    // 已引用的变量必须先解除关联。
    private void DeleteVariable(object sender, RoutedEventArgs e)
    {
        if (SelectedVariable() is not { } variable) return;
        if (Current.Rules.Any(r => r.Uses(variable.Id)))
        {
            Info("该变量仍被规则引用，请先修改或删除相关规则。");
            return;
        }
        if (!Confirm($"删除变量「{variable.Name}」及其区域？")) return;
        Current.Variables.Remove(variable);
        Changed();
    }

    // 暂时隐藏编辑器以露出底层游戏窗口，取消框选不改变原区域。
    private void Calibrate(object sender, RoutedEventArgs e)
    {
        if (SelectedVariable() is not { } variable) return;
        CalibrateScreen(new CalibrationWindow(variable), variable);
    }

    // 清除区域后仍可继续编辑变量和规则。
    private void ClearArea(object sender, RoutedEventArgs e)
    {
        if (SelectedVariable() is { Area: not null } variable && Confirm("清除当前变量的标定区域？"))
            ReplaceVariable(variable with { Area = null });
    }

    // 新规则默认启用。
    private void AddRule(object sender, RoutedEventArgs e) => UpdateRule(-1);

    // 按选中行修改，允许存在相同内容的多条规则。
    private void EditRule(object sender, RoutedEventArgs e)
    {
        if (RuleGrid.SelectedIndex < 0) { Info("请先选中一条规则。"); return; }
        UpdateRule(RuleGrid.SelectedIndex);
    }

    // 添加和修改使用同一个规则编辑器。
    private void UpdateRule(int index)
    {
        if (Current.Variables.Count == 0) { Info("请先添加变量。"); return; }
        var old = index < 0 ? null : Current.Rules[index];
        var editor = new Editor(this, old is null ? "添加规则" : "编辑规则", "提醒内容", old?.Message ?? "", []);
        if (editor.AskRule(Current, old) is not { } rule) return;
        if (index < 0) Current.Rules.Add(rule);
        else Current.Rules[index] = rule;
        Changed();
        RuleGrid.SelectedIndex = index < 0 ? Current.Rules.Count - 1 : index;
        RuleGrid.ScrollIntoView(RuleGrid.SelectedItem);
    }

    // 切换启用状态后停留在当前行。
    private void ToggleRule(object sender, RoutedEventArgs e)
    {
        var index = RuleGrid.SelectedIndex;
        if (index < 0) { Info("请先选中一条规则。"); return; }
        var rule = Current.Rules[index];
        Current.Rules[index] = rule with { Enabled = !rule.Enabled };
        Changed();
        RuleGrid.SelectedIndex = index;
        RuleGrid.ScrollIntoView(RuleGrid.SelectedItem);
    }

    // 删除当前选中的提醒。
    private void DeleteRule(object sender, RoutedEventArgs e)
    {
        var index = RuleGrid.SelectedIndex;
        if (index < 0) { Info("请先选中一条规则。"); return; }
        if (!Confirm($"删除规则「{Current.Rules[index].Message}」？")) return;
        Current.Rules.RemoveAt(index);
        Changed();
    }

    // 将手填读数转换为单帧输入，直接调用核心规则引擎。
    private void Preview(object sender, RoutedEventArgs e)
    {
        var values = new Dictionary<Guid, int>();
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Sample)) continue;
            if (!int.TryParse(row.Sample, out var n) || n < 0)
            {
                Info($"「{row.Item.Name}」的试算值应为非负整数。");
                return;
            }
            values.Add(row.Item.Id, n);
        }
        if (values.Count == 0) { Info("请至少填写一个试算值。"); return; }
        var hits = RuleEngine.Evaluate(Current, values).Select(r => r.Message).ToList();
        Info(hits.Count == 0 ? "没有命中启用的规则。" : $"命中 {hits.Count} 条规则\n\n" + string.Join("\n", hits));
    }

    // 保存全部方案及当前选择。
    private void SaveClick(object sender, RoutedEventArgs e) => Save();

    // 保存失败时保留窗口，允许用户重试。
    private bool Save()
    {
        try
        {
            store.Save(workspace);
            dirty = false;
            Status.Text = $"已保存 {workspace.Profiles.Count} 个方案  ·  {DateTime.Now:HH:mm:ss}";
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Info($"保存失败，修改仍保留在窗口中。\n{ex.Message}");
            return false;
        }
    }

    // 关闭控制台只隐藏窗口，保留识别、托盘和未保存的编辑。
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!exiting && tray != null)
        {
            e.Cancel = true;
            Hide();
            if (hud?.IsVisible != true) ShowHud();
            return;
        }
        if (!dirty) return;
        var answer = MessageBox.Show(this, "关闭前保存全部方案？", Title, MessageBoxButton.YesNoCancel);
        e.Cancel = answer == MessageBoxResult.Cancel || (answer == MessageBoxResult.Yes && !Save());
        if (e.Cancel) exiting = false;
    }

    // 统一显示操作反馈。
    private void Info(string text) => MessageBox.Show(this, text, "AoE4 HUD");

    // 删除类操作须确认。
    private bool Confirm(string text) => MessageBox.Show(this, text, "AoE4 HUD",
        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
}
