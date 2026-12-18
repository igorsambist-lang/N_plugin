using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shell;
using NPlugin.Core.Localization;
using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.UI.Infrastructure;

/// <summary>
/// Базовое окно плагина: подключает NPluginTheme только к своим ресурсам (не затрагивая Revit),
/// добавляет скруглённую рамку с аппаратным ускорением и единый заголовок.
/// </summary>
public class NPluginWindow : Window
{
    private static readonly Uri ThemeUri = new Uri("/NPlugin.UI;component/Themes/NPluginTheme.xaml", UriKind.Relative);
    private static readonly Lazy<ResourceDictionary> Theme = new Lazy<ResourceDictionary>(
        () => new ResourceDictionary { Source = ThemeUri });

    private bool _chromeBuilt;
    private bool _wrapping;
    private bool _changingContent;
    private Grid _shell;
    private Grid _bodyHost;
    private Border _shellBorder;
    private TextBlock _maximizeGlyph;
    private Button _minimizeButton;
    private Button _maximizeButton;

    public NPluginWindow()
    {
        WindowStyle = WindowStyle.None;
        Background = new SolidColorBrush(Color.FromRgb(0xF2, 0xF5, 0xFA));
        Foreground = new SolidColorBrush(Color.FromRgb(0x1C, 0x24, 0x30));
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 12.5;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 48,
            CornerRadius = new CornerRadius(12),
            GlassFrameThickness = new Thickness(-1),
            ResizeBorderThickness = new Thickness(6),
            UseAeroCaptionButtons = false,
        });

        EnsureTheme();

        SetBinding(FlowDirectionProperty, new Binding(nameof(LocalizationManager.IsRightToLeft))
        {
            Source = LocalizationManager.Instance,
            Converter = FlowDirectionConverter.Instance,
        });

        SetBinding(HeaderTitleProperty, new Binding(nameof(Title))
        {
            Source = this,
            Converter = WindowTitleConverter.Instance,
        });

        StateChanged += (s, e) => UpdateWindowStateVisuals();
    }

    public string HeaderTitle
    {
        get => (string)GetValue(HeaderTitleProperty);
        private set => SetValue(HeaderTitleProperty, value);
    }

    public static readonly DependencyProperty HeaderTitleProperty = DependencyProperty.Register(
        nameof(HeaderTitle), typeof(string), typeof(NPluginWindow), new PropertyMetadata("N Plugin"));

    public string HeaderSubtitle
    {
        get => (string)GetValue(HeaderSubtitleProperty);
        set => SetValue(HeaderSubtitleProperty, value);
    }

    public static readonly DependencyProperty HeaderSubtitleProperty = DependencyProperty.Register(
        nameof(HeaderSubtitle), typeof(string), typeof(NPluginWindow), new PropertyMetadata(null));

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        EnsureTheme();
        if (!_changingContent) BuildChrome();
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        if (_wrapping)
        {
            base.OnContentChanged(oldContent, newContent);
            return;
        }

        // Assigning Content can initialize a programmatically created window inside WPF's callback.
        _changingContent = true;
        try { base.OnContentChanged(oldContent, newContent); }
        finally { _changingContent = false; }

        if (!_chromeBuilt)
        {
            if (IsInitialized) BuildChrome();
        }
        else if (!ReferenceEquals(newContent, _shell))
        {
            WrapContent(newContent as UIElement);
        }
    }

    private void EnsureTheme()
    {
        foreach (var dict in Resources.MergedDictionaries)
        {
            if (dict.Source == ThemeUri)
                return;
        }

        Resources.MergedDictionaries.Insert(0, Theme.Value);
    }

    private void BuildChrome()
    {
        if (_chromeBuilt)
            return;

        _chromeBuilt = true;
        var body = Content as UIElement;

        var header = BuildHeader();
        _shellBorder = new Border
        {
            Background = Background,
            CornerRadius = new CornerRadius(12),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
        };

        _shell = new Grid();
        _shell.Children.Add(_shellBorder);

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(header);
        _bodyHost = new Grid();
        Grid.SetRow(_bodyHost, 1);
        layout.Children.Add(_bodyHost);
        _shellBorder.Child = layout;
        WrapContent(body);

        ApplyResizeMode();
        UpdateWindowStateVisuals();
    }

    private Grid BuildHeader()
    {
        var header = new Grid
        {
            Height = 48,
            Background = new SolidColorBrush(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF)),
        };
        header.Children.Add(new Border
        {
            Height = 1,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = new SolidColorBrush(Color.FromArgb(0x17, 0x60, 0x70, 0xA0)),
        });

        var layout = new Grid { Margin = new Thickness(18, 0, 12, 0) };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleText = new TextBlock
        {
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x1C, 0x24, 0x30)),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleText.SetBinding(TextBlock.TextProperty, new Binding(nameof(HeaderTitle)) { Source = this });
        titles.Children.Add(titleText);

        var version = typeof(NPluginWindow).Assembly.GetName().Version;
        var subtitle = new TextBlock
        {
            Text = version != null ? $"N Plugin · {version.Major}.{version.Minor}.{version.Build}" : "N Plugin",
            FontSize = 11,
            Margin = new Thickness(0, 1, 0, 0),
            Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x97, 0xA8)),
        };
        subtitle.SetBinding(TextBlock.TextProperty, new Binding(nameof(HeaderSubtitle))
        {
            Source = this,
            TargetNullValue = version != null ? $"N Plugin · {version.Major}.{version.Minor}.{version.Build}" : "N Plugin",
            FallbackValue = version != null ? $"N Plugin · {version.Major}.{version.Minor}.{version.Build}" : "N Plugin",
        });
        titles.Children.Add(subtitle);
        layout.Children.Add(titles);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        WindowChrome.SetIsHitTestVisibleInChrome(buttons, true);

        _minimizeButton = CreateCaptionButton("—", Loc.Get("Common_Minimize"), "NPluginCaptionButton", () => WindowState = WindowState.Minimized);
        _maximizeButton = CreateCaptionButton("▢", Loc.Get("Common_Maximize"), "NPluginCaptionButton", ToggleMaximize);
        _maximizeGlyph = (TextBlock)_maximizeButton.Content;
        var closeButton = CreateCaptionButton("✕", Loc.Get("Common_Close"), "NPluginCaptionCloseButton", Close);

        buttons.Children.Add(_minimizeButton);
        buttons.Children.Add(_maximizeButton);
        buttons.Children.Add(closeButton);
        Grid.SetColumn(buttons, 1);
        layout.Children.Add(buttons);
        header.Children.Add(layout);
        return header;
    }

    private void WrapContent(UIElement body)
    {
        _wrapping = true;
        try
        {
            // Release the window's logical child before attaching it to the layout.
            if (!ReferenceEquals(Content, _shell))
                Content = _shell;

            _bodyHost.Children.Clear();
            if (body != null)
                _bodyHost.Children.Add(body);
        }
        finally
        {
            _wrapping = false;
        }
    }

    private static Button CreateCaptionButton(string glyph, string tooltip, string styleKey, Action action)
    {
        var button = new Button
        {
            Content = new TextBlock
            {
                Text = glyph,
                FontSize = styleKey == "NPluginCaptionCloseButton" ? 11.5 : 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            ToolTip = tooltip,
            Width = 32,
            Height = 28,
            Margin = new Thickness(2, 0, 0, 0),
            Padding = new Thickness(0),
            Focusable = false,
            Style = (Style)Theme.Value[styleKey],
        };
        button.Click += (s, e) => action();
        return button;
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void ApplyResizeMode()
    {
        var canResize = ResizeMode == ResizeMode.CanResize || ResizeMode == ResizeMode.CanResizeWithGrip;
        var chrome = WindowChrome.GetWindowChrome(this);
        if (chrome != null)
            chrome.ResizeBorderThickness = canResize ? new Thickness(6) : new Thickness(0);

        if (_minimizeButton != null)
            _minimizeButton.Visibility = ResizeMode != ResizeMode.NoResize ? Visibility.Visible : Visibility.Collapsed;
        if (_maximizeButton != null)
            _maximizeButton.Visibility = canResize ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateWindowStateVisuals()
    {
        if (_shellBorder == null)
            return;

        var maximized = WindowState == WindowState.Maximized;
        var radius = maximized ? 0 : (ResizeMode == ResizeMode.NoResize ? 10 : 12);
        if (_maximizeGlyph != null)
        {
            _maximizeGlyph.Text = maximized ? "❐" : "▢";
            if (_maximizeButton != null)
                _maximizeButton.ToolTip = maximized ? Loc.Get("Common_Restore") : Loc.Get("Common_Maximize");
        }

        _shellBorder.CornerRadius = new CornerRadius(radius);
        _shellBorder.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
        _shellBorder.Margin = maximized ? new Thickness(8) : new Thickness(0);
        _shellBorder.Effect = maximized ? null : (Effect)Theme.Value["NPluginWindowShadow"];
    }

    internal sealed class FlowDirectionConverter : IValueConverter
    {
        public static readonly FlowDirectionConverter Instance = new FlowDirectionConverter();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is bool rtl && rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is FlowDirection dir && dir == FlowDirection.RightToLeft;
        }
    }

    private sealed class WindowTitleConverter : IValueConverter
    {
        public static readonly WindowTitleConverter Instance = new WindowTitleConverter();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var title = value as string ?? "";
            const string prefix = "N Plugin — ";
            if (title.StartsWith(prefix, StringComparison.Ordinal))
                title = title.Substring(prefix.Length);

            var buildIdx = title.IndexOf(Loc.Get("Common_BuildSuffix"), StringComparison.Ordinal);
            return buildIdx >= 0 ? title.Substring(0, buildIdx) : title;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
