using System.ComponentModel;
using System.Collections.Generic;
using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using NPlugin.Core;
using NPlugin.Core.Localization;

namespace NPlugin.Application;

public static class RibbonBuilder
{
    private const string TabName = "N Plugin";
    private static readonly HashSet<string> IndependentCommands = new HashSet<string>
    {
        "NPlugin.Commands.CheckUpdatesCommand",
        "NPlugin.Commands.LanguageCommand",
        "NPlugin.Commands.ModelExportCommand",
        "NPlugin.Commands.ClashCommand",
    };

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

        var generalAutomation = CreatePanel(app, PluginSection.General, "Ribbon_PanelGeneralAutomation");
        AddButton(generalAutomation, "npl_parametrization", "Ribbon_Parametrization", "Ribbon_ParametrizationTip",
            "NPlugin.Commands.ParametrizationCommand", "parametrize");
        AddButton(generalAutomation, "npl_rename", "Ribbon_Rename", "Ribbon_RenameTip",
            "NPlugin.Commands.RenameCommand", "rename");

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

        var mep = CreatePanel(app, PluginSection.Model, "Ribbon_PanelMep");
        AddButton(mep, "npl_connect", "Ribbon_ConnectConnectors", "Ribbon_ConnectConnectorsTip",
            "NPlugin.Commands.ConnectConnectorsCommand", "connect");
        AddButton(mep, "npl_rotate", "Ribbon_RotateMep", "Ribbon_RotateMepTip",
            "NPlugin.Commands.RotateMepCommand", "rotate");
        AddButton(mep, "npl_align", "Ribbon_AlignMep", "Ribbon_AlignMepTip",
            "NPlugin.Commands.AlignMepCommand", "align");
        AddButton(mep, "npl_align_elevation", "Ribbon_AlignMepElevation", "Ribbon_AlignMepElevationTip",
            "NPlugin.Commands.AlignMepElevationCommand", "elevation");
        AddButton(mep, "npl_bypass", "Ribbon_ClashBypass", "Ribbon_ClashBypassTip",
            "NPlugin.Commands.ClashBypassCommand", "bypass");

        var views = CreatePanel(app, PluginSection.Model, "Ribbon_PanelViews");
        AddButton(views, "npl_copy_views", "Ribbon_CopyViews", "Ribbon_CopyViewsTip",
            "NPlugin.Commands.CopyViewsCommand", "copyview");
        AddButton(views, "npl_copy_sheets", "Ribbon_CopySheets", "Ribbon_CopySheetsTip",
            "NPlugin.Commands.CopySheetsCommand", "copysheet");

        var tables = CreatePanel(app, PluginSection.Model, "Ribbon_PanelTables");
        AddButton(tables, "npl_export_tables", "Ribbon_ExportTables", "Ribbon_ExportTablesTip",
            "NPlugin.Commands.ExportTablesCommand", "tableexport");
        AddButton(tables, "npl_import_tables", "Ribbon_ImportTables", "Ribbon_ImportTablesTip",
            "NPlugin.Commands.ImportTablesCommand", "tableimport");

        var tagging = CreatePanel(app, PluginSection.Model, "Ribbon_PanelTagging");
        var tag3d = CreateButtonData("npl_tagview", "Ribbon_TagOnView", "Ribbon_TagOnViewTip",
            "NPlugin.Commands.TagOnViewCommand", "tag3d");
        var tagPlan = CreateButtonData("npl_plantag", "Ribbon_PlanTagging", "Ribbon_PlanTaggingTip",
            "NPlugin.Commands.PlanTaggingCommand", "tagplan");
        var dimensions = CreateButtonData("npl_smartdimension", "Ribbon_SmartDimension", "Ribbon_SmartDimensionTip",
            "NPlugin.Commands.SmartDimensionCommand", "dimension");
        var documentation = tagging.AddStackedItems(tag3d, tagPlan, dimensions);
        LocalizeIconButton((PushButton)documentation[0], "Ribbon_TagOnView", "Ribbon_TagOnViewTip", "tag3d");
        LocalizeIconButton((PushButton)documentation[1], "Ribbon_PlanTagging", "Ribbon_PlanTaggingTip", "tagplan");
        LocalizeIconButton((PushButton)documentation[2], "Ribbon_SmartDimension", "Ribbon_SmartDimensionTip", "dimension");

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
            "NPlugin.Commands.AeroAddParametersCommand", "aeroparams");
        AddButton(aero, "npl_aerocheck", "Ribbon_AeroCheck", "Ribbon_AeroCheckTip",
            "NPlugin.Commands.AeroCheckParametersCommand", "aerocheck");
        AddButton(aero, "npl_aerocalc", "Ribbon_AeroCalc", "Ribbon_AeroCalcTip",
            "NPlugin.Commands.AeroCalculateCommand", "aerocalc");
        AddButton(aero, "npl_aeroclean", "Ribbon_AeroClean", "Ribbon_AeroCleanTip",
            "NPlugin.Commands.AeroCleanViewCommand", "aeroclean");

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
            Image = LoadIcon("sectionmodel16.png"),
            LargeImage = LoadIcon("sectionmodel32.png"),
        };
        var switcher = (PulldownButton)panel.AddItem(data);
        RibbonSectionManager.SetSwitcher(switcher);

        AddSwitcherItem(switcher, "npl_sec_general", "Ribbon_General", "Ribbon_GeneralTip",
            "NPlugin.Commands.ShowGeneralSectionCommand", "sectiongeneral");
        AddSwitcherItem(switcher, "npl_sec_model", "Ribbon_Model", "Ribbon_ModelTip",
            "NPlugin.Commands.ShowModelSectionCommand", "sectionmodel");
        AddSwitcherItem(switcher, "npl_sec_calcs", "Ribbon_Calculations", "Ribbon_CalculationsTip",
            "NPlugin.Commands.ShowCalculationsSectionCommand", "sectioncalc");
    }

    private static void AddSwitcherItem(PulldownButton switcher, string name, string textKey, string tipKey, string className, string icon)
    {
        var data = new PushButtonData(name, Loc.Get(textKey), Assembly.GetExecutingAssembly().Location, className)
        {
            ToolTip = Loc.Get(tipKey),
            Image = LoadIcon(icon + "16.png"),
            LargeImage = LoadIcon(icon + "32.png"),
        };
        data.AvailabilityClassName = typeof(IndependentCommandAvailability).FullName;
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

    private static PushButtonData CreateButtonData(string name, string textKey, string tipKey, string className, string icon)
    {
        var data = new PushButtonData(name, Loc.Get(textKey), Assembly.GetExecutingAssembly().Location, className)
        {
            ToolTip = Loc.Get(tipKey),
            Image = LoadIcon(icon + "16.png"),
            LargeImage = LoadIcon(icon + "32.png"),
        };
        if (IndependentCommands.Contains(className))
            data.AvailabilityClassName = typeof(IndependentCommandAvailability).FullName;
        return data;
    }

    private static void AddButton(RibbonPanel panel, string name, string textKey, string tipKey, string className, string icon)
    {
        var item = (PushButton)panel.AddItem(CreateButtonData(name, textKey, tipKey, className, icon));
        LocalizeButton(item, textKey, tipKey, icon);
    }

    private static void LocalizeButton(PushButton item, string textKey, string tipKey, string icon)
    {
        RibbonSectionManager.RegisterLocalizer(() =>
        {
            item.ItemText = Loc.Get(textKey);
            item.ToolTip = Loc.Get(tipKey);
            item.Image = LoadIcon(icon + "16.png");
            item.LargeImage = LoadIcon(icon + "32.png");
        });
    }

    private static void LocalizeIconButton(PushButton item, string textKey, string tipKey, string icon)
    {
        RibbonSectionManager.RegisterLocalizer(() =>
        {
            // Keep the full command name in the tooltip. A stacked button with a
            // hidden text label matches the compact icon-only Revit ribbon controls.
            item.ItemText = Loc.Get(textKey);
            item.ToolTip = Loc.Get(textKey);
            item.LongDescription = Loc.Get(tipKey);
            item.Image = LoadIcon(icon + "16.png");
            item.LargeImage = LoadIcon(icon + "32.png");
            RibbonIconLayout.HideLabel(TabName, item.Name);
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
