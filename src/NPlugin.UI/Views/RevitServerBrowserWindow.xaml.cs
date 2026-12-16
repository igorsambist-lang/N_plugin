using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NPlugin.Core.Exporting;
using NPlugin.UI.Infrastructure;
using NPlugin.UI.Services;

namespace NPlugin.UI.Views;

public partial class RevitServerBrowserWindow : NPluginWindow
{
    private readonly string _revitVersion;
    private string _currentPath = "";

    public RevitServerBrowserWindow(IEnumerable<string> hosts, string revitVersion)
    {
        _revitVersion = revitVersion ?? "";
        InitializeComponent();
        HostCombo.ItemsSource = (hosts ?? Enumerable.Empty<string>()).Where(host => !string.IsNullOrWhiteSpace(host)).Distinct().ToList();
        if (HostCombo.Items.Count > 0) HostCombo.SelectedIndex = 0;
        Loaded += async (sender, args) =>
        {
            if (HostCombo.Items.Count > 0) await LoadAsync();
            else StatusText.Text = "Введите имя или IP Revit Server и нажмите «Подключиться».";
        };
    }

    public List<string> SelectedPaths { get; } = new List<string>();

    private string Host => HostCombo.Text?.Trim() ?? "";

    private async Task LoadAsync()
    {
        try
        {
            StatusText.Text = "Чтение содержимого Revit Server…";
            FoldersList.ItemsSource = null;
            ModelsList.ItemsSource = null;
            var content = await RevitServerRestClient.GetContentsAsync(Host, _currentPath, _revitVersion);
            FoldersList.ItemsSource = content.Folders;
            ModelsList.ItemsSource = content.Models;
            PathText.Text = "RSN://" + Host + "/" + _currentPath;
            StatusText.Text = $"Папок: {content.Folders.Count}; моделей: {content.Models.Count}.";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async void RefreshClick(object sender, RoutedEventArgs e)
    {
        _currentPath = "";
        await LoadAsync();
    }

    private async void UpClick(object sender, RoutedEventArgs e)
    {
        if (_currentPath.Length == 0) return;
        var parts = _currentPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        parts.RemoveAt(parts.Count - 1);
        _currentPath = string.Join("/", parts);
        await LoadAsync();
    }

    private async void FolderDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!(FoldersList.SelectedItem is string folder)) return;
        _currentPath = string.IsNullOrEmpty(_currentPath) ? folder : _currentPath + "/" + folder;
        await LoadAsync();
    }

    private void ModelDoubleClick(object sender, MouseButtonEventArgs e) => SelectModels();

    private void SelectClick(object sender, RoutedEventArgs e) => SelectModels();

    private void SelectModels()
    {
        SelectedPaths.Clear();
        foreach (var model in ModelsList.SelectedItems.Cast<RevitServerModelInfo>())
        {
            var relative = string.IsNullOrEmpty(_currentPath) ? model.Name : _currentPath + "/" + model.Name;
            SelectedPaths.Add("RSN://" + Host + "/" + relative);
        }
        if (SelectedPaths.Count == 0)
        {
            StatusText.Text = "Выберите хотя бы одну модель RVT.";
            return;
        }
        DialogResult = true;
        Close();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => Close();
}
