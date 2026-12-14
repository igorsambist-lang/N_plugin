using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using NPlugin.Core.Localization;

namespace NPlugin.Application;

public static class RibbonBuilder
{
    private const string TabName = "N Plugin";

    public static void Build(UIControlledApplication app)
    {
        app.CreateRibbonTab(TabName);
        var loc = LocalizationManager.Instance;

        var generalPanel = app.CreateRibbonPanel(TabName, loc.Get("Ribbon_General"));
        var generalMenu = AddPulldown(generalPanel, "npl_general", loc.Get("Ribbon_General"), "general",
            loc.Get("Ribbon_GeneralTip"));
        AddItem(generalMenu, "npl_update", loc.Get("Ribbon_CheckUpdates"),
            "NPlugin.Commands.CheckUpdatesCommand", "update", loc.Get("Ribbon_CheckUpdatesTip"));
        AddItem(generalMenu, "npl_language", loc.Get("Ribbon_Language"),
            "NPlugin.Commands.LanguageCommand", "language", loc.Get("Ribbon_LanguageTip"));

        var modelPanel = app.CreateRibbonPanel(TabName, loc.Get("Ribbon_Model"));
        var modelMenu = AddPulldown(modelPanel, "npl_model", loc.Get("Ribbon_Model"), "model",
            loc.Get("Ribbon_ModelTip"));
        AddItem(modelMenu, "npl_batchprint", loc.Get("Ribbon_BatchPrint"),
            "NPlugin.Commands.BatchPrintCommand", "print", loc.Get("Ribbon_BatchPrintTip"));
        AddItem(modelMenu, "npl_navis", loc.Get("Ribbon_Navisworks"),
            "NPlugin.Commands.NavisworksViewCommand", "navis", loc.Get("Ribbon_NavisworksTip"));
        AddItem(modelMenu, "npl_export", loc.Get("Ribbon_ModelExport"),
            "NPlugin.Commands.ModelExportCommand", "export", loc.Get("Ribbon_ModelExportTip"));
        AddItem(modelMenu, "npl_clash", loc.Get("Ribbon_Clash"),
            "NPlugin.Commands.ClashCommand", "clash", loc.Get("Ribbon_ClashTip"));
        AddItem(modelMenu, "npl_systems3d", loc.Get("Ribbon_Systems3d"),
            "NPlugin.Commands.Systems3dCommand", "systems", loc.Get("Ribbon_Systems3dTip"));
        AddItem(modelMenu, "npl_tagview", loc.Get("Ribbon_TagOnView"),
            "NPlugin.Commands.TagOnViewCommand", "tag", loc.Get("Ribbon_TagOnViewTip"));
        AddItem(modelMenu, "npl_worksets", loc.Get("Ribbon_Worksets"),
            "NPlugin.Commands.WorksetsCommand", "worksets", loc.Get("Ribbon_WorksetsTip"));
        AddItem(modelMenu, "npl_release", loc.Get("Ribbon_Relinquish"),
            "NPlugin.Commands.RelinquishCommand", "release", loc.Get("Ribbon_RelinquishTip"));

        var calcPanel = app.CreateRibbonPanel(TabName, loc.Get("Ribbon_Calculations"));
        var calcMenu = AddPulldown(calcPanel, "npl_calculations", loc.Get("Ribbon_Calculations"), "calc",
            loc.Get("Ribbon_CalculationsTip"));
        AddItem(calcMenu, "npl_heatloss", loc.Get("Ribbon_HeatLoss"),
            "NPlugin.Commands.HeatLossCommand", "heat", loc.Get("Ribbon_HeatLossTip"));
        AddItem(calcMenu, "npl_calcs", loc.Get("Ribbon_Calcs"),
            "NPlugin.Commands.CalcsCommand", "calc", loc.Get("Ribbon_CalcsTip"));
        AddItem(calcMenu, "npl_aeroparams", loc.Get("Ribbon_AeroParams"),
            "NPlugin.Commands.AeroAddParametersCommand", "aero", loc.Get("Ribbon_AeroParamsTip"));
        AddItem(calcMenu, "npl_aerocheck", loc.Get("Ribbon_AeroCheck"),
            "NPlugin.Commands.AeroCheckParametersCommand", "aero", loc.Get("Ribbon_AeroCheckTip"));
        AddItem(calcMenu, "npl_aerocalc", loc.Get("Ribbon_AeroCalc"),
            "NPlugin.Commands.AeroCalculateCommand", "aero", loc.Get("Ribbon_AeroCalcTip"));
        AddItem(calcMenu, "npl_aeroclean", loc.Get("Ribbon_AeroClean"),
            "NPlugin.Commands.AeroCleanViewCommand", "aero", loc.Get("Ribbon_AeroCleanTip"));
    }

    private static PulldownButton AddPulldown(RibbonPanel panel, string name, string text, string icon, string tooltip)
    {
        var data = new PulldownButtonData(name, text)
        {
            ToolTip = tooltip,
            Image = LoadIcon(icon + "16.png"),
            LargeImage = LoadIcon(icon + "32.png"),
        };
        return (PulldownButton)panel.AddItem(data);
    }

    private static void AddItem(PulldownButton menu, string name, string text, string className, string icon, string tooltip)
    {
        var assemblyPath = Assembly.GetExecutingAssembly().Location;
        var data = new PushButtonData(name, text, assemblyPath, className)
        {
            ToolTip = tooltip,
            Image = LoadIcon(icon + "16.png"),
            LargeImage = LoadIcon(icon + "32.png"),
        };
        menu.AddPushButton(data);
    }

    private static BitmapImage LoadIcon(string resourceName)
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
