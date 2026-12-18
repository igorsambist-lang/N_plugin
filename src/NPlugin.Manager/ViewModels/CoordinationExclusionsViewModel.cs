using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using NPlugin.Core.Coordination;
using NPlugin.UI.Infrastructure;

namespace NPlugin.Manager.ViewModels;

public sealed class CoordinationParameterOption
{
    public string Id { get; set; }
    public string Label { get; set; }

    public static IEnumerable<CoordinationParameterOption> Create(IEnumerable<SharedParameterDefinition> definitions)
    {
        var builtIn = new Dictionary<string, string>
        {
            ["LcRevitPropertyElementCategory"] = "Категория",
            ["LcRevitPropertyElementFamily"] = "Семейство",
            ["LcRevitPropertyElementType"] = "Тип",
            ["LcRevitPropertyElementId"] = "ID элемента",
            ["Level"] = "Уровень",
            ["Reference Level"] = "Базовый уровень",
            ["System Name"] = "Имя системы",
            ["System Type"] = "Тип системы",
            ["Diameter"] = "Диаметр",
            ["Width"] = "Ширина",
            ["Height"] = "Высота",
            ["Phase Created"] = "Стадия создания",
        };
        foreach (var option in builtIn)
            yield return new CoordinationParameterOption { Id = "LcRevitData|" + option.Key, Label = option.Value };
        foreach (var definition in definitions.OrderBy(item => item.Name).ThenBy(item => item.GroupName))
            yield return new CoordinationParameterOption
            {
                Id = NwcSharedParameterResolver.GroupingPrefix + definition.Guid.ToString("D"),
                Label = definition.Name + (string.IsNullOrWhiteSpace(definition.GroupName) ? " · ФОП" : " · " + definition.GroupName),
            };
    }
}

public sealed class ExclusionNodeVm : ViewModelBase
{
    public ExclusionNode Model { get; }
    public ObservableCollection<ExclusionNodeVm> Children { get; } = new ObservableCollection<ExclusionNodeVm>();
    public ExclusionNodeVm(ExclusionNode model)
    {
        Model = model ?? new ExclusionNode();
        Model.Children = Model.Children ?? new List<ExclusionNode>();
        foreach (var child in Model.Children) Children.Add(new ExclusionNodeVm(child));
    }
    public string LogicalOperator { get => Model.LogicalOperator; set { Model.LogicalOperator = value; OnPropertyChanged(); } }
    public ExclusionCondition Condition => Model.Condition;
    public int Depth { get; set; }
    public System.Windows.Thickness Indent => new System.Windows.Thickness(Depth * 8, 0, 0, 0);

    public string CategoryText
    {
        get => Condition == null ? "" : (Condition.NavisworksMatchFlags.GetValueOrDefault() & 2) != 0
            ? Condition.CategoryDisplayName : Condition.CategoryStableId;
        set
        {
            if (Condition == null) return;
            if ((Condition.NavisworksMatchFlags.GetValueOrDefault() & 2) != 0) Condition.CategoryDisplayName = value;
            else Condition.CategoryStableId = value;
        }
    }

    public string PropertyText
    {
        get => Condition == null ? "" : !string.IsNullOrWhiteSpace(Condition.ParameterGuid)
            ? Condition.ParameterGuid : (Condition.NavisworksMatchFlags.GetValueOrDefault() & 8) != 0
            ? Condition.PropertyDisplayName : Condition.PropertyStableId;
        set
        {
            if (Condition == null) return;
            if (Guid.TryParse(value, out var guid)) Condition.ParameterGuid = guid.ToString("D");
            else
            {
                Condition.ParameterGuid = "";
                if ((Condition.NavisworksMatchFlags.GetValueOrDefault() & 8) != 0) Condition.PropertyDisplayName = value;
                else Condition.PropertyStableId = value;
            }
        }
    }

    public ExclusionOperator Operator
    {
        get => Condition?.Operator ?? ExclusionOperator.Equal;
        set { if (Condition != null) { Condition.Operator = value; OnPropertyChanged(nameof(ValueText)); } }
    }

    public string ValueText
    {
        get => Operator == ExclusionOperator.InList ? ValuesText : Condition?.Value ?? "";
        set
        {
            if (Condition == null) return;
            if (Operator == ExclusionOperator.InList) ValuesText = value;
            else Condition.Value = value;
        }
    }
    public bool IsCondition => Model.Condition != null;
    public bool IsGroup => Model.Condition == null;
    public string ValuesText
    {
        get => Model.Condition == null ? "" : string.Join("|", Model.Condition.Values ?? new List<string>());
        set { if (Model.Condition != null) Model.Condition.Values = (value ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).ToList(); }
    }
    public string ParameterOptionId
    {
        get => Condition == null ? null : Guid.TryParse(Condition.ParameterGuid, out var guid)
            ? NwcSharedParameterResolver.GroupingPrefix + guid.ToString("D")
            : Condition.CategoryStableId + "|" + Condition.PropertyStableId;
        set
        {
            if (Condition == null || string.IsNullOrWhiteSpace(value)) return;
            if (NwcSharedParameterResolver.TryGroupingGuid(value, out var guid))
            {
                Condition.ParameterGuid = guid.ToString("D");
                Condition.NavisworksMatchFlags = null;
                Condition.CategoryStableId = "";
                Condition.PropertyStableId = "";
            }
            else
            {
                var ids = value.Split('|');
                if (ids.Length != 2) return;
                Condition.ParameterGuid = "";
                Condition.NavisworksMatchFlags = null;
                Condition.CategoryStableId = ids[0];
                Condition.PropertyStableId = ids[1];
            }
            Refresh();
        }
    }
    public string ObjectCategory
    {
        get => Condition?.CategoryStableId == "LcRevitData" &&
               Condition.PropertyStableId == "LcRevitPropertyElementCategory" &&
               Condition.Operator == ExclusionOperator.InList
            ? string.Join("|", Condition.Values ?? new List<string>())
            : null;
        set
        {
            if (Condition == null || string.IsNullOrWhiteSpace(value)) return;
            Condition.CategoryStableId = "LcRevitData";
            Condition.PropertyStableId = "LcRevitPropertyElementCategory";
            Condition.ParameterGuid = "";
            Condition.NavisworksMatchFlags = null;
            Condition.Operator = ExclusionOperator.InList;
            ValuesText = value;
            Refresh();
            OnPropertyChanged(nameof(ValuesText));
        }
    }
    public void Refresh()
    {
        OnPropertyChanged(nameof(LogicalOperator));
        OnPropertyChanged(nameof(Condition));
        OnPropertyChanged(nameof(ParameterOptionId));
        OnPropertyChanged(nameof(CategoryText));
        OnPropertyChanged(nameof(PropertyText));
        OnPropertyChanged(nameof(Operator));
        OnPropertyChanged(nameof(ValueText));
        OnPropertyChanged(nameof(IsCondition));
        OnPropertyChanged(nameof(IsGroup));
    }
}

public sealed class ExclusionScopeTargetVm
{
    public string Value { get; set; }
    public string DisplayName { get; set; }
}

public sealed class ExclusionRuleVm : ViewModelBase
{
    private readonly CoordinationTask _task;
    public ExclusionRule Model { get; }
    public ObservableCollection<ExclusionScopeTargetVm> ScopeTargets { get; } = new ObservableCollection<ExclusionScopeTargetVm>();
    public ExclusionRuleVm(ExclusionRule model, CoordinationTask task)
    {
        Model = model;
        _task = task;
        if (Model.Root == null) Model.Root = new ExclusionNode();
        Root = new ExclusionNodeVm(Model.Root);
        if (Model.Scope == "Section" && string.IsNullOrWhiteSpace(Model.SectionCode) && !string.IsNullOrWhiteSpace(Model.ModelId))
        {
            var source = task.Models.FirstOrDefault(item => item.ModelId == Model.ModelId || item.RepresentationId == Model.ModelId);
            Model.SectionCode = source?.SectionCode ?? Model.ModelId;
            Model.ModelId = "";
        }
        RefreshScopeTargets();
    }
    public string Name { get => Model.Name; set { Model.Name = value; OnPropertyChanged(); } }
    public string Folder => string.IsNullOrWhiteSpace(Model.TemplateFolder) ? "Мои наборы" : Model.TemplateFolder;
    public bool IsEnabled { get => Model.IsEnabled; set { Model.IsEnabled = value; OnPropertyChanged(); } }
    public string Scope
    {
        get => Model.Scope;
        set
        {
            if (Model.Scope != value)
            {
                if (value != "Model") Model.ModelId = "";
                if (value != "Section") Model.SectionCode = "";
                if (value != "Test") Model.TestId = "";
            }
            Model.Scope = value;
            OnPropertyChanged();
            RefreshScopeTargets();
        }
    }
    public string ScopeValue
    {
        get => Model.Scope == "Section" ? Model.SectionCode : Model.Scope == "Test" ? Model.TestId : Model.ModelId;
        set
        {
            if (Model.Scope == "Section") Model.SectionCode = value ?? "";
            else if (Model.Scope == "Test") Model.TestId = value ?? "";
            else if (Model.Scope == "Model") Model.ModelId = value ?? "";
            OnPropertyChanged();
        }
    }
    public string ModelId { get => Model.ModelId; set { Model.ModelId = value; OnPropertyChanged(); OnPropertyChanged(nameof(ScopeValue)); } }
    public string TestId { get => Model.TestId; set { Model.TestId = value; OnPropertyChanged(); OnPropertyChanged(nameof(ScopeValue)); } }
    public string Side { get => Model.Side; set { Model.Side = value; OnPropertyChanged(); } }
    public bool HasScopeTarget => Model.Scope == "Section" || Model.Scope == "Model" || Model.Scope == "Test";
    public string ScopeValueHint => Model.Scope == "Section" ? "SectionCode раздела" : Model.Scope == "Test" ? "TestId проверки" : "ModelId модели";
    public ExclusionNodeVm Root { get; }

    private void RefreshScopeTargets()
    {
        ScopeTargets.Clear();
        if (Model.Scope == "Section")
        {
            foreach (var model in _task.Models.Where(item => !string.IsNullOrWhiteSpace(item.SectionCode))
                         .GroupBy(item => item.SectionCode, StringComparer.OrdinalIgnoreCase).Select(group => group.First()))
                ScopeTargets.Add(new ExclusionScopeTargetVm { Value = model.SectionCode, DisplayName = model.SectionCode });
        }
        else if (Model.Scope == "Model")
        {
            foreach (var model in _task.Models)
                ScopeTargets.Add(new ExclusionScopeTargetVm { Value = model.ModelId, DisplayName = model.DisplayName + " · " + model.ModelId });
        }
        else if (Model.Scope == "Test")
        {
            foreach (var test in _task.Tests.Where(item => item.State != ClashPlanState.Excluded))
                ScopeTargets.Add(new ExclusionScopeTargetVm { Value = test.TestId, DisplayName = test.DisplayName });
        }
        if (HasScopeTarget && !string.IsNullOrWhiteSpace(ScopeValue) && ScopeTargets.All(item => item.Value != ScopeValue))
            ScopeTargets.Add(new ExclusionScopeTargetVm { Value = ScopeValue, DisplayName = ScopeValue });
        OnPropertyChanged(nameof(ScopeValue));
        OnPropertyChanged(nameof(HasScopeTarget));
        OnPropertyChanged(nameof(ScopeValueHint));
    }
}

public sealed class ExclusionPresetVm
{
    public string Name { get; set; }
    public string Description { get; set; }
    public string Risk { get; set; }
    public Func<ExclusionRule> Create { get; set; }
}

public sealed class CoordinationExclusionsViewModel : ViewModelBase
{
    private readonly CoordinationTask _task;
    private List<NwcModelAnalysis> _analyses = new List<NwcModelAnalysis>();
    private ExclusionRuleVm _selectedRule;
    private ExclusionNodeVm _selectedNode;
    private string _status = "Выберите область и условия. Предпросмотр областей доступен без анализа NWC.";

    public ObservableCollection<ExclusionRuleVm> Rules { get; } = new ObservableCollection<ExclusionRuleVm>();
    public ObservableCollection<ExclusionNodeVm> ConditionRows { get; } = new ObservableCollection<ExclusionNodeVm>();
    public ObservableCollection<ExclusionPresetVm> Presets { get; } = new ObservableCollection<ExclusionPresetVm>();
    public ObservableCollection<string> PropertyCategories { get; } = new ObservableCollection<string>();
    public ObservableCollection<string> PropertyStableIds { get; } = new ObservableCollection<string>();
    public Dictionary<string, string> Scopes { get; } = new Dictionary<string, string>
    {
        ["Project"] = "Проект", ["Section"] = "Раздел", ["Model"] = "Модель",
        ["Test"] = "Проверка", ["Side"] = "Сторона проверки",
    };
    public Dictionary<string, string> LogicalOperators { get; } = new Dictionary<string, string>
    {
        ["And"] = "И", ["Or"] = "ИЛИ", ["Not"] = "НЕ",
    };
    public ObservableCollection<CoordinationParameterOption> ParameterOptions { get; } = new ObservableCollection<CoordinationParameterOption>();
    public Dictionary<string, string> ObjectCategories { get; } = new Dictionary<string, string>
    {
        ["Walls|Стены"] = "Стены", ["Floors|Перекрытия"] = "Перекрытия", ["Ceilings|Потолки"] = "Потолки",
        ["Roofs|Крыши"] = "Крыши", ["Doors|Двери"] = "Двери", ["Windows|Окна"] = "Окна",
        ["Curtain Panels|Панели витража"] = "Панели витража", ["Stairs|Лестницы"] = "Лестницы",
        ["Structural Columns|Несущие колонны"] = "Несущие колонны",
        ["Structural Framing|Каркас несущий"] = "Несущий каркас",
        ["Structural Foundations|Фундаменты несущих конструкций"] = "Фундаменты",
        ["Structural Rebar|Арматура несущих конструкций"] = "Арматура",
        ["Pipes|Трубы"] = "Трубы", ["Pipe Fittings|Соединительные детали трубопроводов"] = "Фитинги труб",
        ["Pipe Accessories|Арматура трубопроводов"] = "Арматура трубопроводов",
        ["Pipe Insulation|Изоляция труб"] = "Изоляция труб", ["Ducts|Воздуховоды"] = "Воздуховоды",
        ["Flex Ducts|Гибкие воздуховоды"] = "Гибкие воздуховоды",
        ["Duct Fittings|Соединительные детали воздуховодов"] = "Фитинги воздуховодов",
        ["Duct Insulation|Изоляция воздуховодов"] = "Изоляция воздуховодов",
        ["Air Terminals|Воздухораспределители"] = "Воздухораспределители",
        ["Mechanical Equipment|Оборудование"] = "Оборудование",
        ["Plumbing Fixtures|Сантехнические приборы"] = "Сантехнические приборы",
        ["Cable Trays|Кабельные лотки"] = "Кабельные лотки", ["Conduits|Короба"] = "Электротрубы",
        ["Electrical Equipment|Электрооборудование"] = "Электрооборудование",
        ["Generic Models|Обобщенные модели|Обобщённые модели"] = "Обобщённые модели",
        ["Rooms|Помещения"] = "Помещения", ["Spaces|Пространства"] = "Пространства",
        ["Grids|Оси"] = "Оси", ["Levels|Уровни"] = "Уровни",
    };
    private static readonly string[] CommonProperties =
    {
        "LcRevitPropertyElementCategory", "LcRevitPropertyElementId", "LcRevitPropertyElementFamily",
        "LcRevitPropertyElementType", "Level", "Reference Level", "System Name", "System Type",
        "Diameter", "Outer Diameter", "Width", "Height", "Phase Created",
    };
    public Dictionary<string, string> Sides { get; } = new Dictionary<string, string>
    {
        [""] = "Без ограничения", ["A"] = "Сторона A", ["B"] = "Сторона B", ["Both"] = "Обе стороны",
    };
    public Dictionary<ExclusionOperator, string> Operators { get; } = new Dictionary<ExclusionOperator, string>
    {
        [ExclusionOperator.Equal] = "Равно", [ExclusionOperator.NotEqual] = "Не равно",
        [ExclusionOperator.GreaterThan] = "Больше", [ExclusionOperator.GreaterThanOrEqual] = "Больше или равно",
        [ExclusionOperator.LessThan] = "Меньше", [ExclusionOperator.LessThanOrEqual] = "Меньше или равно",
        [ExclusionOperator.Between] = "В диапазоне", [ExclusionOperator.Contains] = "Содержит",
        [ExclusionOperator.StartsWith] = "Начинается с", [ExclusionOperator.IsEmpty] = "Пустое значение",
        [ExclusionOperator.IsMissing] = "Нет свойства", [ExclusionOperator.InList] = "Есть в списке",
        [ExclusionOperator.IsPresent] = "Есть свойство",
    };
    public Dictionary<LengthUnit, string> Units { get; } = new Dictionary<LengthUnit, string>
    {
        [LengthUnit.Millimeters] = "мм", [LengthUnit.Meters] = "м",
    };
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    public ExclusionRuleVm SelectedRule
    {
        get => _selectedRule;
        set
        {
            if (!SetProperty(ref _selectedRule, value)) return;
            RefreshConditionRows(value?.Root);
        }
    }
    public ExclusionNodeVm SelectedNode { get => _selectedNode; set => SetProperty(ref _selectedNode, value); }

    private void RefreshConditionRows(ExclusionNodeVm selection)
    {
        ConditionRows.Clear();
        void Append(ExclusionNodeVm node, int depth)
        {
            node.Depth = depth;
            ConditionRows.Add(node);
            foreach (var child in node.Children) Append(child, depth + 1);
        }
        if (SelectedRule != null) Append(SelectedRule.Root, 0);
        SelectedNode = selection;
    }

    public int ImportSearchSets(string path)
    {
        try
        {
            var warnings = new List<string>();
            var imported = NavisworksSearchSetReader.Read(path, warnings);
            ExclusionRuleVm first = null;
            var count = 0;
            foreach (var rule in imported)
            {
                if (Rules.Any(existing => !string.IsNullOrWhiteSpace(rule.SourceSetId)
                    ? string.Equals(existing.Model.SourceSetId, rule.SourceSetId, StringComparison.OrdinalIgnoreCase)
                    : existing.Model.TemplateFolder == rule.TemplateFolder && existing.Name == rule.Name)) continue;
                var wrapper = new ExclusionRuleVm(rule, _task);
                Rules.Add(wrapper);
                first ??= wrapper;
                count++;
            }
            if (first != null) SelectedRule = first;
            RefreshPropertySuggestions();
            Status = $"Добавлено выключенных наборов: {count}. Уже в списке: {imported.Count - count}." +
                (warnings.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, warnings));
            return count;
        }
        catch (Exception ex)
        {
            Status = "Не удалось загрузить XML. " + ex.Message;
            return 0;
        }
    }

    public RelayCommand AddRuleCommand { get; }
    public RelayCommand DeleteRuleCommand { get; }
    public RelayCommand AddConditionCommand { get; }
    public RelayCommand AddGroupCommand { get; }
    public RelayCommand AddNotCommand { get; }
    public RelayCommand DeleteNodeCommand { get; }
    public RelayCommand AddPresetCommand { get; }
    public RelayCommand AddEnabledPresetCommand { get; }
    public RelayCommand PreviewCommand { get; }

    public CoordinationExclusionsViewModel(CoordinationTask task)
    {
        _task = task;
        foreach (var rule in task.ExclusionRules ?? new List<ExclusionRule>()) Rules.Add(new ExclusionRuleVm(rule, task));
        SelectedRule = Rules.FirstOrDefault();
        AddRuleCommand = new RelayCommand(_ => AddRule());
        DeleteRuleCommand = new RelayCommand(_ => DeleteRule(), _ => SelectedRule != null);
        AddConditionCommand = new RelayCommand(_ => AddNode("condition"), _ => SelectedRule != null);
        AddGroupCommand = new RelayCommand(_ => AddNode("group"), _ => SelectedRule != null);
        AddNotCommand = new RelayCommand(_ => AddNode("not"), _ => SelectedRule != null);
        DeleteNodeCommand = new RelayCommand(_ => DeleteNode(), _ => SelectedNode != null && SelectedNode != SelectedRule?.Root);
        AddPresetCommand = new RelayCommand(parameter => AddPreset(parameter as ExclusionPresetVm, false));
        AddEnabledPresetCommand = new RelayCommand(parameter => AddPreset(parameter as ExclusionPresetVm, true));
        PreviewCommand = new RelayCommand(_ => Preview());
        BuildPresets();
        RefreshPropertySuggestions();
        SetSharedParameters(task.SharedParameters);
    }

    public void SetSharedParameters(IEnumerable<SharedParameterDefinition> definitions)
    {
        ParameterOptions.Clear();
        foreach (var option in CoordinationParameterOption.Create(definitions)) ParameterOptions.Add(option);
    }

    public void SetAnalyses(IEnumerable<NwcModelAnalysis> analyses, IEnumerable<NwcPropertyValue> propertySuggestions = null)
    {
        _analyses = (analyses ?? Enumerable.Empty<NwcModelAnalysis>()).ToList();
        RefreshPropertySuggestions(propertySuggestions);
        Status = $"Состав для предпросмотра: {_analyses.Count} моделей; категорий свойств: {PropertyCategories.Count}.";
    }

    private void RefreshPropertySuggestions(IEnumerable<NwcPropertyValue> propertySuggestions = null)
    {
        var properties = propertySuggestions ?? _analyses.SelectMany(analysis => analysis.Elements ?? new List<NwcElementRecord>())
            .SelectMany(element => element.Properties ?? new List<NwcPropertyValue>()).ToList();
        var conditions = Rules.SelectMany(rule => Conditions(rule.Model.Root)).ToList();
        ReplaceValues(PropertyCategories, properties.Select(property => property.CategoryStableId)
            .Concat(properties.Select(property => property.CategoryDisplayName))
            .Concat(conditions.SelectMany(condition => new[] { condition.CategoryStableId, condition.CategoryDisplayName })).Append("LcRevitData"));
        ReplaceValues(PropertyStableIds, properties.Select(property => property.PropertyStableId)
            .Concat(properties.Select(property => property.PropertyDisplayName))
            .Concat(conditions.SelectMany(condition => new[] { condition.PropertyStableId, condition.PropertyDisplayName })).Concat(CommonProperties));
    }

    private static IEnumerable<ExclusionCondition> Conditions(ExclusionNode node)
    {
        if (node == null) yield break;
        if (node.Condition != null) yield return node.Condition;
        foreach (var condition in (node.Children ?? new List<ExclusionNode>()).SelectMany(Conditions)) yield return condition;
    }

    private static void ReplaceValues(ObservableCollection<string> target, IEnumerable<string> values)
    {
        var ordered = values.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal).ToList();
        target.Clear();
        foreach (var value in ordered) target.Add(value);
    }

    public void Save()
    {
        _task.ExclusionRules = Rules.Select(rule => rule.Model).ToList();
    }

    private void AddRule()
    {
        var rule = new ExclusionRule
        {
            Name = "Новое исключение",
            IsEnabled = true,
            Root = new ExclusionNode { LogicalOperator = "And", Children = new List<ExclusionNode> { ConditionNode() } },
        };
        var wrapper = new ExclusionRuleVm(rule, _task);
        Rules.Add(wrapper);
        SelectedRule = wrapper;
    }

    private void DeleteRule()
    {
        if (SelectedRule == null) return;
        Rules.Remove(SelectedRule);
        SelectedRule = Rules.FirstOrDefault();
    }

    private void AddNode(string kind)
    {
        var parent = SelectedNode ?? SelectedRule?.Root;
        if (parent == null) return;
        if (parent.IsCondition)
            parent = ConditionRows.FirstOrDefault(node => node.Children.Contains(parent)) ?? SelectedRule.Root;
        var model = kind == "condition" ? ConditionNode()
            : new ExclusionNode { LogicalOperator = kind == "not" ? "Not" : "And", Children = new List<ExclusionNode> { ConditionNode() } };
        parent.Model.Children.Add(model);
        var added = new ExclusionNodeVm(model);
        parent.Children.Add(added);
        RefreshConditionRows(added);
    }

    private void DeleteNode()
    {
        if (SelectedRule == null || SelectedNode == null || SelectedNode == SelectedRule.Root) return;
        RemoveNode(SelectedRule.Root, SelectedNode);
        RefreshConditionRows(SelectedRule.Root);
    }

    private static bool RemoveNode(ExclusionNodeVm parent, ExclusionNodeVm target)
    {
        var index = parent.Children.IndexOf(target);
        if (index >= 0)
        {
            parent.Children.RemoveAt(index);
            parent.Model.Children.RemoveAt(index);
            return true;
        }
        return parent.Children.Any(child => RemoveNode(child, target));
    }

    private void AddPreset(ExclusionPresetVm preset, bool enable)
    {
        if (preset?.Create == null) return;
        var rule = preset.Create();
        rule.IsEnabled = enable;
        var wrapper = new ExclusionRuleVm(rule, _task);
        Rules.Add(wrapper);
        SelectedRule = wrapper;
        Status = enable
            ? $"Пресет «{preset.Name}» добавлен и включён. Проверьте свойства и область."
            : $"Пресет «{preset.Name}» добавлен выключенным. После настройки включите его отдельно.";
    }

    private void Preview()
    {
        var active = Rules.Where(rule => rule.IsEnabled).Select(rule => rule.Model).ToList();
        if (active.Count == 0)
        {
            Status = "Нет включённых исключений.";
            return;
        }
        if (_analyses.Count == 0)
        {
            var lines = new List<string> { "Предпросмотр областей без анализа NWC:" };
            lines.AddRange(active.Select(rule =>
            {
                var tests = ApplicableTests(rule).ToList();
                var missing = rule.Scope == "Section" && string.IsNullOrWhiteSpace(rule.SectionCode) ||
                              rule.Scope == "Model" && string.IsNullOrWhiteSpace(rule.ModelId) ||
                              rule.Scope == "Test" && string.IsNullOrWhiteSpace(rule.TestId);
                return (string.IsNullOrWhiteSpace(rule.Name) ? rule.RuleId : rule.Name) + ": " + DescribeScope(rule) +
                       (missing ? "; укажите идентификатор области." : $"; применимо к проверкам: {tests.Count}.");
            }));
            lines.Add("Количество исключаемых элементов будет рассчитано в Manage по свойствам NWC.");
            Status = string.Join(Environment.NewLine, lines);
            return;
        }
        var names = _task.SharedParameters.GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.First())
            .ToDictionary(item => item.Guid.ToString("D"), item => item.Name, StringComparer.OrdinalIgnoreCase);
        List<NwcPropertyValue> ResolveParameter(NwcElementRecord element, string guid)
        {
            _task.ParameterPropertyMap.TryGetValue(guid, out var path);
            names.TryGetValue(guid, out var name);
            return NwcSharedParameterResolver.Resolve(element.Properties, guid, path, name);
        }

        var resultLines = new List<string>();
        foreach (var test in _task.Tests.Where(test => test.State != ClashPlanState.Excluded))
        {
            foreach (var sideName in new[] { "A", "B" })
            {
                var side = sideName == "A" ? test.SideA : test.SideB;
                var rules = active.Where(rule => RuleAppliesToTestSide(rule, test, side, sideName)).ToList();
                if (rules.Count == 0) continue;
                var expectedIds = ExpectedSideModelIds(side);
                var analyses = AnalysesForSide(side, expectedIds).ToList();
                if (analyses.Count == 0)
                {
                    resultLines.Add($"{test.DisplayName} · сторона {sideName}: нет однозначного анализа NWC для этой стороны. Повторите анализ.");
                    continue;
                }
                if (!TryGetSideProperty(side, out var propertyCategory, out var propertyName, out var propertyValue))
                {
                    resultLines.Add($"{test.DisplayName} · сторона {sideName}: точный подсчёт недоступен. Проверьте сопоставление свойства NWC.");
                    continue;
                }
                bool HasSideProperty(NwcElementRecord element) => element.Properties.Any(property =>
                    property.CategoryStableId == propertyCategory && property.PropertyStableId == propertyName);
                if (propertyName != null && !analyses.SelectMany(analysis => analysis.Elements).Any(HasSideProperty))
                {
                    resultLines.Add($"{test.DisplayName} · сторона {sideName}: точный подсчёт недоступен. Свойство выборки отсутствует в анализе NWC.");
                    continue;
                }
                var missing = MissingSideAnalyses(expectedIds, analyses);
                var total = 0;
                var excluded = 0;
                foreach (var analysis in analyses)
                {
                    var model = ResolveAnalyzedModel(analysis);
                    var applicable = rules.Where(rule =>
                        (rule.Scope != "Model" || rule.ModelId == analysis.ModelId ||
                            !string.IsNullOrWhiteSpace(analysis.RepresentationId) && rule.ModelId == analysis.RepresentationId) &&
                        (rule.Scope != "Section" || string.Equals(rule.SectionCode, model?.SectionCode, StringComparison.OrdinalIgnoreCase))).ToList();
                    var elements = propertyName == null ? analysis.Elements : analysis.Elements.Where(element =>
                        element.Properties.Any(property => property.CategoryStableId == propertyCategory &&
                            property.PropertyStableId == propertyName && property.Value == propertyValue &&
                            (property.ValueKind == "DisplayString" || property.ValueKind == "String")));
                    var preview = ExclusionEvaluator.Preview(elements, applicable, ResolveParameter);
                    total += preview.Total;
                    excluded += preview.Excluded;
                }
                var qualification = missing.Count > 0 ? "ЧАСТИЧНЫЙ ИТОГ; " : "";
                var missingText = missing.Count > 0 ? "; нет однозначного анализа: " + string.Join(", ", missing) : "";
                resultLines.Add($"{test.DisplayName} · сторона {sideName}: {qualification}исключено {excluded} из {total}, осталось {total - excluded}; моделей с анализом: {analyses.Count}{missingText}.");
            }
        }
        if (resultLines.Count == 0) resultLines.Add("Включённые правила не применяются ни к одной проверке или стороне.");
        Status = string.Join(Environment.NewLine, resultLines);
    }

    private bool RuleAppliesToTestSide(ExclusionRule rule, PlannedClashTest test, ClashSide side, string sideName)
    {
        var sideMatches = string.IsNullOrWhiteSpace(rule.Side) || rule.Side == "Both" ||
                          string.Equals(rule.Side, sideName, StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(rule.Side, "Selection" + sideName, StringComparison.OrdinalIgnoreCase);
        return sideMatches && (rule.AppliesToKinds?.Contains(test.Kind) ?? false) &&
               (string.IsNullOrWhiteSpace(rule.TestId) || rule.TestId == test.TestId) &&
               (rule.Scope != "Model" || SideMatches(side, rule.ModelId, false)) &&
               (rule.Scope != "Section" || SideMatches(side, rule.SectionCode, true));
    }

    private List<string> ExpectedSideModelIds(ClashSide side)
    {
        if (side == null) return new List<string>();
        var ids = (side.MergedModelIds ?? new List<string>()).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count > 0) return ids;
        if (side.IsSectionMerge || (side.RowId ?? "").StartsWith("section:", StringComparison.OrdinalIgnoreCase))
            return _task.Models.Where(model => model.Selected && string.Equals(model.SectionCode, side.SectionCode, StringComparison.OrdinalIgnoreCase))
                .Select(model => string.IsNullOrWhiteSpace(model.RepresentationId) ? model.ModelId : model.RepresentationId)
                .Distinct(StringComparer.Ordinal).ToList();
        var id = string.IsNullOrWhiteSpace(side.RepresentationId) ? side.ModelId : side.RepresentationId;
        if (!string.IsNullOrWhiteSpace(id)) ids.Add(id);
        else if (!string.IsNullOrWhiteSpace(side.ModelId)) ids.Add(side.ModelId);
        return ids;
    }

    private bool TryGetSideProperty(ClashSide side, out string category, out string name, out string value)
    {
        category = name = value = null;
        var hasParameter = !string.IsNullOrWhiteSpace(side.ParameterGuid);
        var propertyId = side.StableCategoryId;
        if (hasParameter && (_task.ParameterPropertyMap == null || !_task.ParameterPropertyMap.TryGetValue(side.ParameterGuid, out propertyId) ||
                             string.IsNullOrWhiteSpace(propertyId)))
            return false;
        if (string.IsNullOrWhiteSpace(propertyId)) return true;

        var parts = propertyId.Split('|');
        if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
            return false;
        category = parts[0];
        name = parts[1];
        value = hasParameter ? side.ParameterValue ?? "" : parts.Length > 2 ? parts[2] : "";
        return true;
    }

    private CoordinationModel ResolveAnalyzedModel(NwcModelAnalysis analysis)
    {
        if (!string.IsNullOrWhiteSpace(analysis.RepresentationId))
        {
            var exact = _task.Models.FirstOrDefault(model => model.RepresentationId == analysis.RepresentationId);
            if (exact != null) return exact;
        }
        var candidates = _task.Models.Where(model => model.Selected && model.ModelId == analysis.ModelId).Take(2).ToList();
        return candidates.Count == 1 ? candidates[0] : null;
    }

    private bool AnalysisMatchesExpected(string expected, NwcModelAnalysis analysis)
    {
        if (analysis == null || string.IsNullOrWhiteSpace(expected)) return false;
        if (!string.IsNullOrWhiteSpace(analysis.RepresentationId))
            return analysis.RepresentationId == expected;

        var model = ResolveAnalyzedModel(analysis);
        return model != null && (model.RepresentationId == expected || model.ModelId == expected) &&
            _analyses.Count(item => item.ModelId == analysis.ModelId) == 1;
    }

    private IEnumerable<NwcModelAnalysis> AnalysesForSide(ClashSide side, IList<string> expectedIds)
    {
        if (side == null) return Enumerable.Empty<NwcModelAnalysis>();
        return _analyses.Where(analysis => expectedIds.Any(expected => AnalysisMatchesExpected(expected, analysis)));
    }

    private List<string> MissingSideAnalyses(IList<string> expectedIds, IList<NwcModelAnalysis> analyses)
    {
        var result = new List<string>();
        foreach (var expected in expectedIds)
        {
            var model = _task.Models.FirstOrDefault(item => item.ModelId == expected || item.RepresentationId == expected);
            var covered = analyses.Any(analysis => AnalysisMatchesExpected(expected, analysis));
            if (!covered) result.Add(model != null && !string.IsNullOrWhiteSpace(model.DisplayName) ? model.DisplayName : expected);
        }
        return result;
    }

    private IEnumerable<PlannedClashTest> ApplicableTests(ExclusionRule rule)
    {
        return _task.Tests.Where(test => test.State != ClashPlanState.Excluded &&
            (rule.AppliesToKinds?.Contains(test.Kind) ?? false) &&
            (string.IsNullOrWhiteSpace(rule.TestId) || rule.TestId == test.TestId) &&
            (rule.Scope != "Model" || SideMatches(test.SideA, rule.ModelId, false) || SideMatches(test.SideB, rule.ModelId, false)) &&
            (rule.Scope != "Section" || SideMatches(test.SideA, rule.SectionCode, true) || SideMatches(test.SideB, rule.SectionCode, true)));
    }

    private bool SideMatches(ClashSide side, string value, bool section)
    {
        if (side == null) return false;
        if (section) return string.Equals(side.SectionCode, value, StringComparison.OrdinalIgnoreCase);
        if (string.Equals(side.ModelId, value, StringComparison.Ordinal) || string.Equals(side.RepresentationId, value, StringComparison.Ordinal))
            return true;
        var merged = side.MergedModelIds ?? new List<string>();
        if (merged.Contains(value, StringComparer.Ordinal)) return true;
        return merged.Any(id =>
        {
            var model = _task.Models.FirstOrDefault(item => item.ModelId == id || item.RepresentationId == id);
            return model != null && (model.ModelId == value || model.RepresentationId == value);
        });
    }

    private static string DescribeScope(ExclusionRule rule)
    {
        switch (rule.Scope)
        {
            case "Section": return "раздел " + rule.SectionCode;
            case "Model": return "модель " + rule.ModelId;
            case "Test": return "проверка " + rule.TestId;
            case "Side": return "сторона " + rule.Side;
            default: return "весь проект";
        }
    }

    private void BuildPresets()
    {
        AddPreset("Мелкие трубопроводы", "DN / Ду < 25 мм", "Используется номинальный диаметр. Наружный диаметр и изоляция требуют отдельных условий.", Numeric("DN", ExclusionOperator.LessThan, "25"));
        AddPreset("Малые трассы", "Ширина < 100 И высота < 50 мм", "Отдельно настроить электротрубы < 20 мм.", Group("And", Numeric("Width", ExclusionOperator.LessThan, "100"), Numeric("Height", ExclusionOperator.LessThan, "50")));
        AddPreset("Изоляция", "Трубная и воздуховодная раздельно", "Сохранить отдельную проверку габарита с изоляцией.", TextCondition("Category", ExclusionOperator.InList, "Pipe Insulation,Duct Insulation"));
        AddPreset("Вспомогательные объекты", "Помещения, пространства, оси, уровни", "Применять только при наличии геометрии.", TextCondition("Category", ExclusionOperator.InList, "Rooms,Spaces,Grids,Levels"));
        AddPreset("Резервы", "Зоны обслуживания и доступа", "Направлять в специальные Clearance-проверки.", TextCondition("Classifier", ExclusionOperator.InList, "Maintenance,Access,DoorSwing"));
        AddPreset("Отверстия и гильзы", "Согласованные проёмы", "Отдельно проверять наличие, положение и размер.", TextCondition("Category", ExclusionOperator.InList, "Opening,Sleeve"));
        AddPreset("Деталировка", "Крепёж, хомуты, подвесы, анкеры", "Сохранить проверки критичных опор.", TextCondition("Category", ExclusionOperator.InList, "Fastener,Clamp,Hanger,Anchor,Rebar"));
        AddPreset("Стадии", "Демонтируемые и временные объекты", "Проверять свойства стадии проекта.", TextCondition("Phase", ExclusionOperator.InList, "Demolished,Temporary,Unapproved"));
        AddPreset("Сопряжения", "Соединённые детали одной сборки", "Только при подтверждённой связи.", TextCondition("Connection", ExclusionOperator.Equal, "Confirmed"));
        AddPreset("Повторы", "Повторные вхождения связей", "Исправлять сборку, не скрывать дисциплину по имени.", TextCondition("LinkRole", ExclusionOperator.Equal, "Duplicate"));
    }

    private void AddPreset(string name, string description, string risk, ExclusionNode root)
    {
        Presets.Add(new ExclusionPresetVm
        {
            Name = name,
            Description = description,
            Risk = risk,
            Create = () => new ExclusionRule { Name = name, Scope = "Project", IsEnabled = true, Root = CloneNode(root) },
        });
    }

    private static ExclusionNode ConditionNode() => new ExclusionNode
    {
        Condition = new ExclusionCondition { CategoryStableId = "LcRevitData", Operator = ExclusionOperator.Equal, Unit = LengthUnit.Millimeters },
    };

    private static ExclusionNode Numeric(string property, ExclusionOperator op, string value) => new ExclusionNode
    {
        Condition = new ExclusionCondition { CategoryStableId = "LcRevitData", PropertyStableId = property, Operator = op, Value = value, Unit = LengthUnit.Millimeters },
    };

    private static ExclusionNode TextCondition(string property, ExclusionOperator op, string value) => new ExclusionNode
    {
        Condition = new ExclusionCondition
        {
            PropertyStableId = property,
            Operator = op,
            Value = op == ExclusionOperator.InList ? "" : value,
            Values = op == ExclusionOperator.InList ? value.Split(',').ToList() : new List<string>(),
        },
    };

    private static ExclusionNode Group(string op, params ExclusionNode[] children) => new ExclusionNode { LogicalOperator = op, Children = children.ToList() };

    private static ExclusionNode CloneNode(ExclusionNode node)
    {
        return new ExclusionNode
        {
            LogicalOperator = node.LogicalOperator,
            Condition = node.Condition == null ? null : new ExclusionCondition
            {
                CategoryStableId = node.Condition.CategoryStableId,
                PropertyStableId = node.Condition.PropertyStableId,
                ParameterGuid = node.Condition.ParameterGuid,
                CategoryDisplayName = node.Condition.CategoryDisplayName,
                PropertyDisplayName = node.Condition.PropertyDisplayName,
                NavisworksMatchFlags = node.Condition.NavisworksMatchFlags,
                IgnoreCase = node.Condition.IgnoreCase,
                Negate = node.Condition.Negate,
                CompareNumeric = node.Condition.CompareNumeric,
                Operator = node.Condition.Operator,
                Value = node.Condition.Value,
                SecondValue = node.Condition.SecondValue,
                Unit = node.Condition.Unit,
                Values = node.Condition.Values.ToList(),
            },
            Children = node.Children.Select(CloneNode).ToList(),
        };
    }
}
