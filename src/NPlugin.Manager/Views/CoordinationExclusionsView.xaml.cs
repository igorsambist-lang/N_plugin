using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NPlugin.Manager.ViewModels;

namespace NPlugin.Manager.Views;

public partial class CoordinationExclusionsView : UserControl
{
    public CoordinationExclusionsView()
    {
        InitializeComponent();
    }

    private void ImportSearchSetsClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CoordinationExclusionsViewModel vm) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Поисковые наборы Navisworks (*.xml)|*.xml" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) vm.ImportSearchSets(dialog.FileName);
    }

    private void ConditionFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is DataGrid grid && e.NewFocus is FrameworkElement { DataContext: ExclusionNodeVm row } &&
            !ReferenceEquals(grid.SelectedItem, row)) grid.SelectedItem = row;
    }
}
