using System.Buffers;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text;
using CsCheck;
using Xunit;

namespace Noqaro.Text.Tests;

public sealed class TextAndCrdtInvariantTests
{
    private static readonly string[] SampleTokens =
    [
        "a", "bc", "def", "\n", "\t", " ", "中文", "🚀", "👨‍👩‍👧‍👦", "camelCase_id", "();\n    "
    ];

    private static readonly Gen<string> TokenGen =
        Gen.Int[0, SampleTokens.Length - 1].Select(static i => SampleTokens[i]);

    private static readonly Gen<string> MixedTextGen =
        TokenGen.Array[0, 25].Select(static parts => string.Concat(parts));

    [Fact]
    public void RollingHash_Homomorphism_MatchesConcatenatedComputation()
    {
        MixedTextGen.Select(MixedTextGen).Sample(pair =>
        {
            var (leftStr, rightStr) = pair;
            byte[] leftBytes = Encoding.UTF8.GetBytes(leftStr);
            byte[] rightBytes = Encoding.UTF8.GetBytes(rightStr);
            byte[] fullBytes = Encoding.UTF8.GetBytes(leftStr + rightStr);

            RollingHash hLeft = RollingHash.Compute(leftBytes);
            RollingHash hRight = RollingHash.Compute(rightBytes);
            RollingHash combined = RollingHash.Combine(in hLeft, in hRight);
            RollingHash direct = RollingHash.Compute(fullBytes);

            Assert.Equal(direct, combined);
        });
    }

    [Fact]
    public void Rope_RandomEditsSlicesAndMultiChunkSplits_MatchesStringOracleAndMaintainsBTreeInvariants()
    {
        var editGen = Gen.Int[0, 1000].Select(Gen.Int[0, 50], MixedTextGen);

        MixedTextGen.Select(editGen.Array[1, 40]).Sample(data =>
        {
            var (initial, edits) = data;
            string oracle = initial;
            Rope rope = Rope.FromChars(initial);
            rope.Tree.VerifyInvariants();

            foreach (var (rawStart, rawLen, ins) in edits)
            {
                var runeStarts = CollectScalarCharIndices(oracle);
                int sIdx = rawStart % runeStarts.Count;
                int eIdx = Math.Min(runeStarts.Count - 1, sIdx + (rawLen % Math.Max(1, runeStarts.Count - sIdx)));

                int charStart = runeStarts[sIdx];
                int charEnd = runeStarts[eIdx];

                ByteOffset bStart = rope.ToByteOffset(new Utf16Offset(charStart));
                ByteOffset bEnd = rope.ToByteOffset(new Utf16Offset(charEnd));

                rope = rope.Replace(new Interval<ByteOffset>(bStart, bEnd), Rope.FromChars(ins));
                oracle = string.Concat(oracle.AsSpan(0, charStart), ins, oracle.AsSpan(charEnd));

                rope.Tree.VerifyInvariants();
                Assert.Equal(oracle, rope.ToString());
                Assert.Equal(oracle.Length, rope.Utf16Length.Value);
                Assert.Equal(CountNewlines(oracle) + 1, rope.LineCount);
                Assert.Equal(MaxLineLengthUtf16(oracle), rope.MaxLineUtf16Length);

                Rope fresh = Rope.FromChars(oracle);
                Assert.Equal(fresh.Hash, rope.Hash);
                Assert.Equal(fresh, rope);
            }

            foreach (int charIdx in CollectScalarCharIndices(oracle))
            {
                var u16 = new Utf16Offset(charIdx);
                ByteOffset byteOff = rope.ToByteOffset(u16);
                Assert.Equal(u16, rope.ToUtf16Offset(byteOff));

                TextPosition pos = rope.ToPosition(byteOff);
                Assert.Equal(byteOff, rope.ToByteOffset(pos));

                Utf8Position u8Pos = rope.ToUtf8Position(byteOff);
                Assert.Equal(byteOff, rope.ToByteOffset(u8Pos));
            }
        });
    }

    [Fact]
    public void Rope_LargeMultiLeafDocument_MaintainsStrictHeightBalanceAndCrLfRoundTrip()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 3000; i++)
            sb.Append($"Line {i:D4}: αβγ 中文 🚀 value = {i * 17};\r\n");

        byte[] rawCrLf = Encoding.UTF8.GetBytes(sb.ToString());
        RopeDecodeResult decoded = Rope.Decode(rawCrLf);
        Assert.IsType<RopeDecoded>(decoded.Value);

        var valid = (RopeDecoded)decoded.Value;
        Assert.Equal(LineEnding.CrLf, valid.LineEnding);
        valid.Text.Tree.VerifyInvariants();
        Assert.True(valid.Text.Tree.Height >= 1);
        Assert.DoesNotContain('\r', valid.Text.ToString());

        var writer = new ArrayBufferWriter<byte>();
        valid.Text.WriteTo(writer, LineEnding.CrLf);
        Assert.Equal(rawCrLf, writer.WrittenSpan.ToArray());
    }

    [Fact]
    public void Rope_StreamingUtf8Search_MatchesStringOracleAcrossChunkBoundaries()
    {
        MixedTextGen.Array[2, 20].Select(TokenGen, Gen.Int[0, 500]).Sample(sample =>
        {
            var (segments, needle, startSeed) = sample;
            if (string.IsNullOrEmpty(needle))
                return;

            Rope rope = Rope.Empty;
            var sb = new StringBuilder();
            foreach (string seg in segments)
            {
                rope += Rope.FromChars(seg);
                sb.Append(seg);
            }

            string oracle = sb.ToString();
            var scalarStarts = CollectScalarCharIndices(oracle);
            int startChar = scalarStarts[startSeed % scalarStarts.Count];
            ByteOffset startByte = rope.ToByteOffset(new Utf16Offset(startChar));

            bool found = rope.TryFindNext(needle, startByte, wrapAround: true, out Interval<ByteOffset> match);
            int oracleHit = oracle.IndexOf(needle, startChar, StringComparison.Ordinal);
            if (oracleHit < 0 && startChar > 0)
                oracleHit = oracle.IndexOf(needle, 0, StringComparison.Ordinal);

            if (oracleHit < 0)
            {
                Assert.False(found);
            }
            else
            {
                Assert.True(found);
                Assert.Equal(oracleHit, rope.ToUtf16Offset(match.Start).Value);
                Assert.Equal(needle, rope.DecodeSlice(match));
            }

            byte[] needleUtf8 = Encoding.UTF8.GetBytes(needle);
            ImmutableArray<Interval<ByteOffset>> allHits = rope.FindAll(needleUtf8);
            var expectedStarts = new List<int>();
            int cursor = 0;
            while (cursor <= oracle.Length - needle.Length)
            {
                int idx = oracle.IndexOf(needle, cursor, StringComparison.Ordinal);
                if (idx < 0)
                    break;
                expectedStarts.Add(idx);
                cursor = idx + needle.Length;
            }

            Assert.Equal(expectedStarts.Count, allHits.Length);
            for (int i = 0; i < expectedStarts.Count; i++)
                Assert.Equal(expectedStarts[i], rope.ToUtf16Offset(allHits[i].Start).Value);
        });
    }

    [Fact]
    public void ChangeSet_SatisfiesFunctorialityAssociativityMinimalDiffAndInvolutiveInverseLaws()
    {
        var stepGen = Gen.Int[0, 500].Select(Gen.Int[0, 20], MixedTextGen);

        MixedTextGen.Select(stepGen, stepGen, stepGen).Sample(sample =>
        {
            var (initStr, s1, s2, s3) = sample;
            Rope r0 = Rope.FromChars(initStr);

            ChangeSet c1 = MakeRandomChangeSet(r0, s1);
            Rope r1 = r0.Apply(c1);

            ChangeSet c2 = MakeRandomChangeSet(r1, s2);
            Rope r2 = r1.Apply(c2);

            ChangeSet c3 = MakeRandomChangeSet(r2, s3);
            Rope r3 = r2.Apply(c3);

            ChangeSet c12 = c1.Compose(c2);
            Assert.Equal(r2, r0.Apply(c12));

            ChangeSet leftAssoc = c12.Compose(c3);
            ChangeSet rightAssoc = c1.Compose(c2.Compose(c3));
            Assert.Equal(leftAssoc, rightAssoc);
            Assert.Equal(r3, r0.Apply(leftAssoc));

            ChangeSet inv12 = c12.Invert();
            Assert.Equal(c12, inv12.Invert());
            Assert.Equal(r0, r2.Apply(inv12));

            ChangeSet minimal = ChangeSet.Minimal(r0, r3);
            Assert.Equal(r3, r0.Apply(minimal));
            Assert.Equal(r0, r3.Apply(minimal.Invert()));
        });
    }

    [Fact]
    public void MarkerTree_IncrementalMappingAndWindowQueries_MatchLinearOracle()
    {
        var spanGen = Gen.Int[0, 500].Select(Gen.Int[0, 40], Gen.Int[1, 100]);
        var editGen = Gen.Int[0, 500].Select(Gen.Int[0, 25], MixedTextGen);

        MixedTextGen.Select(spanGen.Array[1, 45], editGen, Gen.Bool).Sample(sample =>
        {
            var (initStr, rawMarkers, editSpec, dropEmpty) = sample;
            Rope r0 = Rope.FromChars(initStr);
            int maxLen = r0.ByteLength.Value;

            var entries = new List<MarkerEntry<int>>(rawMarkers.Length);
            foreach (var (sSeed, lenSeed, payload) in rawMarkers)
            {
                ByteOffset s = r0.SnapToScalarBoundary(new ByteOffset(maxLen == 0 ? 0 : sSeed % (maxLen + 1)), Affinity.Backward);
                ByteOffset e = r0.SnapToScalarBoundary(new ByteOffset(Math.Min(maxLen, s.Value + lenSeed)), Affinity.Backward);
                if (e < s)
                    e = s;
                entries.Add(new MarkerEntry<int>(new Interval<ByteOffset>(s, e), payload));
            }

            MarkerTree<int> tree = MarkerTree<int>.Build(CollectionsMarshal.AsSpan(entries), dropEmpty);

            ChangeSet delta = MakeRandomChangeSet(r0, editSpec);
            Rope r1 = r0.Apply(delta);
            MarkerTree<int> mappedTree = tree.Map(delta, r1);

            var oracle = new List<MarkerEntry<int>>();
            foreach (MarkerEntry<int> entry in tree.ToImmutableArray())
            {
                Interval<ByteOffset> m = delta.MapInterval(entry.Span);
                ByteOffset cs = r1.SnapToScalarBoundary(m.Start, Affinity.Backward);
                ByteOffset ce = r1.SnapToScalarBoundary(m.End, Affinity.Backward);
                var clamped = cs <= ce ? new Interval<ByteOffset>(cs, ce) : Interval<ByteOffset>.EmptyAt(cs);
                if (!dropEmpty || !clamped.IsEmpty)
                    oracle.Add(new MarkerEntry<int>(clamped, entry.Payload));
            }

            oracle.Sort(static (a, b) =>
            {
                int cmp = a.Span.Start.CompareTo(b.Span.Start);
                return cmp != 0 ? cmp : a.Span.End.CompareTo(b.Span.End);
            });

            ImmutableArray<MarkerEntry<int>> actualAll = mappedTree.ToImmutableArray();
            Assert.Equal(oracle.Count, actualAll.Length);

            int newLen = r1.ByteLength.Value;
            var queryWin = new Interval<ByteOffset>(
                new ByteOffset(newLen / 4),
                new ByteOffset(Math.Max(newLen / 4, (newLen * 3) / 4)));

            var queried = new List<MarkerEntry<int>>();
            foreach (MarkerEntry<int> item in mappedTree.QueryOverlapping(queryWin))
                queried.Add(item);

            var expectedOverlaps = oracle
                .Where(e => e.Span.IsEmpty ? queryWin.ContainsInclusive(e.Span.Start) : e.Span.Overlaps(queryWin))
                .ToList();
            Assert.Equal(expectedOverlaps.Count, queried.Count);
        });
    }

    [Fact]
    public void FugueCrdt_ConcurrentForwardAndBackwardTyping_NeverInterleaves()
    {
        var seed = CollaborativeBuffer.Create(new ReplicaId(1));
        var repA = seed;
        var repB = seed.Fork(new ReplicaId(2));

        var opsA = new List<CrdtOperation>();
        foreach (char ch in new[] { 'c', 'b', 'a' })
        {
            var cs = ChangeSet.Single(repA.Text.ByteLength, new Splice(ByteOffset.Zero, Rope.Empty, Rope.FromChars([ch])));
            var res = repA.Edit(cs);
            repA = res.Buffer;
            opsA.AddRange(res.BroadcastOperations);
        }

        var opsB = new List<CrdtOperation>();
        foreach (char ch in new[] { 'z', 'y', 'x' })
        {
            var cs = ChangeSet.Single(repB.Text.ByteLength, new Splice(ByteOffset.Zero, Rope.Empty, Rope.FromChars([ch])));
            var res = repB.Edit(cs);
            repB = res.Buffer;
            opsB.AddRange(res.BroadcastOperations);
        }

        Assert.Equal("abc", repA.Text.ToString());
        Assert.Equal("xyz", repB.Text.ToString());

        (repA, _) = repA.Integrate(CollectionsMarshal.AsSpan(opsB));
        (repB, _) = repB.Integrate(CollectionsMarshal.AsSpan(opsA));

        Assert.Equal(repA.Text.ToString(), repB.Text.ToString());
        string merged = repA.Text.ToString();
        Assert.True(merged is "abcxyz" or "xyzabc", $"Expected non-interleaved backward runs, but got '{merged}'.");
    }

    private closed record ReplicaAction
    {
        public sealed record Insert(int PosSeed, string Text) : ReplicaAction;
        public sealed record Delete(int PosSeed, int LenSeed) : ReplicaAction;
        public sealed record Undo : ReplicaAction;
        public sealed record Redo : ReplicaAction;
    }

    [Fact]
    public void FugueCrdt_MultiReplicaRandomEditsUndosAndOutOfOrderDelivery_ConvergesStrongly()
    {
        var actionGen = Gen.OneOf<ReplicaAction>(
            Gen.Int[0, 200].Select(TokenGen, static (p, t) => (ReplicaAction)new ReplicaAction.Insert(p, t)),
            Gen.Int[0, 200].Select(Gen.Int[1, 6], static (p, l) => (ReplicaAction)new ReplicaAction.Delete(p, l)),
            Gen.Const<ReplicaAction>(new ReplicaAction.Undo()),
            Gen.Const<ReplicaAction>(new ReplicaAction.Redo()));

        MixedTextGen.Select(
            actionGen.Array[1, 15],
            actionGen.Array[1, 15],
            actionGen.Array[1, 15],
            Gen.Int[0, 10000]).Sample(scenario =>
        {
            var (seedStr, acts1, acts2, acts3, shuffleSeed) = scenario;
            var r1 = CollaborativeBuffer.Create(new ReplicaId(1), Rope.FromChars(seedStr));
            var r2 = r1.Fork(new ReplicaId(2));
            var r3 = r1.Fork(new ReplicaId(3));

            var networkLog = new List<CrdtOperation>();

            r1 = RunLocalActions(r1, acts1, networkLog);
            r2 = RunLocalActions(r2, acts2, networkLog);

            var rng = new Random(shuffleSeed);
            if (networkLog.Count > 0)
            {
                int half = networkLog.Count / 2;
                (r3, _) = r3.Integrate(CollectionsMarshal.AsSpan(networkLog)[..half]);
            }

            r3 = RunLocalActions(r3, acts3, networkLog);

            CollaborativeBuffer[] replicas = [r1, r2, r3];
            for (int i = 0; i < replicas.Length; i++)
            {
                CrdtOperation[] shuffled = [.. networkLog, .. networkLog.Take(Math.Min(3, networkLog.Count))];
                Shuffle(rng, shuffled);

                Rope before = replicas[i].Text;
                var (afterBuf, netDelta) = replicas[i].Integrate(shuffled);

                Assert.Equal(afterBuf.Text, before.Apply(netDelta));
                Assert.Equal(0, afterBuf.PendingOperationCount);
                afterBuf.Fragments.VerifyInvariants();
                replicas[i] = afterBuf;
            }

            Assert.Equal(replicas[0].Text, replicas[1].Text);
            Assert.Equal(replicas[1].Text, replicas[2].Text);
        });
    }

    [Fact]
    public void FugueCrdt_SelectiveUndoAndSelectionRestoration_PreservesConcurrentPeerEditsAndAnchors()
    {
        var alice = CollaborativeBuffer.Create(new ReplicaId(1), Rope.FromChars("first\nsecond\nthird\n"));
        var bob = alice.Fork(new ReplicaId(2));

        var beforeSel = SelectionSet.Single(new SelectionRange(new ByteOffset(6), new ByteOffset(12)));
        var afterSel = SelectionSet.Caret(new ByteOffset(6 + "SECOND_EDITED".Length));
        var editCs = ChangeSet.Single(
            alice.Text.ByteLength,
            new Splice(new ByteOffset(6), alice.Text.Slice(beforeSel.Primary.Span), Rope.FromChars("SECOND_EDITED")));

        BufferEditResult aliceEdit = alice.EditWithSelections(editCs, beforeSel, afterSel);
        alice = aliceEdit.Buffer;

        (bob, _) = bob.Integrate(aliceEdit.BroadcastOperations.AsSpan());
        BufferEditResult bobOut = bob.Edit(
            ChangeSet.Single(bob.Text.ByteLength, new Splice(ByteOffset.Zero, Rope.Empty, Rope.FromChars("// header banner\n"))));

        (alice, _) = alice.Integrate(bobOut.BroadcastOperations.AsSpan());
        BufferEditResult undoOut = alice.Undo();
        alice = undoOut.Buffer;

        Assert.True(undoOut.HasRestoredSelections);
        Assert.Equal("// header banner\nfirst\nsecond\nthird\n", alice.Text.ToString());
        Assert.Equal("second", alice.Text.DecodeSlice(undoOut.RestoredSelections.Primary.Span));
    }

    [Fact]
    public void TextSegmentation_SubwordAndGraphemeStepping_HandlesCamelCaseEmojiAndMultiByte()
    {
        Rope text = Rope.FromChars("var HTMLParserId = \"中文🚀👨‍👩‍👧‍👦\";");
        ByteOffset htmlStart = new(text.ToString().IndexOf("HTMLParserId", StringComparison.Ordinal));
        ByteOffset sub1 = TextSegmentation.Step(text, htmlStart, StepDirection.Forward, TextUnit.Subword);
        ByteOffset sub2 = TextSegmentation.Step(text, sub1, StepDirection.Forward, TextUnit.Subword);
        ByteOffset sub3 = TextSegmentation.Step(text, sub2, StepDirection.Forward, TextUnit.Subword);

        Assert.Equal("HTML", text.DecodeSlice(new Interval<ByteOffset>(htmlStart, sub1)));
        Assert.Equal("Parser", text.DecodeSlice(new Interval<ByteOffset>(sub1, sub2)));
        Assert.Equal("Id", text.DecodeSlice(new Interval<ByteOffset>(sub2, sub3)));

        // Forward and backward grapheme cluster traversal visits identical boundaries
        var forwardStops = new List<ByteOffset> { ByteOffset.Zero };
        ByteOffset cur = ByteOffset.Zero;
        while (cur < text.ByteLength)
        {
            cur = text.NextGraphemeBoundary(cur);
            forwardStops.Add(cur);
        }

        var backwardStops = new List<ByteOffset> { text.ByteLength };
        cur = text.ByteLength;
        while (cur > ByteOffset.Zero)
        {
            cur = text.PreviousGraphemeBoundary(cur);
            backwardStops.Add(cur);
        }
        backwardStops.Reverse();

        Assert.Equal(forwardStops, backwardStops);
    }

    [Fact]
    public void CollectWrapCandidateLines_SumTreePruning_NeverMissesExceedingLines_AndPreservesHeadAffinity()
    {
        var sb = new StringBuilder(200_000);
        for (int i = 0; i < 10_000; i++)
        {
            if (i == 1337 || i == 8421)
                sb.Append('a', 140).Append('\n');
            else
                sb.Append("short line ").Append(i).Append('\n');
        }

        Rope largeRope = Rope.FromChars(sb.ToString());
        var sparseCandidates = new SortedSet<int>();
        largeRope.CollectWrapCandidateLines(maxColumns: 80, tabSize: 4, sparseCandidates);
        Assert.Equal([1337, 8421], sparseCandidates);

        MixedTextGen.Array[1, 12].Select(Gen.Int[8, 40], Gen.Int[2, 8]).Sample(tuple =>
        {
            var (segments, maxCols, tabSize) = tuple;
            Rope rope = Rope.Empty;
            foreach (string seg in segments)
                rope += Rope.FromChars(seg);

            var candidates = new HashSet<int>();
            rope.CollectWrapCandidateLines(maxCols, tabSize, candidates);

            for (int line = 0; line < rope.LineCount; line++)
            {
                string rawLine = rope.SliceLine(line).ToString();
                int cols = 0;
                foreach (Rune rune in rawLine.EnumerateRunes())
                    cols += rune.Value == '\t' ? tabSize - (cols % tabSize) : (rune.Value < 0x80 ? 1 : 2);

                if (cols > maxCols)
                    Assert.Contains(line, candidates);
            }
        });

        var buffer = CollaborativeBuffer.Create(new ReplicaId(1), Rope.FromChars("0123456789abcdef"));
        var sel = SelectionSet.Caret(new ByteOffset(8), goalColumn: 8, headAffinity: Affinity.Backward);
        var anchored = sel.CaptureAnchors(buffer);
        SelectionSet resolved = SelectionSet.ResolveAnchors(buffer, anchored, primaryIndex: 0);
        Assert.Equal(Affinity.Backward, resolved.Primary.HeadAffinity);
        Assert.Equal(8, resolved.Primary.GoalColumn);
    }

    [Fact]
    public void TextDiff_PatienceAnchors_IntraHunkWords_AndHunkRevertAcceptRoundTrip()
    {
        Rope orig = Rope.FromChars("int Alpha()\n{\n    return 1;\n}\n");
        Rope mod = Rope.FromChars("int Alpha()\n{\n    return 2;\n}\n\nint Beta()\n{\n    return 3;\n}\n");

        TextDiffResult diff = TextDiff.Compute(orig, mod);
        Assert.False(diff.IsIdentical);
        Assert.Contains(diff.Hunks, static h => h.Kind == DiffHunkKind.Modification && !h.OriginalWordChanges.IsEmpty && !h.ModifiedWordChanges.IsEmpty);
        Assert.Contains(diff.Hunks, static h => h.Kind == DiffHunkKind.Insertion);

        string[] sampleLines = ["alpha", "beta = 1;", "{", "}", "    return x + 1;", "    return x + 2;", "", "中文🚀"];
        var lineGen = Gen.Int[0, sampleLines.Length - 1].Select(i => sampleLines[i]);
        var docGen = lineGen.Array[0, 14].Select(static lines => string.Join('\n', lines));

        docGen.Select(docGen).Sample(pair =>
        {
            Rope a = Rope.FromChars(pair.Item1);
            Rope b = Rope.FromChars(pair.Item2);
            TextDiffResult d = TextDiff.Compute(a, b);

            if (a == b)
                Assert.True(d.IsIdentical);

            Rope reverted = b;
            for (int i = d.Hunks.Length - 1; i >= 0; i--)
            {
                ChangeSet cs = TextDiff.CreateRevertHunkChangeSet(a, reverted, d.Hunks[i]);
                reverted = reverted.Apply(cs);
            }
            Assert.Equal(a.ToString(), reverted.ToString());

            Rope accepted = a;
            for (int i = d.Hunks.Length - 1; i >= 0; i--)
            {
                ChangeSet cs = TextDiff.CreateAcceptHunkChangeSet(accepted, b, d.Hunks[i]);
                accepted = accepted.Apply(cs);
            }
            Assert.Equal(b.ToString(), accepted.ToString());
        });
    }

    private static CollaborativeBuffer RunLocalActions(
        CollaborativeBuffer buffer,
        ReplicaAction[] actions,
        List<CrdtOperation> networkLog)
    {
        CollaborativeBuffer cur = buffer;
        foreach (ReplicaAction act in actions)
        {
            switch (act)
            {
                case ReplicaAction.Insert(var posSeed, var text):
                {
                    var starts = CollectScalarCharIndices(cur.Text.ToString());
                    int charIdx = starts[posSeed % starts.Count];
                    ByteOffset at = cur.Text.ToByteOffset(new Utf16Offset(charIdx));
                    var cs = ChangeSet.Single(cur.Text.ByteLength, new Splice(at, Rope.Empty, Rope.FromChars(text)));
                    BufferEditResult res = cur.Edit(cs);
                    cur = res.Buffer;
                    networkLog.AddRange(res.BroadcastOperations);
                    break;
                }
                case ReplicaAction.Delete(var posSeed, var lenSeed):
                {
                    string s = cur.Text.ToString();
                    if (s.Length == 0)
                        break;
                    var starts = CollectScalarCharIndices(s);
                    int sIdx = posSeed % (starts.Count - 1);
                    int eIdx = Math.Min(starts.Count - 1, sIdx + lenSeed);
                    ByteOffset bStart = cur.Text.ToByteOffset(new Utf16Offset(starts[sIdx]));
                    ByteOffset bEnd = cur.Text.ToByteOffset(new Utf16Offset(starts[eIdx]));
                    if (bStart < bEnd)
                    {
                        var span = new Interval<ByteOffset>(bStart, bEnd);
                        var cs = ChangeSet.Single(cur.Text.ByteLength, new Splice(bStart, cur.Text.Slice(span), Rope.Empty));
                        BufferEditResult res = cur.Edit(cs);
                        cur = res.Buffer;
                        networkLog.AddRange(res.BroadcastOperations);
                    }
                    break;
                }
                case ReplicaAction.Undo:
                {
                    BufferEditResult res = cur.Undo();
                    cur = res.Buffer;
                    networkLog.AddRange(res.BroadcastOperations);
                    break;
                }
                case ReplicaAction.Redo:
                {
                    BufferEditResult res = cur.Redo();
                    cur = res.Buffer;
                    networkLog.AddRange(res.BroadcastOperations);
                    break;
                }
            }
        }

        return cur;
    }

    private static ChangeSet MakeRandomChangeSet(Rope source, (int RawStart, int RawLen, string Ins) spec)
    {
        string s = source.ToString();
        var starts = CollectScalarCharIndices(s);
        int sIdx = spec.RawStart % starts.Count;
        int eIdx = Math.Min(starts.Count - 1, sIdx + (spec.RawLen % Math.Max(1, starts.Count - sIdx)));

        ByteOffset bStart = source.ToByteOffset(new Utf16Offset(starts[sIdx]));
        ByteOffset bEnd = source.ToByteOffset(new Utf16Offset(starts[eIdx]));
        var span = new Interval<ByteOffset>(bStart, bEnd);
        return ChangeSet.Single(source.ByteLength, new Splice(bStart, source.Slice(span), Rope.FromChars(spec.Ins)));
    }

    private static List<int> CollectScalarCharIndices(string s)
    {
        var indices = new List<int>(s.Length + 1);
        int i = 0;
        while (i < s.Length)
        {
            indices.Add(i);
            i += char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
        }
        indices.Add(s.Length);
        return indices;
    }

    private static int CountNewlines(string s)
    {
        int count = 0;
        foreach (char c in s)
        {
            if (c == '\n')
                count++;
        }
        return count;
    }

    private static int MaxLineLengthUtf16(string s)
    {
        int max = 0;
        int cur = 0;
        foreach (char c in s)
        {
            if (c == '\n')
            {
                if (cur > max)
                    max = cur;
                cur = 0;
            }
            else
            {
                cur++;
            }
        }
        return Math.Max(max, cur);
    }

    private static void Shuffle<T>(Random rng, Span<T> values)
    {
        for (int i = values.Length - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (values[i], values[j]) = (values[j], values[i]);
        }
    }
}
