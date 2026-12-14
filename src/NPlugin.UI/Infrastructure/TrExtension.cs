using System;
using System.Windows.Data;
using System.Windows.Markup;
using NPlugin.Core.Localization;

namespace NPlugin.UI.Infrastructure;

/// <summary>
/// Локализованная строка в XAML: Text="{loc:Tr Common_Ok}".
/// При смене языка через LocalizationManager все открытые окна обновляются автоматически.
/// </summary>
[MarkupExtensionReturnType(typeof(BindingExpression))]
public sealed class TrExtension : MarkupExtension
{
    public string Key { get; set; }

    public TrExtension()
    {
    }

    public TrExtension(string key)
    {
        Key = key;
    }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        if (string.IsNullOrEmpty(Key))
            return "";

        var binding = new Binding("[" + Key + "]")
        {
            Source = LocalizationManager.Instance,
            Mode = BindingMode.OneWay,
            FallbackValue = Key,
        };
        return binding.ProvideValue(serviceProvider);
    }
}
