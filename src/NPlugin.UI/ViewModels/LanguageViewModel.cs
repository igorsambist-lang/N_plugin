using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using NPlugin.Core.Localization;
using NPlugin.UI.Infrastructure;

namespace NPlugin.UI.ViewModels;

public sealed class LanguageOption : ViewModelBase
{
    public string Code { get; }
    public string Title { get; }
    public string Subtitle { get; }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public LanguageOption(string code, string title, string subtitle, bool isSelected)
    {
        Code = code;
        Title = title;
        Subtitle = subtitle;
        _isSelected = isSelected;
    }
}

public sealed class LanguageViewModel : ViewModelBase
{
    private readonly LocalizationManager _loc = LocalizationManager.Instance;
    private LanguageOption _selectedOption;

    public ObservableCollection<LanguageOption> Options { get; } = new ObservableCollection<LanguageOption>();

    public LanguageOption SelectedOption
    {
        get => _selectedOption;
        set
        {
            if (SetProperty(ref _selectedOption, value))
            {
                foreach (var option in Options)
                    option.IsSelected = ReferenceEquals(option, value);
            }
        }
    }

    public string RestartNote => _loc.Get("Language_RestartNote");

    public LanguageViewModel()
    {
        RebuildOptions();
        _loc.PropertyChanged += OnLocChanged;
    }

    public void Apply()
    {
        if (SelectedOption != null)
            _loc.SetLanguage(SelectedOption.Code);
    }

    private void OnLocChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LocalizationManager.CurrentLanguage))
        {
            RebuildOptions();
            OnPropertyChanged(nameof(RestartNote));
        }
    }

    private void RebuildOptions()
    {
        Options.Clear();
        var selectedCode = _loc.SelectedLanguage;
        var hostNative = PluginLanguage.Find(_loc.HostLanguage)?.NativeName ?? _loc.HostLanguage;

        Options.Add(new LanguageOption(
            "auto",
            _loc.Get("Language_Auto"),
            string.Format(_loc.Culture, _loc.Get("Language_AutoHint"), hostNative),
            selectedCode == "auto"));

        foreach (var lang in PluginLanguage.All)
        {
            Options.Add(new LanguageOption(lang.Code, lang.NativeName, lang.EnglishName, selectedCode == lang.Code));
        }

        SelectedOption = Options.FirstOrDefault(o => o.Code == selectedCode) ?? Options[0];
    }
}
