using System.Text;
using Noqaro.Text;
using Noqaro.Text.IO;
using Xunit;

namespace Noqaro.Text.Tests;

public sealed class TextFileCodecTests
{
    [Fact]
    public async Task DecodeAndEncode_PreservesUtf8BomAndCrLfRoundTrip()
    {
        var ct = TestContext.Current.CancellationToken;
        var originalBytes = new byte[] { 0xEF, 0xBB, 0xBF }
            .Concat(Encoding.UTF8.GetBytes("alpha\r\nbeta\r\ngamma"))
            .ToArray();

        using var input = new MemoryStream(originalBytes);
        var result = await TextFileCodec.DecodeAsync(input, ct: ct);

        var decoded = Assert.IsType<DecodedTextDocument>(result.Value);
        Assert.Equal("utf-8", decoded.EncodingName);
        Assert.True(decoded.HasBom);
        Assert.Equal(LineEnding.CrLf, decoded.DominantLineEnding);
        Assert.False(decoded.IsMixedLineEnding);
        Assert.Equal("alpha\nbeta\ngamma", decoded.Text.ToString());

        using var output = new MemoryStream();
        await TextFileCodec.EncodeAsync(decoded.Text, decoded.EncodingName, decoded.HasBom, decoded.DominantLineEnding, output, ct);
        Assert.Equal(originalBytes, output.ToArray());
    }

    [Fact]
    public async Task DecodeAndEncode_MultiChunkUtf8LfFastPath_RoundTripsLosslessly()
    {
        var ct = TestContext.Current.CancellationToken;
        var sb = new StringBuilder();
        for (var i = 0; i < 400; i++)
            sb.Append($"Line {i}: 多字节 UTF-8 流式直通校验 🚀\n");

        var expected = sb.ToString();
        var originalBytes = Encoding.UTF8.GetBytes(expected);

        using var input = new MemoryStream(originalBytes);
        var decoded = Assert.IsType<DecodedTextDocument>((await TextFileCodec.DecodeAsync(input, ct: ct)).Value);
        Assert.Equal(expected, decoded.Text.ToString());
        Assert.Equal(LineEnding.Lf, decoded.DominantLineEnding);

        using var output = new MemoryStream();
        await TextFileCodec.EncodeAsync(decoded.Text, decoded.EncodingName, decoded.HasBom, decoded.DominantLineEnding, output, ct);
        Assert.Equal(originalBytes, output.ToArray());
    }

    [Fact]
    public async Task Decode_RejectsBinaryContent_AndDetectsMixedLineEndings()
    {
        var ct = TestContext.Current.CancellationToken;

        using var binary = new MemoryStream([0x48, 0x65, 0x00, 0x6C, 0x6F]);
        var binResult = await TextFileCodec.DecodeAsync(binary, ct: ct);
        Assert.IsType<BinaryTextRejected>(binResult.Value);

        using var mixed = new MemoryStream(Encoding.UTF8.GetBytes("a\nb\r\nc\r\n"));
        var mixedResult = await TextFileCodec.DecodeAsync(mixed, ct: ct);
        var doc = Assert.IsType<DecodedTextDocument>(mixedResult.Value);
        Assert.True(doc.IsMixedLineEnding);
        Assert.Equal(LineEnding.CrLf, doc.DominantLineEnding);
    }
}
