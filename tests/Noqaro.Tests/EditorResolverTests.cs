using System.Collections.Immutable;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Workbench.Documents;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Workspace;
using R3;
using Xunit;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Tests;

public sealed class EditorResolverTests
{
    private static readonly Setting<ImmutableArray<EditorAssociationRule>> RulesSetting =
        new(HostContract.WorkbenchOwner, "document.associations", []);

    [Fact]
    public async Task TwoExtensionsClaimingSamePattern_CoexistAndTieUntilUserOverrides()
    {
        var extA = new ExtensionId("acme.markdown");
        var extB = new ExtensionId("beta.mindmap");
        var modelA = new DocumentModelId("acme.markdown/md");
        var modelB = new DocumentModelId("beta.mindmap/md");
        var editorA = new EditorId("acme.markdown/preview");
        var editorB = new EditorId("beta.mindmap/canvas");

        var registry = new ContributionRegistry();
        registry.MountAll([
            CreateEditorSet(extA, modelA, editorA, "markdown-preview", "acme-markdown", ["*.md"]),
            CreateEditorSet(extB, modelB, editorB, "mindmap-canvas", "beta-mindmap", ["*.md"])
        ]);

        var settings = new InMemorySettings();
        var associations = new EditorAssociations(settings, RulesSetting);
        var resolver = new EditorResolver(registry, associations, new WorkspaceAccessPolicy());

        // Tie at equal specificity -> RequiresSelection(AmbiguousPatterns)
        var tied = Assert.IsType<ResourceResolution.RequiresSelection>(
            resolver.Resolve(ResourceUri.File("/notes/README.md")));
        var reason = Assert.IsType<ResourceResolutionReason.AmbiguousPatterns>(tied.Reason);
        Assert.Equal(2, reason.TiedEditors.Length);

        var previewConflict = Assert.IsType<SamplePathConflict>(resolver.ResolveSamplePath("README.md").Value);
        Assert.Equal("*.md", previewConflict.MatchedPattern);
        Assert.Equal(2, previewConflict.ConflictingEditors.Length);

        // User rule resolves the tie directly to editorA
        await associations.ApplyAsync(new SetEditorAssociation(new EditorAssociationRule("*.md", editorA)));
        Assert.Single(associations.Rules);

        var resolved = Assert.IsType<ResourceResolution.Automatic>(
            resolver.Resolve(ResourceUri.File("/notes/README.md")));
        Assert.Equal(editorA, resolved.Editor.EditorId);

        var previewResolved = Assert.IsType<SamplePathMatched>(resolver.ResolveSamplePath("README.md").Value);
        Assert.True(previewResolved.IsUserRule);
        Assert.Equal(editorA, previewResolved.Editor.EditorId);

        // Re-setting the same pattern updates in-place (1 pattern = 1 rule, no duplicates)
        await associations.ApplyAsync(new SetEditorAssociation(new EditorAssociationRule("*.md", editorB)));
        Assert.Single(associations.Rules);
        var overridden = Assert.IsType<ResourceResolution.Automatic>(
            resolver.Resolve(ResourceUri.File("/notes/README.md")));
        Assert.Equal(editorB, overridden.Editor.EditorId);

        // More specific path rule naturally wins over general extension rule without integer priority
        await associations.ApplyAsync(new SetEditorAssociation(new EditorAssociationRule("docs/**/*.md", editorA)));
        Assert.Equal(2, associations.Rules.Length);
        var pathScoped = Assert.IsType<ResourceResolution.Automatic>(
            resolver.Resolve(ResourceUri.File("/repo/docs/api/guide.md")));
        // Note: without workspace mount, path rule requires workspace-relative path; sample path matches relative directly:
        var samplePathScoped = Assert.IsType<SamplePathMatched>(resolver.ResolveSamplePath("docs/api/guide.md").Value);
        Assert.Equal(editorA, samplePathScoped.Editor.EditorId);
        Assert.Equal("docs/**/*.md", samplePathScoped.MatchedPattern);

        Assert.IsType<SamplePathUnmatched>(resolver.ResolveSamplePath("unknown.toml").Value);
    }

    [Fact]
    public void SameExtensionEditorsSharingOneModel_ResolveByPatternSpecificity()
    {
        var ext = new ExtensionId("samples.todo-editor");
        var sharedModel = new DocumentModelId("samples.todo-editor/todo");
        var boardEditor = new EditorId("samples.todo-editor/board");
        var rawEditor = new EditorId("samples.todo-editor/raw");
        var dummyAdapter = CreateAdapter<CreatableTextDocument, PlainStringFormat, string>(ext);

        var origin = ContributionOrigin.Extension(ext, new LocalizationKey("todo-sample"));
        var todoKey = new ScopedLocalizationKey(ext, "todo");
        var set = new ExtensionContributionSet(
            ext,
            Commands: [],
            ToolWindows: [],
            Settings: [],
            SettingsPages: [],
            Documents:
            [
                new DocumentContributionItem(
                    new DocumentModelDescriptor(sharedModel, todoKey, origin),
                    typeof(CreatableTextDocument),
                    typeof(PlainStringFormat),
                    typeof(string),
                    dummyAdapter,
                    _ => null!)
            ],
            Associations:
            [
                new EditorAssociationDescriptor(boardEditor, "*.noqtodo", origin),
                new EditorAssociationDescriptor(rawEditor, "*.raw.noqtodo", origin)
            ],
            Editors:
            [
                new EditorContributionItem(
                    new EditorDescriptor(sharedModel, boardEditor, todoKey, new ScopedLocalizationKey(ext, "todo-board"), origin, SupportsConcurrentEditors: true),
                    typeof(object)),
                new EditorContributionItem(
                    new EditorDescriptor(sharedModel, rawEditor, todoKey, new ScopedLocalizationKey(ext, "todo-raw"), origin, SupportsConcurrentEditors: true),
                    typeof(object))
            ],
            Diagnostics: []);

        var registry = new ContributionRegistry();
        registry.MountAll([set]);

        var associations = new EditorAssociations(new InMemorySettings(), RulesSetting);
        var resolver = new EditorResolver(registry, associations, new WorkspaceAccessPolicy());

        var boardMatch = Assert.IsType<ResourceResolution.Automatic>(
            resolver.Resolve(ResourceUri.File("/work/tasks.noqtodo")));
        Assert.Equal(boardEditor, boardMatch.Editor.EditorId);
        Assert.Equal(sharedModel, boardMatch.Editor.ModelId);

        var rawMatch = Assert.IsType<ResourceResolution.Automatic>(
            resolver.Resolve(ResourceUri.File("/work/tasks.raw.noqtodo")));
        Assert.Equal(rawEditor, rawMatch.Editor.EditorId);
        Assert.Equal(sharedModel, rawMatch.Editor.ModelId);
    }

    [Fact]
    public void UntitledResolution_FiltersOutNonCreatableEditors()
    {
        var viewerExt = new ExtensionId("acme.viewer");
        var editorExt = new ExtensionId("acme.notes");
        var viewerModel = new DocumentModelId("acme.viewer/img");
        var notesModel = new DocumentModelId("acme.notes/txt");
        var viewerEditor = new EditorId("acme.viewer/image-viewer");
        var notesEditor = new EditorId("acme.notes/text-editor");

        var registry = new ContributionRegistry();
        registry.MountAll([
            CreateEditorSet(viewerExt, viewerModel, viewerEditor, "image-viewer", "viewer", ["*.txt"], canCreateNew: false),
            CreateEditorSet(editorExt, notesModel, notesEditor, "text-editor", "notes", ["*.txt"], canCreateNew: true)
        ]);

        var associations = new EditorAssociations(new InMemorySettings(), RulesSetting);
        var resolver = new EditorResolver(registry, associations, new WorkspaceAccessPolicy());

        Assert.Single(resolver.GetCreatableEditors(), e => e.EditorId == notesEditor);

        // Disk file sees both editors and ties
        var diskResolution = Assert.IsType<ResourceResolution.RequiresSelection>(
            resolver.Resolve(ResourceUri.File("/tmp/a.txt")));
        Assert.Equal(2, diskResolution.Candidates.Length);

        // Untitled file excludes non-creatable viewer and resolves directly to notesEditor
        var untitledResolution = Assert.IsType<ResourceResolution.Automatic>(
            resolver.Resolve(ResourceUri.Untitled("/Untitled-1.txt")));
        Assert.Equal(notesEditor, untitledResolution.Editor.EditorId);
        Assert.Single(untitledResolution.Candidates, c => c.EditorId == notesEditor);
    }

    [Fact]
    public async Task UntitledDocument_Lifecycle_ReactiveFeed_SaveAsAndNonReloadableRebuild()
    {
        var fileSystems = new FileSystemRegistry();
        await using var memFs = new MemoryFileSystemAsync();
        fileSystems.Register(ResourceScheme.File, memFs);

        using var storage = new VfsResourceStorage(fileSystems, NullLogger<VfsResourceStorage>.Instance);
        using var watcher = new VfsResourceWatcher(fileSystems, NullLogger<VfsResourceWatcher>.Instance);
        var services = new ServiceCollection()
            .AddTransient<PlainStringFormat>()
            .BuildServiceProvider();

        var ext = new ExtensionId("test.ext");
        var creatableId = new DocumentModelId("test.ext/text");
        var readOnlyId = new DocumentModelId("test.ext/viewer");
        var creatableAdapter = CreateAdapter<CreatableTextDocument, PlainStringFormat, string>(ext);
        var viewerAdapter = CreateAdapter<ReadOnlyViewerDocument, PlainStringFormat, string>(ext);

        using var contributions = new ContributionRegistry(services);
        contributions.Mount(
            ext,
            ExtensionContributionSet.Empty(ext) with
            {
                Documents =
                [
                    new DocumentContributionItem(
                        new DocumentModelDescriptor(creatableId, new ScopedLocalizationKey(ext, "text"), ContributionOrigin.Extension(ext, new LocalizationKey("test")), CanCreateNew: true),
                        typeof(CreatableTextDocument),
                        typeof(PlainStringFormat),
                        typeof(string),
                        creatableAdapter,
                        sp => new DocumentSessionFactory(creatableAdapter, sp, storage, new ScopedLocalizationKey(ext, "text"))),
                    new DocumentContributionItem(
                        new DocumentModelDescriptor(readOnlyId, new ScopedLocalizationKey(ext, "viewer"), ContributionOrigin.Extension(ext, new LocalizationKey("test")), CanCreateNew: false),
                        typeof(ReadOnlyViewerDocument),
                        typeof(PlainStringFormat),
                        typeof(string),
                        viewerAdapter,
                        sp => new DocumentSessionFactory(viewerAdapter, sp, storage, new ScopedLocalizationKey(ext, "viewer")))
                ]
            });

        await using var documents = new DocumentRegistry(fileSystems, storage, watcher, NullLogger<DocumentRegistry>.Instance, contributions: contributions);

        var observedCounts = new List<int>();
        using var sub = documents.OpenDocuments.Subscribe(list => observedCounts.Add(list.Length));

        var ct = TestContext.Current.CancellationToken;

        // Non-creatable document rejects untitled URI
        var rejected = await documents.OpenAsync<ReadOnlyViewerDocument>(ResourceUri.Untitled("/Untitled-1.bin"), ct);
        Assert.IsType<DocumentOpenRejected>(rejected.Value);

        // Creatable document opens extensionless untitled URI without disk file
        var firstUri = documents.NextUntitledUri();
        Assert.Equal(ResourceUri.Untitled("/Untitled-1"), firstUri);

        var opened = Assert.IsType<DocumentOpened<CreatableTextDocument>>(
            (await documents.OpenAsync<CreatableTextDocument>(firstUri, ct)).Value);
        var docId = opened.Id;
        var doc = opened.Document;

        Assert.False(documents.Current.Single(i => i.Id == docId).IsDirty);
        Assert.Single(documents.Current);
        Assert.Equal(ResourceUri.Untitled("/Untitled-2"), documents.NextUntitledUri());

        // In-place SaveAsync is rejected for untitled documents
        var saveResult = await documents.SaveAsync(docId, cancellationToken: ct);
        Assert.IsType<DocumentSaveFailed>(saveResult.Value);

        // Edit and SaveAs migrates to file: scheme and updates IDocumentContext.Resource reactively
        doc.Append("hello");
        Assert.True(documents.Current.Single(i => i.Id == docId).IsDirty);

        var savedAs = await documents.SaveAsAsync(docId, ResourceUri.File("/saved.txt"), cancellationToken: ct);
        var savedInfo = Assert.IsType<DocumentSaved>(savedAs.Value).Info;
        Assert.Equal(ResourceUri.File("/saved.txt"), savedInfo.Resource);
        Assert.Equal(ResourceUri.File("/saved.txt"), doc.Context.Resource.CurrentValue);
        Assert.False(savedInfo.IsDirty);
        Assert.Equal("hello", await memFs.ReadAllTextAsync("/saved.txt", ct));

        // Re-opening next untitled reuses Untitled-1
        Assert.Equal(ResourceUri.Untitled("/Untitled-1"), documents.NextUntitledUri());

        // CreatableTextDocument does NOT implement IReloadableDocument -> external modification rebuilds a fresh instance and disposes old instance!
        await memFs.WriteAllTextAsync("/saved.txt", "externally-changed", ct);
        await documents.CheckExternalChangesAsync(ct);

        Assert.True(doc.Context.Closed.IsCancellationRequested);
        var refreshedOpen = Assert.IsType<DocumentOpened<CreatableTextDocument>>(
            (await documents.OpenAsync<CreatableTextDocument>(ResourceUri.File("/saved.txt"), ct)).Value);
        Assert.Equal(docId, refreshedOpen.Id);
        Assert.NotSame(doc, refreshedOpen.Document);
        Assert.Equal("externally-changed", refreshedOpen.Document.Text);

        var refreshedInfo = documents.Current.Single(i => i.Id == docId);
        Assert.False(refreshedInfo.IsDirty);
        Assert.False(refreshedInfo.IsReadOnly);
        Assert.Equal(DocumentExternalStatus.InSync, refreshedInfo.ExternalStatus);

        await documents.CloseAsync(docId);
        Assert.Empty(documents.Current);
        Assert.Contains(1, observedCounts);
        Assert.Equal(0, observedCounts[^1]);
    }

    private static Noqaro.Extensibility.Modules.IDocumentRuntimeAdapter CreateAdapter<TDocument, TFormat, TContent>(ExtensionId owner)
        where TDocument : class, IDocument<TContent>
        where TFormat : class, IDocumentFormat<TContent>
    {
        var builder = new ExtensionBuilder(owner);
        builder.AddDocument<TDocument, TFormat, TContent>("tmp", new DocumentOptions { DisplayName = new LocalizationKey("tmp") });
        return builder.RegisteredDocuments[0].Adapter;
    }

    private sealed class PlainStringFormat : IDocumentFormat<string>
    {
        public async Task<DocumentReadResult<string>> ReadAsync(ResourceUri resource, Stream input, CancellationToken cancellationToken = default)
        {
            using var reader = new StreamReader(input, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            var text = await reader.ReadToEndAsync(cancellationToken);
            return new DocumentRead<string>(text);
        }

        public async Task WriteAsync(string content, ResourceUri destination, Stream output, CancellationToken cancellationToken = default)
        {
            var bytes = Encoding.UTF8.GetBytes(content);
            await output.WriteAsync(bytes, cancellationToken);
        }
    }

    private sealed class CreatableTextDocument : IDocument<string>, ICreatableDocument<string>
    {
        private readonly ReactiveProperty<ContentVersion> _version = new(ContentVersion.Next());

        public static string CreateInitialContent(ResourceUri resource) => string.Empty;

        public CreatableTextDocument(IDocumentContext<string> context)
        {
            Context = context;
            Text = context.InitialContent;
        }

        public IDocumentContext<string> Context { get; }
        public string Text { get; private set; }
        public ReadOnlyReactiveProperty<ContentVersion> Version => _version;

        public void Append(string value)
        {
            Text += value;
            _version.Value = ContentVersion.Next();
        }

        public string ExportContent() => Text;

        public ValueTask DisposeAsync()
        {
            _version.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ReadOnlyViewerDocument : IDocument<string>
    {
        private readonly ReactiveProperty<ContentVersion> _version = new(ContentVersion.Next());

        public ReadOnlyViewerDocument(IDocumentContext<string> context)
        {
            context.SetReadOnly(true);
            Text = context.InitialContent;
        }

        public string Text { get; }
        public ReadOnlyReactiveProperty<ContentVersion> Version => _version;
        public string ExportContent() => Text;

        public ValueTask DisposeAsync()
        {
            _version.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private static ExtensionContributionSet CreateEditorSet(
        ExtensionId owner,
        DocumentModelId modelId,
        EditorId editorId,
        string editorName,
        string source,
        string[] patterns,
        bool canCreateNew = false)
    {
        var adapter = canCreateNew
            ? CreateAdapter<CreatableTextDocument, PlainStringFormat, string>(owner)
            : CreateAdapter<ReadOnlyViewerDocument, PlainStringFormat, string>(owner);

        var origin = ContributionOrigin.Extension(owner, new LocalizationKey(source));
        var sourceKey = new ScopedLocalizationKey(owner, source);
        return new(
            owner,
            Commands: [],
            ToolWindows: [],
            Settings: [],
            SettingsPages: [],
            Documents:
            [
                new DocumentContributionItem(
                    new DocumentModelDescriptor(modelId, sourceKey, origin, CanCreateNew: canCreateNew),
                    canCreateNew ? typeof(CreatableTextDocument) : typeof(ReadOnlyViewerDocument),
                    typeof(PlainStringFormat),
                    typeof(string),
                    adapter,
                    _ => null!)
            ],
            Associations: [.. patterns.Select(p => new EditorAssociationDescriptor(editorId, p, origin))],
            Editors:
            [
                new EditorContributionItem(
                    new EditorDescriptor(modelId, editorId, sourceKey, new ScopedLocalizationKey(owner, editorName), origin, CanCreateNew: canCreateNew),
                    typeof(object))
            ],
            Diagnostics: []);
    }

    private sealed class InMemorySettings : ISettings
    {
        private readonly Dictionary<SettingId, object?> _values = [];
        private readonly Dictionary<SettingId, object> _properties = [];

        public T Get<T>(Setting<T> setting) where T : notnull =>
            _values.TryGetValue(setting.Id, out var val) ? (T)val! : setting.DefaultValue;

        public Task SetAsync<T>(Setting<T> setting, T value, CancellationToken cancellationToken = default) where T : notnull
        {
            _values[setting.Id] = value;
            if (_properties.TryGetValue(setting.Id, out var prop) && prop is ReactiveProperty<T> typed)
                typed.Value = value;
            return Task.CompletedTask;
        }

        public Task ResetAsync<T>(Setting<T> setting, CancellationToken cancellationToken = default) where T : notnull =>
            SetAsync(setting, setting.DefaultValue);

        public ReadOnlyReactiveProperty<T> Observe<T>(Setting<T> setting) where T : notnull
        {
            if (_properties.TryGetValue(setting.Id, out var existing) && existing is ReactiveProperty<T> typed)
                return typed;

            var prop = new ReactiveProperty<T>(Get(setting));
            _properties[setting.Id] = prop;
            return prop;
        }
    }
}
