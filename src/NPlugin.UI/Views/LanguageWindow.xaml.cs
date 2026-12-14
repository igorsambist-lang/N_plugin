using System.Windows;
using NPlugin.UI.Infrastructure;
using NPlugin.UI.ViewModels;

namespace NPlugin.UI.Views;

public partial class LanguageWindow : NPluginWindow
{
    public LanguageViewModel VM { get; }

    public LanguageWindow()
    {
        InitializeComponent();
        VM = new LanguageViewModel();
        DataContext = VM;
    }

    private void OkClick(object sender, RoutedEventArgs e)
    {
        VM.Apply();
        DialogResult = true;
        Close();
    }
}
