using System.Buffers;
using System.Text;
using System.Text.Unicode;
using UtfUnknown;

namespace Noqaro.Text.IO;

public sealed record DecodedTextDocument(
    Rope Text,
    string EncodingName,
    bool HasBom,
    LineEnding DominantLineEnding,
    bool IsMixedLineEnding);

public sealed record BinaryTextRejected
{
    private BinaryTextRejected() { }
    public static BinaryTextRejected Instance { get; } = new();
}

public union TextDecodeResult(DecodedTextDocument, BinaryTextRejected);

public static class TextFileCodec
{
    private const int ProbeBufferSize = 32 * 1024;
    private const int BinaryCheckBytes = 8 * 1024;
    private const int StreamChunkSize = 64 * 1024;
    private const int TranscodeCharSliceSize = 16 * 1024;

    public static string NormalizeNewlines(string text) =>
        text.Contains('\r', StringComparison.Ordinal)
            ? text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')
            : text;

    public static async Task<TextDecodeResult> DecodeAsync(
        Stream content,
        string? forcedEncodingName = null,
        bool? forcedHasBom = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        byte[] probeBuffer = ArrayPool<byte>.Shared.Rent(ProbeBufferSize);
        try
        {
            int probeLen = await ReadUpToAsync(content, probeBuffer, ProbeBufferSize, ct).ConfigureAwait(false);
            if (probeLen == 0)
            {
                return new DecodedTextDocument(
                    Rope.Empty,
                    forcedEncodingName ?? "utf-8",
                    forcedHasBom ?? false,
                    LineEnding.Lf,
                    IsMixedLineEnding: false);
            }

            ReadOnlySpan<byte> probeSpan = probeBuffer.AsSpan(0, probeLen);
            var (encodingName, hasBom, bomLength) = forcedEncodingName is not null
                ? ResolveForcedEncoding(probeSpan, forcedEncodingName, forcedHasBom)
                : DetectEncoding(probeSpan);

            if (forcedEncodingName is null && IsLikelyBinary(probeSpan, encodingName, bomLength))
                return BinaryTextRejected.Instance;

            Encoding encoding = TextEncodingCatalog.ResolveEncoding(encodingName, hasBom);
            var (rope, dominant, isMixed) = await DecodeStreamToRopeAsync(
                content,
                probeBuffer,
                bomLength,
                probeLen - bomLength,
                encoding,
                ct).ConfigureAwait(false);

            return new DecodedTextDocument(rope, encodingName, hasBom, dominant, isMixed);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(probeBuffer);
        }
    }

    public static async Task EncodeAsync(
        Rope text,
        string encodingName,
        bool hasBom,
        LineEnding lineEnding,
        Stream output,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(output);
        ct.ThrowIfCancellationRequested();

        Encoding encoding = TextEncodingCatalog.ResolveEncoding(encodingName, hasBom);

        if (hasBom)
        {
            byte[] preamble = encoding.GetPreamble();
            if (preamble.Length > 0)
                await output.WriteAsync(preamble, ct).ConfigureAwait(false);
        }

        if (text.IsEmpty)
            return;

        bool useCrLf = lineEnding == LineEnding.CrLf;
        if (!useCrLf && string.Equals(encoding.WebName, "utf-8", StringComparison.OrdinalIgnoreCase))
        {
            foreach (ReadOnlyMemory<byte> utf8Chunk in text.EnumerateChunks())
            {
                ct.ThrowIfCancellationRequested();
                if (!utf8Chunk.IsEmpty)
                    await output.WriteAsync(utf8Chunk, ct).ConfigureAwait(false);
            }
            return;
        }

        Decoder utf8Decoder = Encoding.UTF8.GetDecoder();
        char[] charBuffer = ArrayPool<char>.Shared.Rent(TranscodeCharSliceSize);
        char[]? crlfCharBuffer = useCrLf ? ArrayPool<char>.Shared.Rent(TranscodeCharSliceSize * 2) : null;
        byte[] byteBuffer = ArrayPool<byte>.Shared.Rent(encoding.GetMaxByteCount(TranscodeCharSliceSize * (useCrLf ? 2 : 1)));
        Encoder targetEncoder = encoding.GetEncoder();

        try
        {
            foreach (ReadOnlyMemory<byte> utf8Chunk in text.EnumerateChunks())
            {
                ct.ThrowIfCancellationRequested();
                int offset = 0;
                while (offset < utf8Chunk.Length)
                {
                    int take = Math.Min(utf8Chunk.Length - offset, TranscodeCharSliceSize);
                    int charCount = utf8Decoder.GetChars(utf8Chunk.Span.Slice(offset, take), charBuffer, flush: false);
                    offset += take;
                    if (charCount == 0)
                        continue;

                    ReadOnlySpan<char> charsToEncode = useCrLf
                        ? crlfCharBuffer.AsSpan(0, ExpandLfToCrLf(charBuffer.AsSpan(0, charCount), crlfCharBuffer!))
                        : charBuffer.AsSpan(0, charCount);

                    int byteCount = targetEncoder.GetBytes(charsToEncode, byteBuffer, flush: false);
                    if (byteCount > 0)
                        await output.WriteAsync(byteBuffer.AsMemory(0, byteCount), ct).ConfigureAwait(false);
                }
            }

            int tailChars = utf8Decoder.GetChars([], charBuffer, flush: true);
            if (tailChars > 0)
            {
                ReadOnlySpan<char> charsToEncode = useCrLf
                    ? crlfCharBuffer.AsSpan(0, ExpandLfToCrLf(charBuffer.AsSpan(0, tailChars), crlfCharBuffer!))
                    : charBuffer.AsSpan(0, tailChars);

                int byteCount = targetEncoder.GetBytes(charsToEncode, byteBuffer, flush: false);
                if (byteCount > 0)
                    await output.WriteAsync(byteBuffer.AsMemory(0, byteCount), ct).ConfigureAwait(false);
            }

            int finalBytes = targetEncoder.GetBytes([], byteBuffer, flush: true);
            if (finalBytes > 0)
                await output.WriteAsync(byteBuffer.AsMemory(0, finalBytes), ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(charBuffer);
            if (crlfCharBuffer is not null)
                ArrayPool<char>.Shared.Return(crlfCharBuffer);
            ArrayPool<byte>.Shared.Return(byteBuffer);
        }
    }

    private static (string EncodingName, bool HasBom, int BomLength) ResolveForcedEncoding(
        ReadOnlySpan<byte> probe,
        string encodingName,
        bool? forcedHasBom)
    {
        int bomLen = MatchBomLength(probe, encodingName);
        return (encodingName, forcedHasBom ?? (bomLen > 0), bomLen);
    }

    private static (string EncodingName, bool HasBom, int BomLength) DetectEncoding(ReadOnlySpan<byte> probe)
    {
        if (probe.Length >= 3 && probe[0] == 0xEF && probe[1] == 0xBB && probe[2] == 0xBF)
            return ("utf-8", true, 3);
        if (probe.Length >= 2 && probe[0] == 0xFF && probe[1] == 0xFE)
            return ("utf-16", true, 2);
        if (probe.Length >= 2 && probe[0] == 0xFE && probe[1] == 0xFF)
            return ("utf-16BE", true, 2);

        if (IsValidUtf8Prefix(probe))
            return ("utf-8", false, 0);

        DetectionResult detected = CharsetDetector.DetectFromBytes(probe.ToArray());
        if (detected.Detected is { Confidence: >= 0.4f } best && !string.IsNullOrWhiteSpace(best.EncodingName))
            return (TextEncodingCatalog.NormalizeDetectedName(best.EncodingName), false, 0);

        return ("utf-8", false, 0);
    }

    private static bool IsValidUtf8Prefix(ReadOnlySpan<byte> sample)
    {
        int len = sample.Length;
        int trim = 0;
        while (trim < 3 && len > 0 && (sample[len - 1] & 0xC0) == 0x80)
        {
            len--;
            trim++;
        }

        if (len > 0 && (sample[len - 1] & 0x80) != 0 && trim > 0)
            len--;

        return Utf8.IsValid(sample[..len]);
    }

    private static bool IsLikelyBinary(ReadOnlySpan<byte> probe, string encodingName, int bomLength)
    {
        if (encodingName.StartsWith("utf-16", StringComparison.OrdinalIgnoreCase) ||
            encodingName.StartsWith("utf-32", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int checkLen = Math.Min(probe.Length, BinaryCheckBytes);
        return probe[bomLength..checkLen].IndexOf((byte)0) >= 0;
    }

    private static int MatchBomLength(ReadOnlySpan<byte> probe, string encodingName)
    {
        if (string.Equals(encodingName, "utf-8", StringComparison.OrdinalIgnoreCase) &&
            probe.Length >= 3 && probe[0] == 0xEF && probe[1] == 0xBB && probe[2] == 0xBF)
            return 3;
        if (string.Equals(encodingName, "utf-16", StringComparison.OrdinalIgnoreCase) &&
            probe.Length >= 2 && probe[0] == 0xFF && probe[1] == 0xFE)
            return 2;
        if (string.Equals(encodingName, "utf-16BE", StringComparison.OrdinalIgnoreCase) &&
            probe.Length >= 2 && probe[0] == 0xFE && probe[1] == 0xFF)
            return 2;
        return 0;
    }

    private static async Task<(Rope Text, LineEnding Dominant, bool IsMixed)> DecodeStreamToRopeAsync(
        Stream stream,
        byte[] initialBuffer,
        int initialOffset,
        int initialCount,
        Encoding encoding,
        CancellationToken ct)
    {
        Decoder decoder = encoding.GetDecoder();
        byte[] readBuffer = ArrayPool<byte>.Shared.Rent(StreamChunkSize);
        char[] charBuffer = ArrayPool<char>.Shared.Rent(encoding.GetMaxCharCount(StreamChunkSize) + 2);
        char[] normalizedBuffer = ArrayPool<char>.Shared.Rent(encoding.GetMaxCharCount(StreamChunkSize) + 2);

        Rope rope = Rope.Empty;
        long lfCount = 0;
        long crlfCount = 0;
        bool pendingCr = false;

        try
        {
            if (initialCount > 0)
            {
                int charCount = decoder.GetChars(initialBuffer, initialOffset, initialCount, charBuffer, 0, flush: false);
                rope = AppendNormalizedChars(rope, charBuffer.AsSpan(0, charCount), normalizedBuffer, ref lfCount, ref crlfCount, ref pendingCr);
            }

            int read;
            while ((read = await stream.ReadAsync(readBuffer.AsMemory(0, StreamChunkSize), ct).ConfigureAwait(false)) > 0)
            {
                int charCount = decoder.GetChars(readBuffer, 0, read, charBuffer, 0, flush: false);
                rope = AppendNormalizedChars(rope, charBuffer.AsSpan(0, charCount), normalizedBuffer, ref lfCount, ref crlfCount, ref pendingCr);
            }

            int finalCharCount = decoder.GetChars([], charBuffer, flush: true);
            if (finalCharCount > 0)
                rope = AppendNormalizedChars(rope, charBuffer.AsSpan(0, finalCharCount), normalizedBuffer, ref lfCount, ref crlfCount, ref pendingCr);

            if (pendingCr)
            {
                lfCount++;
                rope = Rope.Concat(rope, Rope.Newline);
            }

            bool isMixed = lfCount > 0 && crlfCount > 0;
            LineEnding dominant = crlfCount > lfCount ? LineEnding.CrLf : LineEnding.Lf;
            return (rope, dominant, isMixed);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(readBuffer);
            ArrayPool<char>.Shared.Return(charBuffer);
            ArrayPool<char>.Shared.Return(normalizedBuffer);
        }
    }

    private static Rope AppendNormalizedChars(
        Rope current,
        ReadOnlySpan<char> input,
        char[] output,
        ref long lfCount,
        ref long crlfCount,
        ref bool pendingCr)
    {
        if (input.IsEmpty)
            return current;

        int outLen = 0;
        int i = 0;

        if (pendingCr)
        {
            pendingCr = false;
            if (input[0] == '\n')
            {
                crlfCount++;
                output[outLen++] = '\n';
                i = 1;
            }
            else
            {
                lfCount++;
                output[outLen++] = '\n';
            }
        }

        while (i < input.Length)
        {
            char ch = input[i];
            if (ch == '\r')
            {
                if (i + 1 < input.Length)
                {
                    if (input[i + 1] == '\n')
                    {
                        crlfCount++;
                        output[outLen++] = '\n';
                        i += 2;
                    }
                    else
                    {
                        lfCount++;
                        output[outLen++] = '\n';
                        i++;
                    }
                }
                else
                {
                    pendingCr = true;
                    i++;
                }
            }
            else
            {
                if (ch == '\n')
                    lfCount++;
                output[outLen++] = ch;
                i++;
            }
        }

        return outLen > 0
            ? Rope.Concat(current, Rope.FromChars(output.AsSpan(0, outLen)))
            : current;
    }

    private static int ExpandLfToCrLf(ReadOnlySpan<char> input, char[] output)
    {
        int written = 0;
        for (int i = 0; i < input.Length; i++)
        {
            char ch = input[i];
            if (ch == '\n')
            {
                output[written++] = '\r';
                output[written++] = '\n';
            }
            else
            {
                output[written++] = ch;
            }
        }
        return written;
    }

    private static async Task<int> ReadUpToAsync(Stream stream, byte[] buffer, int maxBytes, CancellationToken ct)
    {
        int total = 0;
        while (total < maxBytes)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total, maxBytes - total), ct).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
        }
        return total;
    }
}
