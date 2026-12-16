using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace NPlugin.Application;

public sealed class IndependentCommandAvailability : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication application, CategorySet selectedCategories) => true;
}
