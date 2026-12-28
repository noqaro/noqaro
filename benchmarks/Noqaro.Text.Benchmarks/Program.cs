using System.Text;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using Noqaro.Text;

BenchmarkSwitcher.FromAssembly(typeof(RopeAndCrdtBenchmarks).Assembly).Run(args);

[MemoryDiagnoser]
public class RopeAndCrdtBenchmarks
{
    private byte[] _utf8Document = null!;
    private Rope _largeRope = null!;

    [GlobalSetup]
    public void Setup()
    {
        var sb = new StringBuilder(4 * 1024 * 1024);
        for (int i = 0; i < 60_000; i++)
        {
            sb.Append($"public sealed record Item_{i:D5}(int Id, string Label, double Score); // 中文注释 {i}\n");
        }

        _utf8Document = Encoding.UTF8.GetBytes(sb.ToString());
        _largeRope = Rope.FromUtf8(_utf8Document);
    }

    [Benchmark]
    public Rope DecodeMultiMegabyteUtf8() =>
        Rope.FromUtf8(_utf8Document);

    [Benchmark]
    public Rope Sequential1000SingleCharEditsInLargeRope()
    {
        Rope current = _largeRope;
        Rope ch = Rope.FromChars("x");
        ByteOffset mid = current.SnapToScalarBoundary(new ByteOffset(current.ByteLength.Value / 2), Affinity.Backward);

        for (int i = 0; i < 1_000; i++)
        {
            current = current.Replace(Interval<ByteOffset>.EmptyAt(mid + i), ch);
        }

        return current;
    }

    [Benchmark]
    public TextPosition CoordinateLookup1000RandomLines()
    {
        TextPosition acc = TextPosition.Zero;
        int totalLines = _largeRope.LineCount;
        for (int i = 0; i < 1_000; i++)
        {
            int line = (i * 59) % totalLines;
            ByteOffset off = _largeRope.ToByteOffset(new TextPosition(line, 12));
            acc = _largeRope.ToPosition(off);
        }

        return acc;
    }

    [Benchmark]
    public int StreamingSearchAcrossMultiMegabyteRope() =>
        _largeRope.FindAll("Item_599"u8).Length;

    [Benchmark]
    public CollaborativeBuffer TwoReplicaConcurrentMerge200Ops()
    {
        var r1 = CollaborativeBuffer.Create(new ReplicaId(1), Rope.FromChars("seed\n"));
        var r2 = r1.Fork(new ReplicaId(2));
        Rope token = Rope.FromChars("a");

        var ops1 = new List<CrdtOperation>(100);
        var ops2 = new List<CrdtOperation>(100);

        for (int i = 0; i < 100; i++)
        {
            var res1 = r1.Edit(ChangeSet.Single(r1.Text.ByteLength, new Splice(r1.Text.ByteLength, Rope.Empty, token)));
            r1 = res1.Buffer;
            ops1.AddRange(res1.BroadcastOperations);

            var res2 = r2.Edit(ChangeSet.Single(r2.Text.ByteLength, new Splice(ByteOffset.Zero, Rope.Empty, token)));
            r2 = res2.Buffer;
            ops2.AddRange(res2.BroadcastOperations);
        }

        (r1, _) = r1.Integrate(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(ops2));
        (r2, _) = r2.Integrate(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(ops1));
        return r1;
    }
}
