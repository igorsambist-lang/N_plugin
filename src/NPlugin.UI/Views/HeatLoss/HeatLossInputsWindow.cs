using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using NPlugin.Core.HeatLoss.Domain;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views.HeatLoss;

/// <summary>Редактирование черновиков непосредственно после разбора модели.</summary>
public sealed class HeatLossInputsWindow : NPluginWindow
{
    private readonly HeatLossIntegratedInput _input;
    private readonly List<DataGrid> _grids = new List<DataGrid>();
    private readonly Dictionary<string, string> _names;

    public HeatLossInputsWindow(HeatLossIntegratedInput input)
    {
        _input = input;
        _names = input.Transmission.Zones.ToDictionary(z => z.ZoneId, z => z.Number + " " + z.Name);
        Title = "Исходные данные расчёта теплопотерь";
        Width = 1100;
        Height = 690;
        MinWidth = 800;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var root = new DockPanel { Margin = new Thickness(12) };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(footer, Dock.Bottom);
        var accept = new Button { Content = "Сохранить исходные данные", Margin = new Thickness(4) };
        accept.Click += (_, _) =>
        {
            if (_grids.All(grid => grid.CommitEdit(DataGridEditingUnit.Cell, true) && grid.CommitEdit(DataGridEditingUnit.Row, true)) && !HasValidationError(root))
                DialogResult = true;
            else MessageBox.Show("Исправьте значения в выделенных полях.", Title);
        };
        var cancel = new Button { Content = "Отмена", Margin = new Thickness(4), IsCancel = true };
        footer.Children.Add(accept);
        footer.Children.Add(cancel);
        root.Children.Add(footer);
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Грунт (Г.7)", Content = GroundPanel() });
        tabs.Items.Add(new TabItem { Header = "Воздушный баланс", Content = AirPanel() });
        root.Children.Add(tabs);
        Content = root;
    }

    private string NameOf(string id) => id != null && _names.TryGetValue(id, out var name) ? name : id;

    private FrameworkElement GroundPanel()
    {
        var panel = new DockPanel();
        var hint = new TextBlock { Text = "Выберите ограждение. Проверьте площади зон, утепление и примыкания. Подтверждение требуется для расчёта.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(5) };
        DockPanel.SetDock(hint, Dock.Top);
        panel.Children.Add(hint);
        var select = new ComboBox { Margin = new Thickness(5), ItemsSource = _input.Ground.Select(g => new Choice<GroundConstructionInput>(NameOf(g.ZoneId) + " · " + (g.Kind == GroundConstructionKind.Floor ? "Пол" : "Стена") + " · " + g.BoundaryId, g)).ToList() };
        DockPanel.SetDock(select, Dock.Top);
        panel.Children.Add(select);
        var details = new StackPanel();
        select.SelectionChanged += (_, _) =>
        {
            _grids.RemoveAll(grid => grid.IsDescendantOf(details));
            details.Children.Clear();
            if (!(select.SelectedItem is Choice<GroundConstructionInput> choice)) return;
            var g = choice.Value;
            details.Children.Add(new TextBlock { Text = g.GeometrySource, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(5) });
            details.Children.Add(Fields(g, ("Теплопроводность грунта, Вт/(м·К)", "SoilConductivityWPerMK"), ("Источник грунта", "SoilSource"), ("Ревизия грунта", "SoilRevision"), ("Толщина утепления, м", "InsulationThicknessM"), ("Теплопроводность утепления", "InsulationConductivityWPerMK"), ("Источник утепления", "InsulationSource"), ("Ревизия утепления", "InsulationRevision"), ("Обоснование отсутствия примыканий", "JunctionNotApplicableReason")));
            details.Children.Add(Checks(g, ("Геометрия проверена", "IsGeometryConfirmed"), ("Конструкция проверена", "IsConstructionConfirmed"), ("Грунт подтверждён", "IsSoilConfirmed"), ("Утепление подтверждено", "IsInsulationConfirmed")));
            details.Children.Add(GridEditor("Зоны Г.7", g.Zones, () => new GroundZoneArea { Zone = 1 }, Column("Зона I–IV", "Zone"), Column("Площадь, м²", "AreaM2")));
            details.Children.Add(GridEditor("Примыкания", g.Junctions, () => new GroundLinearJunction { JunctionId = Guid.NewGuid().ToString(), Revision = _input.Transmission.GeometryRevision }, EnumColumn("Тип", nameof(GroundLinearJunction.Kind), new[] { GroundJunctionKind.GroundLevel, GroundJunctionKind.FloorWall }, new[] { "На уровне грунта", "Пол — стена" }), Column("Длина, м", "LengthM"), Column("Ψ, Вт/(м·К)", "PsiWPerMK"), Column("Источник", "Source"), Column("Ревизия", "Revision"), CheckColumn("Подтверждено", "IsConfirmed")));
        };
        panel.Children.Add(new ScrollViewer { Content = details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        select.SelectedIndex = 0;
        return panel;
    }

    private FrameworkElement AirPanel()
    {
        var panel = new DockPanel();
        var hint = new TextBlock { Text = "Расходы Space собраны автоматически. Проверьте долю наружного воздуха, источник и способ нагрева, затем подтвердите каждую строку. Возвратный воздух показан справочно.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(5) };
        DockPanel.SetDock(hint, Dock.Top);
        panel.Children.Add(hint);
        var select = new ComboBox { Margin = new Thickness(5), ItemsSource = (_input.Air?.Zones ?? new List<AirZoneInput>()).Select(z => new Choice<AirZoneInput>(NameOf(z.ZoneId), z)).ToList() };
        DockPanel.SetDock(select, Dock.Top);
        panel.Children.Add(select);
        var details = new StackPanel();
        select.SelectionChanged += (_, _) =>
        {
            _grids.RemoveAll(grid => grid.IsDescendantOf(details));
            details.Children.Clear();
            if (!(select.SelectedItem is Choice<AirZoneInput> choice)) return;
            var z = choice.Value;
            var m = z.ModelAirflow;
            if (m != null)
                details.Children.Add(new TextBlock { Text = $"Space, м³/ч: приток факт/проект {m.ActualSupplyM3PerHour}/{m.SpecifiedSupplyM3PerHour}; вытяжка {m.ActualExhaustM3PerHour}/{m.SpecifiedExhaustM3PerHour}; возврат {m.ActualReturnM3PerHour}/{m.SpecifiedReturnM3PerHour}; наружный требуемый {m.RequiredOutdoorM3PerHour}", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(5) });
            details.Children.Add(Checks(z, ("Вентиляция учитывается", "IsVentilationApplicable"), ("Инфильтрация учитывается", "IsInfiltrationApplicable")));
            details.Children.Add(Fields(z, ("Основание отсутствия вентиляции", "VentilationNotApplicableReason"), ("Основание отсутствия инфильтрации", "InfiltrationNotApplicableReason")));
            var balance = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5) };
            balance.Children.Add(new TextBlock { Text = "Учёт инфильтрации", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,8,0) });
            var mode = new ComboBox
            {
                Width = 245, DisplayMemberPath = "Label", SelectedValuePath = "Value",
                ItemsSource = new[] { new Choice<InfiltrationBalanceMode>("Не определён", InfiltrationBalanceMode.Unknown),
                    new Choice<InfiltrationBalanceMode>("Самостоятельный расход", InfiltrationBalanceMode.Independent),
                    new Choice<InfiltrationBalanceMode>("Компенсация вытяжки", InfiltrationBalanceMode.MakeUpAir) }
            };
            mode.SetBinding(ComboBox.SelectedValueProperty, BindingFor("InfiltrationBalanceMode", z));
            balance.Children.Add(mode);
            details.Children.Add(balance);
            details.Children.Add(GridEditor("Воздушные потоки", z.Flows, () => new AirFlowInput { FlowId = Guid.NewGuid().ToString(), Revision = _input.Transmission.GeometryRevision },
                EnumColumn("Поток", "Kind", Enum.GetValues(typeof(AirFlowKind)).Cast<AirFlowKind>().ToArray(), new[] { "Не определён", "Механический наружный приток", "Естественный приток", "Переток", "Рециркуляция", "Механическая вытяжка", "Естественная вытяжка" }),
                Column("Расход, м³/ч", "VolumeFlowM3PerHour"), EnumColumn("Нагрев", "HeatingMode", Enum.GetValues(typeof(AirHeatingMode)).Cast<AirHeatingMode>().ToArray(), new[] { "Не определён", "Не применяется", "Местное отопление", "Приточная установка" }), Column("t притока", "SupplyTemperatureC"), Column("Система", "SystemId"), Column("ID потока", "FlowId"), Column("Источник", "Source"), CheckColumn("Подтверждён", "IsConfirmed")));
            details.Children.Add(GridEditor("Пути инфильтрации", z.InfiltrationPaths, () => new InfiltrationPathInput { PathId = Guid.NewGuid().ToString(), Revision = _input.Transmission.GeometryRevision },
                Column("Площадь, м²", "AreaM2"), Column("Расход, м³/ч (ручной)", "ManualVolumeFlowM3PerHour"), Column("Воздухопроницаемость", "AirPermeabilityKgPerM2Hour"), Column("Высота здания, м", "BuildingHeightM"), Column("Высота проёма, м", "OpeningHeightM"), Column("Ветер, м/с", "WindSpeedMPerSecond"), Column("Наветренный коэф.", "WindwardCoefficient"), Column("Подветренный коэф.", "LeewardCoefficient"), Column("Коэф. давления", "WindPressureCoefficient"), Column("Коэф. встречного потока", "CounterflowHeatFactor"), Column("Связанный приток (ID)", "SharedSupplyFlowId"), Column("Источник", "Source"), CheckColumn("Подтверждён", "IsConfirmed")));
        };
        panel.Children.Add(new ScrollViewer { Content = details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        select.SelectedIndex = 0;
        return panel;
    }

    private static FrameworkElement Fields(object item, params (string Label, string Property)[] fields)
    {
        var panel = new WrapPanel();
        foreach (var field in fields)
        {
            var group = new StackPanel { Margin = new Thickness(5), Width = 240 };
            group.Children.Add(new TextBlock { Text = field.Label, TextWrapping = TextWrapping.Wrap });
            var text = new TextBox();
            text.SetBinding(TextBox.TextProperty, BindingFor(field.Property, item));
            group.Children.Add(text);
            panel.Children.Add(group);
        }
        return panel;
    }

    private static FrameworkElement Checks(object item, params (string Label, string Property)[] fields)
    {
        var panel = new WrapPanel();
        foreach (var field in fields)
        {
            var check = new CheckBox { Content = field.Label, Margin = new Thickness(5) };
            check.SetBinding(CheckBox.IsCheckedProperty, BindingFor(field.Property, item));
            panel.Children.Add(check);
        }
        return panel;
    }

    private FrameworkElement GridEditor<T>(string title, List<T> values, Func<T> create, params DataGridColumn[] columns)
    {
        var items = new ObservableCollection<T>(values);
        var grid = new DataGrid { ItemsSource = items, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, MinHeight = 100, MaxHeight = 220, Margin = new Thickness(5) };
        foreach (var column in columns) grid.Columns.Add(column);
        _grids.Add(grid);
        var panel = new StackPanel();
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal };
        toolbar.Children.Add(new TextBlock { Text = title, Margin = new Thickness(5), VerticalAlignment = VerticalAlignment.Center });
        var add = new Button { Content = "+", Margin = new Thickness(5), ToolTip = "Добавить строку" };
        add.Click += (_, _) => { var value = create(); values.Add(value); items.Add(value); };
        var remove = new Button { Content = "×", Margin = new Thickness(5), ToolTip = "Удалить выбранную строку" };
        remove.Click += (_, _) => { if (grid.SelectedItem is T value) { values.Remove(value); items.Remove(value); } };
        toolbar.Children.Add(add);
        toolbar.Children.Add(remove);
        panel.Children.Add(toolbar);
        panel.Children.Add(grid);
        return panel;
    }

    private static bool HasValidationError(DependencyObject element)
    {
        if (Validation.GetHasError(element)) return true;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (HasValidationError(VisualTreeHelper.GetChild(element, i))) return true;
        return false;
    }

    private static Binding BindingFor(string property, object item = null)
    {
        var binding = new Binding(property) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus, ValidatesOnExceptions = true };
        if (item != null) binding.Source = item;
        return binding;
    }
    private static DataGridColumn Column(string title, string property) => new DataGridTextColumn { Header = title, Binding = BindingFor(property) };
    private static DataGridColumn CheckColumn(string title, string property) => new DataGridCheckBoxColumn { Header = title, Binding = BindingFor(property) };
    private static DataGridColumn EnumColumn<T>(string title, string property, T[] values, string[] labels) =>
        new DataGridComboBoxColumn { Header = title, ItemsSource = values.Select((value, i) => new Choice<T>(labels[i], value)).ToList(), DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValueBinding = BindingFor(property) };
    private sealed class Choice<T>
    {
        public Choice(string label, T value) { Label = label; Value = value; }
        public string Label { get; }
        public T Value { get; }
        public override string ToString() => Label;
    }
}
