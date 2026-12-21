namespace NPlugin.UI.Infrastructure;

/// <summary>Translated option whose display remains readable in the custom ComboBox template.</summary>
public sealed class LocalizedChoice<T>
{
    public LocalizedChoice(T key, string value)
    {
        Key = key;
        Value = value;
    }
    public T Key { get; }
    public string Value { get; }
    public override string ToString() => Value;
}
