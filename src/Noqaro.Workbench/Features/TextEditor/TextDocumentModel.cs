using System.Collections.Concurrent;
using System.Collections.Immutable;
using Generator.Equals;
using Noqaro.Controls.Editor;
using Noqaro.Extensibility;
using Noqaro.Text;
using Noqaro.Text.IO;
using R3;
using Zio;

namespace Noqaro.Workbench.Features.TextEditor;

public readonly record struct TextIndentationMode(bool InsertSpaces, int TabSize);

public sealed class TextEncodingPreferenceStore
{
    private readonly ConcurrentDictionary<string, (string EncodingName, bool HasBom)> _overrides = new(StringComparer.Ordinal);

    public void SetPreferredEncoding(ResourceUri resource, string encodingName, bool hasBom)
    {
        if (resource.IsInitialized && resource.Scheme != ResourceScheme.Untitled)
            _overrides[NormalizeKey(resource)] = (encodingName, hasBom);
    }

    public bool TryGetPreferredEncoding(ResourceUri resource, out (string EncodingName, bool HasBom) preference)
    {
        if (resource.IsInitialized && resource.Scheme != ResourceScheme.Untitled)
            return _overrides.TryGetValue(NormalizeKey(resource), out preference);

        preference = default;
        return false;
    }

    public void ClearPreferredEncoding(ResourceUri resource)
    {
        if (resource.IsInitialized)
            _overrides.TryRemove(NormalizeKey(resource), out _);
    }

    private static string NormalizeKey(ResourceUri resource) =>
        $"{resource.Scheme.Value}:{resource.Path.FullName}";
}

public sealed record LfLineEnding
{
    public static LfLineEnding Instance { get; } = new();
}

public sealed record CrLfLineEnding
{
    public static CrLfLineEnding Instance { get; } = new();
}

public sealed record MixedLineEnding(LineEnding Dominant);

public union TextLineEndingMode(LfLineEnding, CrLfLineEnding, MixedLineEnding) : IEquatable<TextLineEndingMode>
{
    public LineEnding EffectiveLineEnding => Value switch
    {
        LfLineEnding => LineEnding.Lf,
        CrLfLineEnding => LineEnding.CrLf,
        MixedLineEnding(var dominant) => dominant,
        _ => LineEnding.Lf
    };

    public bool IsMixed => Value is MixedLineEnding;

    public string DisplayLabel => Value switch
    {
        LfLineEnding => "LF",
        CrLfLineEnding => "CRLF",
        MixedLineEnding(LineEnding.CrLf) => "Mixed (CRLF)",
        MixedLineEnding => "Mixed (LF)",
        _ => "LF"
    };

    internal static TextLineEndingMode FromDecoded(LineEnding dominant, bool isMixed) =>
        isMixed
            ? new MixedLineEnding(dominant)
            : dominant == LineEnding.CrLf
                ? CrLfLineEnding.Instance
                : LfLineEnding.Instance;

    public bool Equals(TextLineEndingMode other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is TextLineEndingMode other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(TextLineEndingMode left, TextLineEndingMode right) => left.Equals(right);
    public static bool operator !=(TextLineEndingMode left, TextLineEndingMode right) => !left.Equals(right);
}

/// <summary>
/// Immutable UTF-8 <see cref="Rope"/> text snapshot normalized to LF (<c>\n</c>) in memory while preserving
/// original encoding, BOM, and line-ending metadata for lossless persistence.
/// </summary>
[Equatable]
public sealed partial record TextDocumentContent(
    Rope Text,
    string EncodingName,
    bool HasBom,
    TextLineEndingMode LineEnding)
{
    public Rope ToRope() => Text;

    public string GetJoinedText() => Text.ToString();
}

public sealed record TextRangeReplacement(int StartByte, int DeleteByteLength, string InsertText);

public sealed class TextDocumentFormat(TextEncodingPreferenceStore? encodingPreferences = null)
    : IDocumentFormat<TextDocumentContent>
{
    public Task<DocumentReadResult<TextDocumentContent>> ReadAsync(
        ResourceUri resource,
        Stream input,
        CancellationToken cancellationToken = default)
    {
        string? forcedEncoding = null;
        bool? forcedBom = null;
        if (encodingPreferences is not null &&
            encodingPreferences.TryGetPreferredEncoding(resource, out var preferred))
        {
            forcedEncoding = preferred.EncodingName;
            forcedBom = preferred.HasBom;
        }

        return ReadWithEncodingAsync(input, forcedEncoding, forcedBom, cancellationToken);
    }

    internal static async Task<DocumentReadResult<TextDocumentContent>> ReadWithEncodingAsync(
        Stream content,
        string? forcedEncodingName,
        bool? forcedHasBom,
        CancellationToken cancellationToken = default)
    {
        var decoded = await TextFileCodec.DecodeAsync(content, forcedEncodingName, forcedHasBom, cancellationToken).ConfigureAwait(false);
        return decoded.Value switch
        {
            DecodedTextDocument text => new DocumentRead<TextDocumentContent>(
                new TextDocumentContent(
                    text.Text,
                    text.EncodingName,
                    text.HasBom,
                    TextLineEndingMode.FromDecoded(text.DominantLineEnding, text.IsMixedLineEnding))),
            _ => new DocumentReadRejected(
                new DocumentContentRejection(
                    DocumentContentRejectionKind.UnsupportedContent,
                    "Binary content is not supported by the text editor."))
        };
    }

    public async Task WriteAsync(
        TextDocumentContent content,
        ResourceUri destination,
        Stream output,
        CancellationToken cancellationToken = default)
    {
        await TextFileCodec.EncodeAsync(
            content.Text,
            content.EncodingName,
            content.HasBom,
            content.LineEnding.EffectiveLineEnding,
            output,
            cancellationToken).ConfigureAwait(false);
        encodingPreferences?.SetPreferredEncoding(destination, content.EncodingName, content.HasBom);
    }
}

internal readonly record struct TextMetadataSnapshot(
    string EncodingName,
    bool HasBom,
    TextLineEndingMode LineEnding);

internal sealed record BufferHistoryStep(
    OperationId UndoGroup,
    Guid? OriginSessionId,
    ContentVersion VersionBefore,
    ContentVersion VersionAfter,
    TextMetadataSnapshot? MetadataBefore = null,
    TextMetadataSnapshot? MetadataAfter = null);

internal sealed record MetadataHistoryStep(
    ContentVersion VersionBefore,
    ContentVersion VersionAfter,
    TextMetadataSnapshot Before,
    TextMetadataSnapshot After);

internal union TextHistoryStep(BufferHistoryStep, MetadataHistoryStep);

public sealed class TextDocument :
    IDocument<TextDocumentContent>,
    ICreatableDocument<TextDocumentContent>,
    IReloadableDocument<TextDocumentContent>
{
    public static readonly DocumentModelId Id = new("noqaro.workbench/text");
    private const int MaxHistoryEntries = 512;

    private readonly IDocumentContext<TextDocumentContent> _context;
    private readonly ReplicaId _replicaId;
    private readonly ReactiveProperty<ContentVersion> _version;
    private readonly ReactiveProperty<bool> _canUndo = new(false);
    private readonly ReactiveProperty<bool> _canRedo = new(false);
    private readonly ReactiveProperty<string> _encodingName;
    private readonly ReactiveProperty<bool> _hasBom;
    private readonly ReactiveProperty<TextLineEndingMode> _lineEnding;
    private readonly ReactiveProperty<TextIndentationMode> _indentation;
    private readonly LinkedList<TextHistoryStep> _undoStack = new();
    private readonly Stack<TextHistoryStep> _redoStack = new();
    private readonly CompositeDisposable _subscriptions = new();

    private (string Key, OperationId Group)? _programmaticCoalesce;
    private (TextMetadataSnapshot Before, TextMetadataSnapshot After)? _stagedMetadataAttachment;
    private int _disposed;

    public static TextDocumentContent CreateInitialContent(ResourceUri resource) =>
        new(
            Rope.Empty,
            EncodingName: "utf-8",
            HasBom: false,
            LineEnding: LfLineEnding.Instance);

    public TextDocument(
        IDocumentContext<TextDocumentContent> context,
        ISettings? settings = null)
    {
        _context = context;
        var initial = context.InitialContent;

        bool defaultInsertSpaces = settings is not null ? settings.Get(TextEditorSettings.InsertSpaces) : true;
        int defaultTabSize = settings is not null ? settings.Get(TextEditorSettings.TabSize) : 4;
        var (insertSpaces, tabSize) = DetectIndentation(initial.Text, defaultInsertSpaces, defaultTabSize);

        _replicaId = new ReplicaId((ulong)Random.Shared.NextInt64(1, long.MaxValue));
        EditorDocument = EditorDocument.Create(_replicaId, initial.Text, initial.LineEnding.EffectiveLineEnding);

        _version = new ReactiveProperty<ContentVersion>(ContentVersion.Next());
        _encodingName = new ReactiveProperty<string>(initial.EncodingName);
        _hasBom = new ReactiveProperty<bool>(initial.HasBom);
        _lineEnding = new ReactiveProperty<TextLineEndingMode>(initial.LineEnding);
        _indentation = new ReactiveProperty<TextIndentationMode>(new TextIndentationMode(insertSpaces, tabSize));

        _subscriptions.Add(EditorDocument.Transitions.Subscribe(OnDocumentTransition));
    }

    public DocumentId DocumentId => _context.Id;
    public ReadOnlyReactiveProperty<ResourceUri> Resource => _context.Resource;
    public ReadOnlyReactiveProperty<bool> IsReadOnly => _context.IsReadOnly;
    public ReadOnlyReactiveProperty<ContentVersion> Version => _version;
    public ReadOnlyReactiveProperty<bool> CanUndo => _canUndo;
    public ReadOnlyReactiveProperty<bool> CanRedo => _canRedo;
    public ReadOnlyReactiveProperty<string> EncodingName => _encodingName;
    public ReadOnlyReactiveProperty<bool> HasBom => _hasBom;
    public ReadOnlyReactiveProperty<TextLineEndingMode> LineEnding => _lineEnding;
    public ReadOnlyReactiveProperty<TextIndentationMode> Indentation => _indentation;

    public EditorDocument EditorDocument { get; }
    public Rope CurrentText => EditorDocument.Current.Text;
    public string GetText() => CurrentText.ToString();

    public EditorSession AttachViewport() => new(EditorDocument, ownsDocument: false);

    public void BreakUndoCoalescing()
    {
        _programmaticCoalesce = null;
        EditorDocument.BreakUndoCoalescing();
    }

    public void ApplyChange(ChangeSet changes, string? coalesceKey = null)
    {
        if (Volatile.Read(ref _disposed) != 0 || changes.IsIdentity)
            return;

        if (changes.SourceLength != CurrentText.ByteLength)
            return;

        OperationId? coalesceGroup = null;
        if (!string.IsNullOrEmpty(coalesceKey) &&
            _programmaticCoalesce is { } active &&
            string.Equals(active.Key, coalesceKey, StringComparison.Ordinal) &&
            _undoStack.Last?.Value.Value is BufferHistoryStep top &&
            top.UndoGroup == active.Group)
        {
            coalesceGroup = active.Group;
        }

        var tr = coalesceGroup is { } group
            ? EditorDocument.Edit(changes, group)
            : EditorDocument.Edit(changes);
        _programmaticCoalesce = !string.IsNullOrEmpty(coalesceKey) && tr.HasUndoGroup
            ? (coalesceKey, tr.CommittedUndoGroup)
            : null;
    }

    public void ReplaceRanges(ImmutableArray<TextRangeReplacement> ranges, string? coalesceKey = null)
    {
        if (Volatile.Read(ref _disposed) != 0 || ranges.IsDefaultOrEmpty)
            return;

        var rope = CurrentText;
        var delta = 0;
        foreach (var r in ranges)
        {
            var totalLen = rope.ByteLength.Value;
            var start = Math.Clamp(r.StartByte + delta, 0, totalLen);
            var deleteLen = Math.Clamp(r.DeleteByteLength, 0, totalLen - start);
            var inserted = string.IsNullOrEmpty(r.InsertText)
                ? Rope.Empty
                : Rope.FromChars(TextFileCodec.NormalizeNewlines(r.InsertText).AsSpan());
            rope = rope.Replace(
                new Interval<ByteOffset>(new ByteOffset(start), new ByteOffset(start + deleteLen)),
                inserted);
            delta += inserted.ByteLength.Value - deleteLen;
        }

        var changeSet = ComputeMinimalChangeSet(CurrentText, rope);
        ApplyChange(changeSet, coalesceKey);
    }

    public void ReplaceAll(
        string text,
        string? encodingName = null,
        bool? hasBom = null,
        TextLineEndingMode? lineEnding = null) =>
        ReplaceAll(
            string.IsNullOrEmpty(text) ? Rope.Empty : Rope.FromChars(TextFileCodec.NormalizeNewlines(text)),
            encodingName,
            hasBom,
            lineEnding);

    public void ReplaceAll(
        Rope text,
        string? encodingName = null,
        bool? hasBom = null,
        TextLineEndingMode? lineEnding = null)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        var beforeMeta = CaptureMetadata();
        var afterMeta = new TextMetadataSnapshot(
            encodingName ?? beforeMeta.EncodingName,
            hasBom ?? beforeMeta.HasBom,
            lineEnding ?? beforeMeta.LineEnding);
        var changeSet = ComputeMinimalChangeSet(CurrentText, text);
        bool metadataChanged = beforeMeta != afterMeta;

        if (changeSet.IsIdentity && !metadataChanged)
            return;

        BreakUndoCoalescing();

        if (changeSet.IsIdentity)
        {
            RecordMetadataStep(beforeMeta, afterMeta);
            return;
        }

        if (metadataChanged)
        {
            _stagedMetadataAttachment = (beforeMeta, afterMeta);
            ApplyMetadata(afterMeta);
        }

        try
        {
            EditorDocument.Edit(changeSet);
        }
        finally
        {
            _stagedMetadataAttachment = null;
        }
    }

    public void SetLineEnding(TextLineEndingMode lineEnding)
    {
        if (Volatile.Read(ref _disposed) != 0 || _lineEnding.Value == lineEnding)
            return;

        BreakUndoCoalescing();
        var before = CaptureMetadata();
        var after = before with { LineEnding = lineEnding };
        RecordMetadataStep(before, after);
    }

    public void SetEncoding(string encodingName, bool hasBom)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(encodingName);
        if (Volatile.Read(ref _disposed) != 0)
            return;

        if (string.Equals(_encodingName.Value, encodingName, StringComparison.Ordinal) && _hasBom.Value == hasBom)
            return;

        BreakUndoCoalescing();
        var before = CaptureMetadata();
        var after = new TextMetadataSnapshot(encodingName, hasBom, before.LineEnding);
        RecordMetadataStep(before, after);
    }

    public void SetIndentation(bool insertSpaces, int tabSize)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        var clamped = new TextIndentationMode(insertSpaces, Math.Clamp(tabSize, 1, 16));
        if (_indentation.Value != clamped)
            _indentation.Value = clamped;
    }

    public void Undo()
    {
        if (Volatile.Read(ref _disposed) != 0 || _undoStack.Last is not { Value: var step })
            return;

        _undoStack.RemoveLast();
        BreakUndoCoalescing();

        switch (step.Value)
        {
            case BufferHistoryStep bt:
                MutationOrigin undoOrigin = bt.OriginSessionId is { } usid ? new EditorSessionOrigin(usid) : MutationOrigin.External;
                EditorDocument.Undo(undoOrigin);
                if (bt.MetadataBefore is { } metaBefore)
                    ApplyMetadata(metaBefore);
                _redoStack.Push(bt);
                _version.Value = bt.VersionBefore;
                break;

            case MetadataHistoryStep m:
                ApplyMetadata(m.Before);
                _redoStack.Push(m);
                _version.Value = m.VersionBefore;
                break;
        }

        UpdateHistoryCapabilities();
    }

    public void Redo()
    {
        if (Volatile.Read(ref _disposed) != 0 || !_redoStack.TryPop(out var step))
            return;

        BreakUndoCoalescing();

        switch (step.Value)
        {
            case BufferHistoryStep bt:
                MutationOrigin redoOrigin = bt.OriginSessionId is { } rsid ? new EditorSessionOrigin(rsid) : MutationOrigin.External;
                EditorDocument.Redo(redoOrigin);
                if (bt.MetadataAfter is { } metaAfter)
                    ApplyMetadata(metaAfter);
                PushUndoStep(bt);
                _version.Value = bt.VersionAfter;
                break;

            case MetadataHistoryStep m:
                ApplyMetadata(m.After);
                PushUndoStep(m);
                _version.Value = m.VersionAfter;
                break;
        }

        UpdateHistoryCapabilities();
    }

    TextDocumentContent IDocument<TextDocumentContent>.ExportContent()
    {
        BreakUndoCoalescing();
        return new TextDocumentContent(
            CurrentText,
            _encodingName.Value,
            _hasBom.Value,
            _lineEnding.Value);
    }

    void IReloadableDocument<TextDocumentContent>.Reload(TextDocumentContent content)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        _undoStack.Clear();
        _redoStack.Clear();
        _programmaticCoalesce = null;
        UpdateHistoryCapabilities();

        var delta = ComputeMinimalChangeSet(CurrentText, content.Text);
        var freshBuffer = CollaborativeBuffer.Create(_replicaId, content.Text, content.LineEnding.EffectiveLineEnding);
        EditorDocument.Reset(freshBuffer, delta);

        _encodingName.Value = content.EncodingName;
        _hasBom.Value = content.HasBom;
        _lineEnding.Value = content.LineEnding;
        _version.Value = ContentVersion.Next();
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return ValueTask.CompletedTask;

        _subscriptions.Dispose();
        EditorDocument.Dispose();
        _indentation.Dispose();
        _lineEnding.Dispose();
        _hasBom.Dispose();
        _encodingName.Dispose();
        _canUndo.Dispose();
        _canRedo.Dispose();
        _version.Dispose();
        return ValueTask.CompletedTask;
    }

    private void OnDocumentTransition(DocumentTransition transition)
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            transition.IsHistoryNavigation ||
            (transition.VisibleChanges.IsIdentity && transition.BroadcastOperations.IsEmpty))
        {
            return;
        }

        Guid? originSessionId = transition.Origin.Value is EditorSessionOrigin(var sid) ? sid : null;
        var nextVersion = ContentVersion.Next();
        if (transition.HasUndoGroup)
        {
            OperationId undoGroup = transition.CommittedUndoGroup;
            if (_undoStack.Last is { Value.Value: BufferHistoryStep existing } lastNode &&
                existing.UndoGroup == undoGroup)
            {
                lastNode.Value = existing with { VersionAfter = nextVersion };
            }
            else
            {
                var attached = _stagedMetadataAttachment;
                PushUndoStep(new BufferHistoryStep(
                    undoGroup,
                    originSessionId,
                    VersionBefore: _version.Value,
                    VersionAfter: nextVersion,
                    MetadataBefore: attached?.Before,
                    MetadataAfter: attached?.After));
            }
        }
        else
        {
            _programmaticCoalesce = null;
        }

        if (originSessionId is not null)
            _programmaticCoalesce = null;

        _redoStack.Clear();
        UpdateHistoryCapabilities();
        _version.Value = nextVersion;
    }

    private TextMetadataSnapshot CaptureMetadata() =>
        new(_encodingName.Value, _hasBom.Value, _lineEnding.Value);

    private void ApplyMetadata(TextMetadataSnapshot snapshot)
    {
        _encodingName.Value = snapshot.EncodingName;
        _hasBom.Value = snapshot.HasBom;
        _lineEnding.Value = snapshot.LineEnding;
    }

    private void RecordMetadataStep(TextMetadataSnapshot before, TextMetadataSnapshot after)
    {
        var nextVersion = ContentVersion.Next();
        PushUndoStep(new MetadataHistoryStep(_version.Value, nextVersion, before, after));
        _redoStack.Clear();
        ApplyMetadata(after);
        UpdateHistoryCapabilities();
        _version.Value = nextVersion;
    }

    private void PushUndoStep(TextHistoryStep step)
    {
        _undoStack.AddLast(step);
        while (_undoStack.Count > MaxHistoryEntries)
            _undoStack.RemoveFirst();
    }

    private void UpdateHistoryCapabilities()
    {
        _canUndo.Value = _undoStack.Count > 0;
        _canRedo.Value = _redoStack.Count > 0;
    }

    public static ChangeSet ComputeMinimalChangeSet(Rope current, Rope target) =>
        ChangeSet.Minimal(current, target);

    public static (bool InsertSpaces, int TabSize) DetectIndentation(
        Rope text,
        bool fallbackInsertSpaces,
        int fallbackTabSize) =>
        Rope.DetectIndentation(text, fallbackInsertSpaces, fallbackTabSize);
}
