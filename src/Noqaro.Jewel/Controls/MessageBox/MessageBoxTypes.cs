namespace Noqaro.Jewel.Controls;

public enum MessageBoxIcon
{
    None,
    Information,
    Question,
    Warning,
    Error,
}

public enum MessageBoxButton
{
    OK,
    OKCancel,
    YesNo,
    YesNoCancel,
}

public enum MessageBoxResult
{
    None,
    OK,
    Cancel,
    Yes,
    No,
}

public sealed class MessageBoxButton<T>(string text, T value)
{
    public string Text { get; } = text;
    public T Value { get; } = value;
    public bool IsDefault { get; init; }
    public bool IsCancel { get; init; }
    public bool IsDestructive { get; init; }
    public Func<Task>? OnClick { get; init; }
}

internal sealed record MessageBoxChoice(
    string Text,
    object? Value,
    bool IsDefault,
    bool IsCancel,
    bool IsDestructive,
    Func<Task>? OnClick);
