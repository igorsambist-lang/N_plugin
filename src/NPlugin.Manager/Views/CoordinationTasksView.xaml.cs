using System.Windows.Controls;
using System.Windows.Input;
using System.Windows;
using NPlugin.Manager.ViewModels;

namespace NPlugin.Manager.Views;

public partial class CoordinationTasksView : UserControl
{
    public CoordinationTasksView()
    {
        InitializeComponent();
    }

    private void TaskSelected(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is CoordinationTaskRowVm row && DataContext is CoordinationTasksViewModel vm)
            vm.SelectedTask = row;
    }
}
