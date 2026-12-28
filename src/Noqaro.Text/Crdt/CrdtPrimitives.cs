using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Generator.Equals;

namespace Noqaro.Text;

public readonly record struct ReplicaId(ulong Value) : IComparable<ReplicaId>
{
    public static ReplicaId Seed => new(0UL);

    public int CompareTo(ReplicaId other) => Value.CompareTo(other.Value);
    public override string ToString() => $"R{Value}";
}

public readonly record struct LamportClock(ulong Value) : IComparable<LamportClock>
{
    public static LamportClock Zero => new(0UL);

    public LamportClock Next() => new(Value + 1UL);
    public LamportClock Witness(LamportClock remote) => new(Math.Max(Value, remote.Value) + 1UL);
    public int CompareTo(LamportClock other) => Value.CompareTo(other.Value);

    public static bool operator <(LamportClock left, LamportClock right) => left.Value < right.Value;
    public static bool operator >(LamportClock left, LamportClock right) => left.Value > right.Value;
    public static bool operator <=(LamportClock left, LamportClock right) => left.Value <= right.Value;
    public static bool operator >=(LamportClock left, LamportClock right) => left.Value >= right.Value;
}

public readonly record struct OperationId(LamportClock Clock, ReplicaId Replica) : IComparable<OperationId>
{
    public static OperationId Root => new(LamportClock.Zero, ReplicaId.Seed);

    public int CompareTo(OperationId other)
    {
        int clockCmp = Clock.CompareTo(other.Clock);
        return clockCmp != 0 ? clockCmp : Replica.CompareTo(other.Replica);
    }

    public static bool operator <(OperationId left, OperationId right) => left.CompareTo(right) < 0;
    public static bool operator >(OperationId left, OperationId right) => left.CompareTo(right) > 0;
    public static bool operator <=(OperationId left, OperationId right) => left.CompareTo(right) <= 0;
    public static bool operator >=(OperationId left, OperationId right) => left.CompareTo(right) >= 0;
}

public readonly record struct LogicalId(ReplicaId Replica, int SeqOffset) : IComparable<LogicalId>
{
    public static LogicalId Root => new(ReplicaId.Seed, -1);
    public bool IsRoot => Replica == ReplicaId.Seed && SeqOffset < 0;

    public int CompareTo(LogicalId other)
    {
        int repCmp = Replica.CompareTo(other.Replica);
        return repCmp != 0 ? repCmp : SeqOffset.CompareTo(other.SeqOffset);
    }
}

public readonly record struct LogicalRange(ReplicaId Replica, Interval<int> SeqSpan)
{
    public int Length => SeqSpan.End - SeqSpan.Start;
}

public enum FugueSide : byte
{
    Left = 0,
    Right = 1
}

public enum AnchorKind : byte
{
    Start = 0,
    End = 1,
    Logical = 2
}

/// <summary>
/// Stable logical position in a <see cref="CollaborativeBuffer"/> that tracks edits across replicas.
/// </summary>
public readonly record struct Anchor
{
    public AnchorKind Kind { get; }
    public LogicalId Target { get; }
    public Affinity Affinity { get; }

    private Anchor(AnchorKind kind, LogicalId target, Affinity affinity)
    {
        Kind = kind;
        Target = target;
        Affinity = affinity;
    }

    public static Anchor Start => default;
    public static Anchor End => new(AnchorKind.End, LogicalId.Root, Affinity.Forward);

    public static Anchor AtLogical(LogicalId target, Affinity affinity) =>
        target.IsRoot
            ? (affinity == Affinity.Backward ? Start : End)
            : new Anchor(AnchorKind.Logical, target, affinity);
}

[Equatable]
public sealed partial record VersionVector
{
    public static VersionVector Empty { get; } = new(ImmutableDictionary<ReplicaId, int>.Empty);

    [UnorderedEquality]
    public ImmutableDictionary<ReplicaId, int> ObservedBytes { get; }

    public VersionVector(ImmutableDictionary<ReplicaId, int> observedBytes)
    {
        ObservedBytes = observedBytes;
    }

    public int GetObserved(ReplicaId replica) =>
        ObservedBytes.TryGetValue(replica, out int count) ? count : 0;

    public bool Contains(LogicalId id) =>
        id.IsRoot || GetObserved(id.Replica) > id.SeqOffset;

    public bool ContainsRange(LogicalRange range) =>
        GetObserved(range.Replica) >= range.SeqSpan.End;

    public VersionVector WithObserved(ReplicaId replica, int byteCount) =>
        new(ObservedBytes.SetItem(replica, Math.Max(GetObserved(replica), byteCount)));
}

public sealed record CrdtInsert(
    OperationId Id,
    int StartSeq,
    Rope Text,
    LogicalId Parent,
    FugueSide Side,
    OperationId UndoGroup);

[Equatable]
public sealed partial record CrdtDelete(
    OperationId Id,
    [property: OrderedEquality] ImmutableArray<LogicalRange> Targets,
    OperationId UndoGroup);

public sealed record CrdtUndoToggle(
    OperationId Id,
    OperationId TargetUndoGroup,
    int Counter);

public union CrdtOperation(
    CrdtInsert,
    CrdtDelete,
    CrdtUndoToggle) : IEquatable<CrdtOperation>
{
    public bool Equals(CrdtOperation other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is CrdtOperation other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(CrdtOperation left, CrdtOperation right) => left.Equals(right);
    public static bool operator !=(CrdtOperation left, CrdtOperation right) => !left.Equals(right);
}

internal readonly struct UndoGroupSet : IEquatable<UndoGroupSet>
{
    private readonly OperationId _single;
    private readonly ImmutableArray<OperationId> _multiple;
    private readonly byte _mode; // 0 = empty, 1 = single, 2 = multiple

    public static UndoGroupSet Empty => default;
    public bool IsEmpty => _mode == 0;

    private UndoGroupSet(OperationId single)
    {
        _single = single;
        _multiple = default;
        _mode = 1;
    }

    private UndoGroupSet(ImmutableArray<OperationId> sorted)
    {
        _single = default;
        _multiple = sorted;
        _mode = 2;
    }

    public UndoGroupSet Add(OperationId id)
    {
        if (_mode == 0)
            return new UndoGroupSet(id);

        if (_mode == 1)
        {
            int cmp = _single.CompareTo(id);
            if (cmp == 0)
                return this;
            return cmp < 0
                ? new UndoGroupSet([_single, id])
                : new UndoGroupSet([id, _single]);
        }

        int idx = _multiple.BinarySearch(id);
        return idx >= 0 ? this : new UndoGroupSet(_multiple.Insert(~idx, id));
    }

    public bool AnyActive(CollaborativeBuffer buffer)
    {
        if (_mode == 0)
            return false;
        if (_mode == 1)
            return !buffer.IsUndoGroupUndone(_single);

        foreach (OperationId id in _multiple)
        {
            if (!buffer.IsUndoGroupUndone(id))
                return true;
        }
        return false;
    }

    public bool Equals(UndoGroupSet other)
    {
        if (_mode != other._mode)
            return false;
        return _mode switch
        {
            0 => true,
            1 => _single == other._single,
            _ => _multiple.AsSpan().SequenceEqual(other._multiple.AsSpan())
        };
    }

    public override bool Equals(object? obj) => obj is UndoGroupSet other && Equals(other);
    public override int GetHashCode() => _mode switch
    {
        0 => 0,
        1 => _single.GetHashCode(),
        _ => HashCode.Combine(_multiple.Length, _multiple[0])
    };

    public static bool operator ==(UndoGroupSet left, UndoGroupSet right) => left.Equals(right);
    public static bool operator !=(UndoGroupSet left, UndoGroupSet right) => !left.Equals(right);
}

internal readonly struct Locator : IComparable<Locator>, IEquatable<Locator>, IMonoid<Locator>
{
    private const int InlineCapacity = 8;
    private const byte MaxSentinelLength = byte.MaxValue;

    [InlineArray(InlineCapacity)]
    private struct DigitInline8
    {
        private ushort _d0;
    }

    private readonly DigitInline8 _inline;
    private readonly ushort[]? _overflow;
    private readonly byte _length;

    public static Locator Identity => Min;
    public static Locator Min => default;
    public static Locator Max => new(MaxSentinelLength);

    public bool IsMax => _length == MaxSentinelLength;

    private Locator(byte sentinel)
    {
        _inline = default;
        _overflow = null;
        _length = sentinel;
    }

    private Locator(ReadOnlySpan<ushort> digits)
    {
        _inline = default;
        if (digits.Length <= InlineCapacity)
        {
            _overflow = null;
            _length = (byte)digits.Length;
            digits.CopyTo(MemoryMarshal.CreateSpan(ref _inline[0], InlineCapacity));
        }
        else
        {
            _overflow = digits.ToArray();
            _length = (byte)Math.Min(254, digits.Length);
        }
    }

    private ReadOnlySpan<ushort> AsSpan() =>
        _overflow is not null
            ? _overflow
            : MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in _inline[0]), _length);

    public static Locator Combine(in Locator left, in Locator right) =>
        left.CompareTo(right) >= 0 ? left : right;

    public static Locator Between(Locator lower, Locator upper)
    {
        if (lower.CompareTo(upper) >= 0)
            throw new ArgumentException("lower must be strictly less than upper.");

        ReadOnlySpan<ushort> a = lower.IsMax ? default : lower.AsSpan();
        ReadOnlySpan<ushort> b = upper.IsMax ? default : upper.AsSpan();

        int maxOut = Math.Max(a.Length, b.Length) + 2;
        Span<ushort> scratch = maxOut <= 32 ? stackalloc ushort[maxOut] : new ushort[maxOut];
        int count = 0;
        int depth = 0;
        bool upperUnbounded = upper.IsMax;

        while (true)
        {
            int lowDigit = depth < a.Length ? a[depth] : 0;
            int highDigit = (!upperUnbounded && depth < b.Length) ? b[depth] : 65536;

            if (highDigit - lowDigit > 1)
            {
                int mid = lowDigit + ((highDigit - lowDigit) >> 1);
                scratch[count++] = (ushort)mid;
                return new Locator(scratch[..count]);
            }

            scratch[count++] = (ushort)lowDigit;
            if (highDigit > lowDigit)
                upperUnbounded = true;

            depth++;
            if (count == scratch.Length)
            {
                ushort[] grown = new ushort[scratch.Length * 2];
                scratch.CopyTo(grown);
                scratch = grown;
            }
        }
    }

    public int CompareTo(Locator other)
    {
        if (IsMax)
            return other.IsMax ? 0 : 1;
        if (other.IsMax)
            return -1;

        ReadOnlySpan<ushort> a = AsSpan();
        ReadOnlySpan<ushort> b = other.AsSpan();
        int min = Math.Min(a.Length, b.Length);
        for (int i = 0; i < min; i++)
        {
            int cmp = a[i].CompareTo(b[i]);
            if (cmp != 0)
                return cmp;
        }

        return a.Length.CompareTo(b.Length);
    }

    public bool Equals(Locator other) => CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is Locator other && Equals(other);

    public override int GetHashCode()
    {
        if (IsMax)
            return int.MaxValue;
        ReadOnlySpan<ushort> span = AsSpan();
        if (span.IsEmpty)
            return 0;

        var hc = new HashCode();
        for (int i = 0; i < span.Length; i++)
            hc.Add(span[i]);
        return hc.ToHashCode();
    }
}
