using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using Microsoft.Win32;
using NPlugin.Core;
using NPlugin.Core.Parametrization;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.ViewModels;

public sealed class StrategyKindItem
{
    public ParametrizationStrategyKind Value { get; set; }
    public string Name { get; set; }
    public override string ToString() => Name;
}

public sealed class ParametrizationScopeItem
{
    public ParametrizationScope Value { get; set; }
    public string Name { get; set; }
    public override string ToString() => Name;
}

public sealed class ParametrizationResultRow
{
    public string Strategy { get; set; }
    public string Rule { get; set; }
    public string ElementId { get; set; }
    public string Result { get; set; }
}

public class ParametrizationViewModel : ViewModelBase
{
    private readonly ParametrizationConfigStore _store = new ParametrizationConfigStore();
    private ParametrizationConfig _selectedConfiguration;
    private ParametrizationStrategy _selectedStrategy;
    private ParametrizationRule _selectedRule;
    private ParametrizationScopeItem _selectedScope;
    private string _status = "";
    private bool _busy;

    public ObservableCollection<ParametrizationConfig> Configurations { get; } = new ObservableCollection<ParametrizationConfig>();
    public ObservableCollection<ParametrizationStrategy> Strategies { get; } = new ObservableCollection<ParametrizationStrategy>();
    public ObservableCollection<ParametrizationResultRow> Results { get; } = new ObservableCollection<ParametrizationResultRow>();
    public List<StrategyKindItem> Kinds { get; } = new List<StrategyKindItem>
    {
        new StrategyKindItem { Value = ParametrizationStrategyKind.Elements, Name = "Элементы" },
        new StrategyKindItem { Value = ParametrizationStrategyKind.Types, Name = "Типы элементов" },
        new StrategyKindItem { Value = ParametrizationStrategyKind.InHost, Name = "Элементы в основе" },
        new StrategyKindItem { Value = ParametrizationStrategyKind.InRoom, Name = "Элементы в помещении" },
        new StrategyKindItem { Value = ParametrizationStrategyKind.InMepSystem, Name = "Элементы в MEP-системе" },
        new StrategyKindItem { Value = ParametrizationStrategyKind.InGroup, Name = "Элементы в группе" },
        new StrategyKindItem { Value = ParametrizationStrategyKind.InSpace, Name = "Элементы в пространстве" },
        new StrategyKindItem { Value = ParametrizationStrategyKind.NestedFamilies, Name = "Вложенные семейства" },
        new StrategyKindItem { Value = ParametrizationStrategyKind.InAssembly, Name = "Элементы в сборке" },
        new StrategyKindItem { Value = ParametrizationStrategyKind.OnLevel, Name = "Элементы на уровне" }
    };
    public List<ParametrizationScopeItem> Scopes { get; } = new List<ParametrizationScopeItem>
    {
        new ParametrizationScopeItem { Value = ParametrizationScope.ActiveView, Name = "На текущем виде" },
        new ParametrizationScopeItem { Value = ParametrizationScope.SelectedElements, Name = "Выбранные элементы" },
        new ParametrizationScopeItem { Value = ParametrizationScope.Document, Name = "Во всём документе" }
    };

    public ParametrizationConfig SelectedConfiguration
    {
        get => _selectedConfiguration;
        set
        {
            if (!SetProperty(ref _selectedConfiguration, value)) return;
            Strategies.Clear();
            if (value != null)
            {
                foreach (var strategy in value.Strategies) Strategies.Add(strategy);
                SelectedScope = Scopes.First(s => s.Value == value.Scope);
            }
            SelectedStrategy = Strategies.FirstOrDefault();
        }
    }

    public ParametrizationStrategy SelectedStrategy
    {
        get => _selectedStrategy;
        set
        {
            if (SetProperty(ref _selectedStrategy, value))
            {
                SelectedRule = value?.Rules.FirstOrDefault();
                OnPropertyChanged(nameof(HasStrategy));
            }
        }
    }

    public bool HasStrategy => SelectedStrategy != null;

    public ParametrizationRule SelectedRule
    {
        get => _selectedRule;
        set => SetProperty(ref _selectedRule, value);
    }

    public ParametrizationScopeItem SelectedScope
    {
        get => _selectedScope;
        set
        {
            if (!SetProperty(ref _selectedScope, value) || value == null) return;
            if (SelectedConfiguration != null) SelectedConfiguration.Scope = value.Value;
        }
    }

    public string Status
    {
        get => _status;
        set => SetProperty(ref _status, value);
    }

    public bool Busy
    {
        get => _busy;
        set => SetProperty(ref _busy, value);
    }

    public RelayCommand NewConfigurationCommand { get; }
    public RelayCommand CloneConfigurationCommand { get; }
    public RelayCommand DeleteConfigurationCommand { get; }
    public RelayCommand ImportConfigurationCommand { get; }
    public RelayCommand ExportConfigurationCommand { get; }
    public RelayCommand AddStrategyCommand { get; }
    public RelayCommand CloneStrategyCommand { get; }
    public RelayCommand DeleteStrategyCommand { get; }
    public RelayCommand AddRuleCommand { get; }
    public RelayCommand CloneRuleCommand { get; }
    public RelayCommand DeleteRuleCommand { get; }
    public RelayCommand SelectSourceCommand { get; }
    public RelayCommand RunCommand { get; }
    public RelayCommand CheckCommand { get; }

    public event Action<ParametrizationConfig, bool> RunRequested;

    public ParametrizationViewModel()
    {
        foreach (var config in _store.Load().OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
            Configurations.Add(config);
        if (Configurations.Count == 0)
            Configurations.Add(new ParametrizationConfig());
        SelectedConfiguration = Configurations[0];
        SelectedScope = Scopes.First(s => s.Value == SelectedConfiguration.Scope);

        NewConfigurationCommand = new RelayCommand(_ => NewConfiguration());
        CloneConfigurationCommand = new RelayCommand(_ => CloneConfiguration(), _ => SelectedConfiguration != null);
        DeleteConfigurationCommand = new RelayCommand(_ => DeleteConfiguration(), _ => SelectedConfiguration != null);
        ImportConfigurationCommand = new RelayCommand(_ => ImportConfiguration());
        ExportConfigurationCommand = new RelayCommand(_ => ExportConfiguration(), _ => SelectedConfiguration != null);
        AddStrategyCommand = new RelayCommand(_ => AddStrategy(), _ => SelectedConfiguration != null);
        CloneStrategyCommand = new RelayCommand(_ => CloneStrategy(), _ => SelectedStrategy != null);
        DeleteStrategyCommand = new RelayCommand(_ => DeleteStrategy(), _ => SelectedStrategy != null);
        AddRuleCommand = new RelayCommand(_ => AddRule(), _ => SelectedStrategy != null);
        CloneRuleCommand = new RelayCommand(_ => CloneRule(), _ => SelectedRule != null);
        DeleteRuleCommand = new RelayCommand(_ => DeleteRule(), _ => SelectedRule != null);
        SelectSourceCommand = new RelayCommand(_ => SelectSource(), _ => SelectedStrategy != null);
        RunCommand = new RelayCommand(_ => Run(false), _ => CanRun);
        CheckCommand = new RelayCommand(_ => Run(true), _ => CanRun);
    }

    public bool CanRun => !Busy && SelectedConfiguration != null && Strategies.Any(s => s.Enabled && s.Rules.Any(r => r.Enabled));

    public void Persist()
    {
        SelectedConfiguration?.Strategies.Clear();
        if (SelectedConfiguration != null)
            SelectedConfiguration.Strategies.AddRange(Strategies);
        _store.Save(Configurations);
    }

    public void SetResults(IEnumerable<ParametrizationResultRow> rows, string status)
    {
        Results.Clear();
        foreach (var row in rows.Take(5000)) Results.Add(row);
        Status = status;
    }

    private void NewConfiguration()
    {
        Persist();
        var config = new ParametrizationConfig { Name = "Новая конфигурация " + (Configurations.Count + 1) };
        Configurations.Add(config);
        SelectedConfiguration = config;
        Persist();
    }

    private void CloneConfiguration()
    {
        Persist();
        var clone = SelectedConfiguration.Clone();
        clone.Name += " — копия";
        Configurations.Add(clone);
        SelectedConfiguration = clone;
        Persist();
    }

    private void DeleteConfiguration()
    {
        var index = Configurations.IndexOf(SelectedConfiguration);
        Configurations.Remove(SelectedConfiguration);
        if (Configurations.Count == 0) Configurations.Add(new ParametrizationConfig());
        SelectedConfiguration = Configurations[Math.Min(Math.Max(index, 0), Configurations.Count - 1)];
        Persist();
    }

    private void AddStrategy()
    {
        var strategy = new ParametrizationStrategy { Name = "Стратегия " + (Strategies.Count + 1) };
        Strategies.Add(strategy);
        SelectedStrategy = strategy;
        Persist();
    }

    private void CloneStrategy()
    {
        var strategy = SelectedStrategy.Clone();
        strategy.Name += " — копия";
        Strategies.Add(strategy);
        SelectedStrategy = strategy;
        Persist();
    }

    private void DeleteStrategy()
    {
        var index = Strategies.IndexOf(SelectedStrategy);
        Strategies.Remove(SelectedStrategy);
        SelectedStrategy = Strategies.ElementAtOrDefault(Math.Min(Math.Max(index, 0), Strategies.Count - 1));
        Persist();
    }

    private void AddRule()
    {
        var rule = new ParametrizationRule
        {
            Name = "Правило " + (SelectedStrategy.Rules.Count + 1),
            Formula = "$[Комментарии]=$[Имя]"
        };
        SelectedStrategy.Rules.Add(rule);
        SelectedRule = rule;
        Persist();
    }

    private void CloneRule()
    {
        var json = Json.Serialize(SelectedRule);
        var rule = Json.Deserialize<ParametrizationRule>(json);
        rule.Name += " — копия";
        SelectedStrategy.Rules.Add(rule);
        SelectedRule = rule;
        Persist();
    }

    private void DeleteRule()
    {
        SelectedStrategy.Rules.Remove(SelectedRule);
        SelectedRule = null;
        Persist();
    }

    private void SelectSource()
    {
        var dialog = new OpenFileDialog { Filter = "Excel (*.xlsx)|*.xlsx", Multiselect = false };
        if (dialog.ShowDialog() == true)
        {
            SelectedStrategy.SourcePath = dialog.FileName;
            SelectedStrategy.SourceWorksheet = "";
            OnPropertyChanged(nameof(SelectedStrategy));
            Persist();
        }
    }

    private void Run(bool checkOnly)
    {
        Persist();
        RunRequested?.Invoke(SelectedConfiguration.Clone(), checkOnly);
    }

    private void ExportConfiguration()
    {
        Persist();
        var dialog = new SaveFileDialog
        {
            Filter = "Конфигурация N Plugin (*.xml)|*.xml|JSON (*.json)|*.json",
            FileName = SelectedConfiguration.Name + ".xml"
        };
        if (dialog.ShowDialog() != true) return;
        if (string.Equals(Path.GetExtension(dialog.FileName), ".json", StringComparison.OrdinalIgnoreCase))
            File.WriteAllText(dialog.FileName, Json.Serialize(SelectedConfiguration));
        else
        {
            var serializer = new XmlSerializer(typeof(ParametrizationConfig));
            using var stream = File.Create(dialog.FileName);
            serializer.Serialize(stream, SelectedConfiguration);
        }
        Status = "Конфигурация сохранена: " + dialog.FileName;
    }

    private void ImportConfiguration()
    {
        var dialog = new OpenFileDialog { Filter = "Конфигурации (*.xml;*.json)|*.xml;*.json" };
        if (dialog.ShowDialog() != true) return;
        ParametrizationConfig config;
        if (string.Equals(Path.GetExtension(dialog.FileName), ".json", StringComparison.OrdinalIgnoreCase))
            config = Json.Deserialize<ParametrizationConfig>(File.ReadAllText(dialog.FileName));
        else
        {
            var serializer = new XmlSerializer(typeof(ParametrizationConfig));
            using var stream = File.OpenRead(dialog.FileName);
            config = (ParametrizationConfig)serializer.Deserialize(stream);
        }
        if (config == null) throw new InvalidDataException("Файл конфигурации пуст.");
        Configurations.Add(config);
        SelectedConfiguration = config;
        Persist();
    }
}
