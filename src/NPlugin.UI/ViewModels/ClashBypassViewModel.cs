namespace NPlugin.UI.ViewModels;

public sealed class ClashBypassSettings
{
    public double ClearanceMillimeters { get; set; } = 100;
    public double AngleDegrees { get; set; } = 45;
    public string Direction { get; set; } = "Up";
}
