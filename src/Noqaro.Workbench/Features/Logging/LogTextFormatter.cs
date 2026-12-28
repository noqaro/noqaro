using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Avalonia.Media;
using Microsoft.Extensions.Logging;
using Noqaro.Controls.Editor;
using Noqaro.Text;

namespace Noqaro.Workbench.Features.Logging;

internal sealed record FormattedLogDocument(
    string Text,
    ImmutableArray<StyleSpan> StyleSpans,
    ImmutableArray<LineHighlight> LineHighlights,
    ImmutableArray<FoldRegion> FoldRegions);

internal static class LogTextFormatter
{
    private static readonly Color ErrorLineTint = Color.FromArgb(26, 247, 84, 100);
    private static readonly Color WarningLineTint = Color.FromArgb(22, 224, 178, 69);

    public static FormattedLogDocument Format(IReadOnlyList<LogRecord> records)
    {
        if (records.Count == 0)
            return new FormattedLogDocument(string.Empty, [], [], []);

        var sb = new StringBuilder(records.Count * 120);
        var spans = ImmutableArray.CreateBuilder<StyleSpan>(records.Count * 5);
        var lineHighlights = ImmutableArray.CreateBuilder<LineHighlight>();
        var folds = ImmutableArray.CreateBuilder<FoldRegion>();

        int byteOffset = 0;
        int currentLine = 0;

        void AppendRaw(string text)
        {
            sb.Append(text);
            byteOffset += Encoding.UTF8.GetByteCount(text);
        }

        void AppendStyled(string text, StyleClassId styleClass, StyleModifiers modifiers = StyleModifiers.None)
        {
            if (text.Length == 0)
                return;

            int start = byteOffset;
            sb.Append(text);
            byteOffset += Encoding.UTF8.GetByteCount(text);
            spans.Add(new StyleSpan(new Interval<ByteOffset>(new ByteOffset(start), new ByteOffset(byteOffset)), styleClass, modifiers));
        }

        for (int i = 0; i < records.Count; i++)
        {
            var record = records[i];
            if (i > 0)
            {
                AppendRaw("\n");
                currentLine++;
            }

            int recordStartLine = currentLine;

            var ts = record.Timestamp.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
            AppendStyled(ts, StyleClassId.Comment);
            AppendRaw(" ");

            var (levelTag, levelStyle, levelModifiers) = record.Level switch
            {
                LogLevel.Trace => ("[TRC]", StyleClassId.Comment, StyleModifiers.None),
                LogLevel.Debug => ("[DBG]", StyleClassId.Comment, StyleModifiers.None),
                LogLevel.Information => ("[INF]", StyleClassId.Function, StyleModifiers.Bold),
                LogLevel.Warning => ("[WRN]", StyleClassId.Attribute, StyleModifiers.Bold),
                LogLevel.Error => ("[ERR]", StyleClassId.Keyword, StyleModifiers.Bold),
                LogLevel.Critical => ("[FTL]", StyleClassId.Keyword, StyleModifiers.Bold),
                _ => ("[LOG]", StyleClassId.Comment, StyleModifiers.None)
            };
            AppendStyled(levelTag, levelStyle, levelModifiers);
            AppendRaw(" ");

            AppendStyled($"[{record.Source}]", StyleClassId.Type);
            AppendRaw(" ");

            var message = NormalizeLineEndings(record.Message);
            AppendRaw(message);
            currentLine += CountLineFeeds(message);

            if (!record.Properties.IsDefaultOrEmpty)
            {
                AppendRaw("  ");
                for (int p = 0; p < record.Properties.Length; p++)
                {
                    if (p > 0)
                        AppendRaw(" ");

                    var prop = record.Properties[p];
                    AppendStyled(prop.Key, StyleClassId.Property);
                    AppendStyled("=", StyleClassId.Operator);

                    var val = NormalizeLineEndings(prop.Value).Replace('\n', ' ');
                    if (string.Equals(val, "[REDACTED]", StringComparison.Ordinal))
                        AppendStyled(val, StyleClassId.Keyword, StyleModifiers.Bold);
                    else if (IsNumeric(val))
                        AppendStyled(val, StyleClassId.Number);
                    else
                        AppendStyled(val, StyleClassId.String);
                }
            }

            if (record.Level >= LogLevel.Error)
                lineHighlights.Add(new LineHighlight(recordStartLine, ErrorLineTint));
            else if (record.Level == LogLevel.Warning)
                lineHighlights.Add(new LineHighlight(recordStartLine, WarningLineTint));

            if (!string.IsNullOrWhiteSpace(record.Exception))
            {
                int foldStartByte = byteOffset;
                var exLines = NormalizeLineEndings(record.Exception).Split('\n');
                foreach (var exLine in exLines)
                {
                    AppendRaw("\n");
                    currentLine++;
                    AppendStyled("  " + exLine, StyleClassId.Keyword, StyleModifiers.Dimmed);
                    if (record.Level >= LogLevel.Error)
                        lineHighlights.Add(new LineHighlight(currentLine, ErrorLineTint));
                }

                if (exLines.Length > 0 && byteOffset > foldStartByte)
                {
                    folds.Add(new FoldRegion(
                        new Interval<ByteOffset>(new ByteOffset(foldStartByte), new ByteOffset(byteOffset)),
                        $"… {exLines.Length} lines"));
                }
            }
        }

        return new FormattedLogDocument(
            sb.ToString(),
            spans.ToImmutable(),
            lineHighlights.ToImmutable(),
            folds.ToImmutable());
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static int CountLineFeeds(string text)
    {
        int count = 0;
        foreach (char c in text)
        {
            if (c == '\n')
                count++;
        }
        return count;
    }

    private static bool IsNumeric(string value) =>
        value.Length > 0 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
}
