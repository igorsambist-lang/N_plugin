using System.Windows;

namespace NPlugin.UI.Views;

public partial class CalcsWindow : Window
{
    public CalcsWindow(ViewModels.CalcsViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }
}
