using System.Windows;
using System.Windows.Controls;
using NPlugin.Manager.ViewModels;

namespace NPlugin.Manager.Views;

public partial class CoordinationExclusionsView : UserControl
{
    public CoordinationExclusionsView()
    {
        InitializeComponent();
    }

    private void NodeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is CoordinationExclusionsViewModel vm) vm.SelectedNode = e.NewValue as ExclusionNodeVm;
    }
}
