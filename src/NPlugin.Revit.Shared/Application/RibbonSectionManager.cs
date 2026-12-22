using System;
using System.Collections.Generic;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using NPlugin.Core;
using NPlugin.Core.Localization;

namespace NPlugin.Application;

/// <summary>
/// Переключает видимость панелей ленты по выбранному разделу (Общее / Модель / Расчёты)
/// и обновляет подписи ленты при смене языка без перезапуска Revit.
/// </summary>
public static class RibbonSectionManager
{
    private static readonly List<KeyValuePair<PluginSection, RibbonPanel>> Panels =
        new List<KeyValuePair<PluginSection, RibbonPanel>>();

    private static readonly List<Action> Localizers = new List<Action>();
    private static PulldownButton _switcher;
    private static PluginSection _current = PluginSection.Model;

    public static void SetSwitcher(PulldownButton switcher)
    {
        _switcher = switcher;
    }

    public static void RegisterPanel(PluginSection section, RibbonPanel panel)
    {
        Panels.Add(new KeyValuePair<PluginSection, RibbonPanel>(section, panel));
    }

    public static void RegisterLocalizer(Action localize)
    {
        Localizers.Add(localize);
        TryRun(localize);
    }

    public static void ApplySection(PluginSection section, bool persist = true)
    {
        _current = section;
        foreach (var pair in Panels)
        {
            var panel = pair.Value;
            var visible = pair.Key == section;
            TryRun(() => panel.Visible = visible);
        }

        UpdateSwitcher();

        if (persist)
        {
            try
            {
                new RibbonSectionConfig { Section = section.ToString() }.Save(Paths.RibbonSectionConfigPath);
            }
            catch (Exception ex)
            {
                Log.Warn("Не удалось сохранить раздел ленты: " + ex.Message);
            }
        }
    }

    public static void LocalizeAll()
    {
        foreach (var localize in Localizers)
            TryRun(localize);
        UpdateSwitcher();
    }

    public static string SectionTitleKey(PluginSection section)
    {
        switch (section)
        {
            case PluginSection.General: return "Ribbon_General";
            case PluginSection.Calculations: return "Ribbon_Calculations";
            default: return "Ribbon_Model";
        }
    }

    public static string SectionIcon(PluginSection section)
    {
        switch (section)
        {
            case PluginSection.General: return "sectiongeneral";
            case PluginSection.Calculations: return "sectioncalc";
            default: return "sectionmodel";
        }
    }

    private static void UpdateSwitcher()
    {
        if (_switcher == null)
            return;

        TryRun(() =>
        {
            _switcher.ItemText = Loc.Get(SectionTitleKey(_current));
            _switcher.ToolTip = Loc.Get("Ribbon_SectionSwitchTip");
            _switcher.Image = RibbonBuilder.LoadIcon(SectionIcon(_current) + "16.png");
            _switcher.LargeImage = RibbonBuilder.LoadIcon(SectionIcon(_current) + "32.png");
        });
    }

    private static void TryRun(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log.Warn("Ribbon update skipped: " + ex.Message);
        }
    }
}
