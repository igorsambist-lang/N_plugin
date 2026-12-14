using System.Windows;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.Views;

public partial class Systems3dWindow : NPluginWindow
{
    public ViewModels.Systems3dViewModel VM { get; }

    public Systems3dWindow()
    {
        InitializeComponent();
        VM = new ViewModels.Systems3dViewModel();
        DataContext = VM;
    }
}
