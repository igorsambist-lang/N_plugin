using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace NPlugin.Application;

public static class RibbonBuilder
{
    private const string TabName = "N Plugin";

    public static void Build(UIControlledApplication app)
    {
        app.CreateRibbonTab(TabName);

        var printPanel = app.CreateRibbonPanel(TabName, "Печать и экспорт");
        AddButton(printPanel, "npl_batchprint", "Пакетная\nпечать",
            "NPlugin.Commands.BatchPrintCommand", "print",
            "Пакетная печать листов: PDF, DWG, DXF, DWF, DWFx, DGN, IFC, NWC, изображения, печать на принтере. Имена по шаблону (аналог ProSheets).");
        AddButton(printPanel, "npl_navis", "Вид\nNavisworks",
            "NPlugin.Commands.NavisworksViewCommand", "navis",
            "Создание 3D-вида Navisworks по шаблону, опциональный экспорт NWC.");
        AddButton(printPanel, "npl_export", "Экспорт\nмоделей",
            "NPlugin.Commands.ModelExportCommand", "export",
            "Пакетный экспорт RVT, NWC и IFC: проекты, несколько видов, связи, аудит, очистка, JSON и отложенная публикация.");

        var modelPanel = app.CreateRibbonPanel(TabName, "Модель");
        AddButton(modelPanel, "npl_clash", "Пересечения",
            "NPlugin.Commands.ClashCommand", "clash",
            "Импорт XML Clash Detective и расчёт пересечений категорий: выбор, изоляция, 3D-рамка, связи и отчёт Excel.");
        AddButton(modelPanel, "npl_systems3d", "3D виды\nпо системам",
            "NPlugin.Commands.Systems3dCommand", "systems",
            "Пакетное создание 3D-видов по инженерным системам с рамкой вида.");

        var tagPanel = app.CreateRibbonPanel(TabName, "Маркировка");
        AddButton(tagPanel, "npl_tagview", "Маркировать\nна виде",
            "NPlugin.Commands.TagOnViewCommand", "tag",
            "Автоматическая маркировка элементов на закреплённом 3D-виде или плане: создание марок, исправление наложений, выноски.");

        var wsPanel = app.CreateRibbonPanel(TabName, "Рабочие наборы");
        AddButton(wsPanel, "npl_worksets", "Создать\nнаборы",
            "NPlugin.Commands.WorksetsCommand", "worksets",
            "Пакетное создание рабочих наборов из списка.");
        AddButton(wsPanel, "npl_release", "Освободить\nнаборы",
            "NPlugin.Commands.RelinquishCommand", "release",
            "Освобождение забранных рабочих наборов без входа в модель.");

        var heatPanel = app.CreateRibbonPanel(TabName, "Теплотехника");
        AddButton(heatPanel, "npl_heatloss", "Теплопотери",
            "NPlugin.Commands.HeatLossCommand", "heat",
            "Подготовка данных для расчёта теплопотерь: экспликация помещений, конструкции, ориентация, пол/стена по грунту.");
        AddButton(heatPanel, "npl_calcs", "Калькуляторы",
            "NPlugin.Commands.CalcsCommand", "calc",
            "Инженерные калькуляторы расчётного ядра: теплопотери, инфильтрация, воздухообмен, гидравлика, аэродинамика, холод, дымоудаление, VRF, оборудование.");

        var aeroPanel = app.CreateRibbonPanel(TabName, "Аэродинамика");
        AddButton(aeroPanel, "npl_aeroparams", "Создать\nпараметры",
            "NPlugin.Commands.AeroAddParametersCommand", "aero",
            "Создание общих параметров аэродинамики и заполнение начала/конца расчёта по системам.");
        AddButton(aeroPanel, "npl_aerocheck", "Проверить\nпараметры",
            "NPlugin.Commands.AeroCheckParametersCommand", "aero",
            "Легенда отметок начала/конца расчёта и исключённых элементов на активном виде.");
        AddButton(aeroPanel, "npl_aerocalc", "Выполнить\nрасчёт",
            "NPlugin.Commands.AeroCalculateCommand", "aero",
            "Аэродинамический расчёт выбранных систем: потери на трение и местные, наибольший путь, отчёты.");
        AddButton(aeroPanel, "npl_aeroclean", "Очистить\nвид",
            "NPlugin.Commands.AeroCleanViewCommand", "aero",
            "Удаление текстовых примечаний аэродинамики с активного вида.");

        var sysPanel = app.CreateRibbonPanel(TabName, "Система");
        AddButton(sysPanel, "npl_update", "Проверить\nобновления",
            "NPlugin.Commands.CheckUpdatesCommand", "update",
            "Проверка и установка обновлений плагина.");
    }

    private static void AddButton(RibbonPanel panel, string name, string text, string className, string icon, string tooltip)
    {
        var assemblyPath = Assembly.GetExecutingAssembly().Location;
        var data = new PushButtonData(name, text, assemblyPath, className)
        {
            ToolTip = tooltip,
            Image = LoadIcon(icon + "16.png"),
            LargeImage = LoadIcon(icon + "32.png")
        };
        panel.AddItem(data);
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
