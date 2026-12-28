namespace Noqaro.Extensibility;

public sealed record ClipboardText(string Text);

public sealed record ClipboardEmpty
{
    private ClipboardEmpty() { }
    public static ClipboardEmpty Instance { get; } = new();
}

public sealed record ClipboardWritten
{
    private ClipboardWritten() { }
    public static ClipboardWritten Instance { get; } = new();
}

public sealed record ClipboardUnavailable(string? Reason = null);

public union ClipboardTextResult(ClipboardText, ClipboardEmpty, ClipboardUnavailable);

public union ClipboardWriteResult(ClipboardWritten, ClipboardUnavailable);

public interface IClipboard
{
    Task<ClipboardTextResult> ReadTextAsync();

    Task<ClipboardWriteResult> WriteTextAsync(string text);
}
