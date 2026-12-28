using System.Collections.Immutable;
using Generator.Equals;

namespace Noqaro.Workbench.Documents;

[Equatable]
public sealed partial record ContentFingerprint(
    long Length,
    DateTime LastWriteUtc,
    [property: OrderedEquality] ImmutableArray<byte> Sha256)
{
    public static ContentFingerprint Empty { get; } = new(0, default, []);

    public bool HasHash => !Sha256.IsDefaultOrEmpty;

    public bool MatchesMetadata(long length, DateTime lastWriteUtc) =>
        Length == length && LastWriteUtc == lastWriteUtc;

    public bool MatchesHash(ReadOnlySpan<byte> sha256) =>
        !Sha256.IsDefaultOrEmpty && Sha256.AsSpan().SequenceEqual(sha256);
}
