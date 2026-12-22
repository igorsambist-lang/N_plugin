using System;
using System.Collections;
using System.Linq;
using NPlugin.Core;

namespace NPlugin.Application;

internal static class RibbonIconLayout
{
    internal static void HideLabel(string tabName, string buttonName)
    {
        // Autodesk.Windows provides the presentation-only ShowText property.
        // The public Revit command, its tooltip and availability remain unchanged.
        // The public API caption remains available if this presentation property is not available.
        try
        {
            var adWindows = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "AdWindows");
            var component = adWindows?.GetType("Autodesk.Windows.ComponentManager");
            var ribbon = component?.GetProperty("Ribbon")?.GetValue(null);
            foreach (var tab in Items(ribbon, "Tabs"))
            {
                if (!string.Equals(Value(tab, "Title") as string, tabName, StringComparison.Ordinal) &&
                    !string.Equals(Value(tab, "Id") as string, tabName, StringComparison.Ordinal)) continue;
                foreach (var panel in Items(tab, "Panels"))
                {
                    var button = Find(Items(Value(panel, "Source"), "Items"), buttonName);
                    if (button == null) continue;
                    button.GetType().GetProperty("ShowText")?.SetValue(button, false);
                    Log.Info("Ribbon icon-only layout: " + buttonName);
                    return;
                }
            }
        }
        catch (Exception ex) { Log.Warn("Ribbon icon-only layout: " + ex.Message); }
    }

    private static object Find(IEnumerable items, string buttonName)
    {
        foreach (var item in items)
        {
            var id = Value(item, "Id") as string;
            if (string.Equals(Value(item, "Name") as string, buttonName, StringComparison.Ordinal) ||
                string.Equals(id, buttonName, StringComparison.Ordinal) ||
                id?.EndsWith("%" + buttonName, StringComparison.Ordinal) == true) return item;
            var child = Find(Items(item, "Items"), buttonName);
            if (child != null) return child;
        }
        return null;
    }

    private static object Value(object item, string name) => item?.GetType().GetProperty(name)?.GetValue(item);
    private static IEnumerable Items(object item, string name) => Value(item, name) as IEnumerable ?? Array.Empty<object>();
}
