using System.Windows;
using NPlugin.UI.Infrastructure;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.Views;

public partial class BatchPrintWindow : NPluginWindow
{
    public ViewModels.BatchPrintViewModel VM { get; }

    public BatchPrintWindow()
    {
        InitializeComponent();
        VM = new ViewModels.BatchPrintViewModel();
        DataContext = VM;
    }

    private void WindowLoaded(object sender, RoutedEventArgs e)
    {
        // загружает окружение (принтеры, форматы бумаги, наборы настроек) и список листов
        if (VM.RefreshCommand.CanExecute(null))
            VM.RefreshCommand.Execute(null);
    }

    private void BrowseOutputClick(object sender, RoutedEventArgs e)
    {
        using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
        {
            dialog.Description = Loc.Get("Print_PickOutputFolder");
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                VM.OutputDir = dialog.SelectedPath;
        }
    }

    private void InsertTokenClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string token)
            VM.FileTemplate = (VM.FileTemplate ?? "") + token;
    }
}
