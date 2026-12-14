using System.ComponentModel;
using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using NPlugin.Core;
using NPlugin.Core.Localization;

namespace NPlugin.Application;

public static class RibbonBuilder
{
    private const string TabName = "N Plugin";

    public static void Build(UIControlledApplication app)
    {
        app.CreateRibbonTab(TabName);
        var loc = LocalizationManager.Instance;

        BuildSectionSwitcher(app, loc);

        // Раздел «Общее»
        var generalSystem = CreatePanel(app, PluginSection.General, "Ribbon_PanelSystem");
        AddButton(generalSystem, "npl_update", "Ribbon_CheckUpdates", "Ribbon_CheckUpdatesTip",
            "NPlugin.Commands.CheckUpdatesCommand", "update");
        AddButton(generalSystem, "npl_language", "Ribbon_Language", "Ribbon_LanguageTip",
            "NPlugin.Commands.LanguageCommand", "language");

        // Раздел «Модель»
        var printExport = CreatePanel(app, PluginSection.Model, "Ribbon_PanelPrintExport");
        AddButton(printExport, "npl_batchprint", "Ribbon_BatchPrint", "Ribbon_BatchPrintTip",
            "NPlugin.Commands.BatchPrintCommand", "print");
        AddButton(printExport, "npl_navis", "Ribbon_Navisworks", "Ribbon_NavisworksTip",
            "NPlugin.Commands.NavisworksViewCommand", "navis");
        AddButton(printExport, "npl_export", "Ribbon_ModelExport", "Ribbon_ModelExportTip",
            "NPlugin.Commands.ModelExportCommand", "export");

        var coordination = CreatePanel(app, PluginSection.Model, "Ribbon_PanelCoordination");
        AddButton(coordination, "npl_clash", "Ribbon_Clash", "Ribbon_ClashTip",
            "NPlugin.Commands.ClashCommand", "clash");
        AddButton(coordination, "npl_systems3d", "Ribbon_Systems3d", "Ribbon_Systems3dTip",
            "NPlugin.Commands.Systems3dCommand", "systems");

        var tagging = CreatePanel(app, PluginSection.Model, "Ribbon_PanelTagging");
        AddButton(tagging, "npl_tagview", "Ribbon_TagOnView", "Ribbon_TagOnViewTip",
            "NPlugin.Commands.TagOnViewCommand", "tag");

        var worksets = CreatePanel(app, PluginSection.Model, "Ribbon_PanelWorksets");
        AddButton(worksets, "npl_worksets", "Ribbon_Worksets", "Ribbon_WorksetsTip",
            "NPlugin.Commands.WorksetsCommand", "worksets");
        AddButton(worksets, "npl_release", "Ribbon_Relinquish", "Ribbon_RelinquishTip",
            "NPlugin.Commands.RelinquishCommand", "release");

        // Раздел «Расчёты»
        var thermal = CreatePanel(app, PluginSection.Calculations, "Ribbon_PanelThermal");
        AddButton(thermal, "npl_heatloss", "Ribbon_HeatLoss", "Ribbon_HeatLossTip",
            "NPlugin.Commands.HeatLossCommand", "heat");
        AddButton(thermal, "npl_calcs", "Ribbon_Calcs", "Ribbon_CalcsTip",
            "NPlugin.Commands.CalcsCommand", "calc");

        var aero = CreatePanel(app, PluginSection.Calculations, "Ribbon_PanelAero");
        AddButton(aero, "npl_aeroparams", "Ribbon_AeroParams", "Ribbon_AeroParamsTip",
            "NPlugin.Commands.AeroAddParametersCommand", "aero");
        AddButton(aero, "npl_aerocheck", "Ribbon_AeroCheck", "Ribbon_AeroCheckTip",
            "NPlugin.Commands.AeroCheckParametersCommand", "aero");
        AddButton(aero, "npl_aerocalc", "Ribbon_AeroCalc", "Ribbon_AeroCalcTip",
            "NPlugin.Commands.AeroCalculateCommand", "aero");
        AddButton(aero, "npl_aeroclean", "Ribbon_AeroClean", "Ribbon_AeroCleanTip",
            "NPlugin.Commands.AeroCleanViewCommand", "aero");

        var saved = RibbonSectionConfig.Load(Paths.RibbonSectionConfigPath);
        RibbonSectionManager.ApplySection(RibbonSectionConfig.ParseSection(saved.Section), persist: false);

        loc.PropertyChanged += OnLanguageChanged;
    }

    private static void BuildSectionSwitcher(UIControlledApplication app, LocalizationManager loc)
    {
        var panel = app.CreateRibbonPanel(TabName, loc.Get("Ribbon_SectionPanel"));
        RibbonSectionManager.RegisterLocalizer(() => panel.Title = loc.Get("Ribbon_SectionPanel"));

        var data = new PulldownButtonData("npl_section_switcher", loc.Get("Ribbon_Model"))
        {
            ToolTip = loc.Get("Ribbon_SectionSwitchTip"),
            Image = LoadIcon("model16.png"),
            LargeImage = LoadIcon("model32.png"),
        };
        var switcher = (PulldownButton)panel.AddItem(data);
        RibbonSectionManager.SetSwitcher(switcher);

        AddSwitcherItem(switcher, "npl_sec_general", "Ribbon_General", "Ribbon_GeneralTip",
            "NPlugin.Commands.ShowGeneralSectionCommand", "general");
        AddSwitcherItem(switcher, "npl_sec_model", "Ribbon_Model", "Ribbon_ModelTip",
            "NPlugin.Commands.ShowModelSectionCommand", "model");
        AddSwitcherItem(switcher, "npl_sec_calcs", "Ribbon_Calculations", "Ribbon_CalculationsTip",
            "NPlugin.Commands.ShowCalculationsSectionCommand", "calc");
    }

    private static void AddSwitcherItem(PulldownButton switcher, string name, string textKey, string tipKey, string className, string icon)
    {
        var data = new PushButtonData(name, Loc.Get(textKey), Assembly.GetExecutingAssembly().Location, className)
        {
            ToolTip = Loc.Get(tipKey),
            Image = LoadIcon(icon + "16.png"),
            LargeImage = LoadIcon(icon + "32.png"),
        };
        var item = switcher.AddPushButton(data);
        RibbonSectionManager.RegisterLocalizer(() =>
        {
            item.ItemText = Loc.Get(textKey);
            item.ToolTip = Loc.Get(tipKey);
            item.Image = LoadIcon(icon + "16.png");
            item.LargeImage = LoadIcon(icon + "32.png");
        });
    }

    private static RibbonPanel CreatePanel(UIControlledApplication app, PluginSection section, string titleKey)
    {
        var panel = app.CreateRibbonPanel(TabName, Loc.Get(titleKey));
        RibbonSectionManager.RegisterPanel(section, panel);
        RibbonSectionManager.RegisterLocalizer(() => panel.Title = Loc.Get(titleKey));
        return panel;
    }

    private static void AddButton(RibbonPanel panel, string name, string textKey, string tipKey, string className, string icon)
    {
        var data = new PushButtonData(name, Loc.Get(textKey), Assembly.GetExecutingAssembly().Location, className)
        {
            ToolTip = Loc.Get(tipKey),
            Image = LoadIcon(icon + "16.png"),
            LargeImage = LoadIcon(icon + "32.png"),
        };
        var item = (PushButton)panel.AddItem(data);
        RibbonSectionManager.RegisterLocalizer(() =>
        {
            item.ItemText = Loc.Get(textKey);
            item.ToolTip = Loc.Get(tipKey);
            item.Image = LoadIcon(icon + "16.png");
            item.LargeImage = LoadIcon(icon + "32.png");
        });
    }

    private static void OnLanguageChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LocalizationManager.CurrentLanguage))
            RibbonSectionManager.LocalizeAll();
    }

    internal static BitmapImage LoadIcon(string resourceName)
    {
        try
        {
            var asm = typeof(NPlugin.UI.Views.BatchPrintWindow).Assembly;
            using var stream = asm.GetManifestResourceStream("NPlugin.UI.Icons." + resourceName);
            if (stream == null)
                return null;

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = stream;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }
}
