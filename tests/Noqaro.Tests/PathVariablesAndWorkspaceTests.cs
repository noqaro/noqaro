using System.Collections.Immutable;
using CsCheck;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Jewel;
using Noqaro.Workbench.Features.Workspace;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Localization;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Storage;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Workspace;
using R3;
using Xunit;
using Zio;
using Zio.FileSystems;

namespace Noqaro.Tests;

public sealed class PathVariablesAndWorkspaceTests
{
    [Fact]
    public void StringTemplate_SupportsMultipleVariablesEscapingAndNonNestedSubstitution_CsCheck()
    {
        var varNameGen = Gen.Char['a', 'z'].Array[1, 6].Select(static cs => new string(cs));
        var literalGen = Gen.Char['a', 'z'].Array[0, 6].Select(static cs => new string(cs));

        Gen.Select(varNameGen, varNameGen, literalGen, literalGen)
            .Sample((v1, v2, val1, val2) =>
            {
                if (string.Equals(v1, v2, StringComparison.OrdinalIgnoreCase))
                    v2 += "2";

                // Variable values containing "${other}" must be substituted literally without recursive expansion!
                var literalVal1 = string.IsNullOrEmpty(val1) ? "x" : val1;
                var literalVal2 = "${" + v1 + "}_" + (string.IsNullOrEmpty(val2) ? "y" : val2);

                var raw = $"file:/mnt/${{{v1}}}/${{{v2}}}/$$test";
                Assert.True(StringTemplate.TryParse(raw, out var template));
                Assert.True(template.HasVariables);
                Assert.Equal([v1, v2], template.Variables);

                var evaluated = template.Evaluate(name =>
                    string.Equals(name, v1, StringComparison.OrdinalIgnoreCase) ? literalVal1 :
                    string.Equals(name, v2, StringComparison.OrdinalIgnoreCase) ? literalVal2 :
                    null);

                var ok = Assert.IsType<TemplateEvaluated>(evaluated.Value);
                Assert.Equal($"file:/mnt/{literalVal1}/{literalVal2}/$test", ok.Value);

                // Missing variables report all distinct missing names in order
                var missing = template.Evaluate(static _ => null);
                var missingVars = Assert.IsType<TemplateMissingVariables>(missing.Value);
                Assert.Equal([v1, v2], missingVars.Names);
            });
    }

    [Fact]
    public void ResourceLocation_SupportsArbitraryMultiVariableTemplatesAndRejectsTraversal()
    {
        Assert.True(ResourceLocation.TryParse("file:/mnt/${drive}/${user}/test", out var multi));
        Assert.True(multi.HasVariables);
        Assert.Equal(["drive", "user"], multi.Variables);
        Assert.Equal("file:/mnt/${drive}/${user}/test", multi.ToString());
        Assert.Equal("test", MountPath.DeriveMountName(multi));

        // Relative traversal and malformed templates are rejected
        Assert.False(ResourceLocation.TryParse("./app", out _));
        Assert.False(ResourceLocation.TryParse("../shared", out _));
        Assert.False(ResourceLocation.TryParse("${root}/../secret", out _));
        Assert.False(ResourceLocation.TryParse("${root}/${nested", out _));
        Assert.False(ResourceLocation.TryParse("${root/${nested}}", out _));
    }

    [Fact]
    public void WorkspaceManifestCodec_RoundTripsPureLocationIndependentManifest()
    {
        var manifest = new WorkspaceManifest(
            WorkspaceContract.CurrentManifestVersion,
            "Sample",
            ImmutableDictionary<string, string>.Empty.Add("root", "Repository root"),
            [new MountDefinition(new UPath("/app"), ResourceLocation.Parse("file:/mnt/${drive}/${user}/src"), MountMode.ReadOnly)],
            [".git", "bin"]);

        var json = WorkspaceManifestCodec.Serialize(manifest);
        var parsed = WorkspaceManifestCodec.Parse(json);

        Assert.Equal("Sample", parsed.Name);
        Assert.Equal("Repository root", parsed.VariableHints["root"]);
        Assert.Single(parsed.Mounts);
        Assert.Equal("/app", parsed.Mounts[0].MountPath.FullName);
        Assert.Equal("file:/mnt/${drive}/${user}/src", parsed.Mounts[0].Source.ToString());
        Assert.Equal(MountMode.ReadOnly, parsed.Mounts[0].Mode);
    }

    [Fact]
    public async Task ManagedWorkspaces_SupportLiteralVariablesMultiVarTemplatesZeroNullityPublicStateAndLifecycle()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var memFs = new MemoryFileSystemAsync();
        await memFs.CreateDirectoryAsync("/mnt/c/Users/realy/test", ct);
        await memFs.CreateDirectoryAsync("/repo-a/src", ct);
        await memFs.CreateDirectoryAsync("/repo-b/src", ct);
        await memFs.CreateDirectoryAsync("/shared/sdk", ct);

        await using var fileSystems = new FileSystemRegistry(registerBuiltIns: false);
        fileSystems.Register(new ResourceScheme("mem"), memFs);

        await using var homeFs = new MemoryFileSystemAsync();
        await using var appHome = await AppHome.CreateAsync(homeFs, UPath.Root, ct: TestContext.Current.CancellationToken);
        using var catalogStorage = new WorkspaceCatalogStorage(appHome);
        using var stateStorage = new WorkspaceStateStorage(appHome);

        var settings = new InMemorySettings();
        using var accessPolicy = new WorkspaceAccessPolicy();
        using var pathVars = new PathVariableService(settings, fileSystems, accessPolicy);
        using var watcher = new VfsResourceWatcher(fileSystems);
        using var workspace = new WorkspaceService(
            appHome,
            fileSystems,
            new DummyDocuments(),
            new AllowCloseGuard(),
            watcher,
            pathVars,
            accessPolicy,
            NullLogger<WorkspaceService>.Instance,
            catalogStorage: catalogStorage,
            stateStorage: stateStorage);

        // Public IWorkspace.State starts as NoWorkspace (zero nullity)
        using var scopedPublic = (IDisposable)workspace.CreateScoped(new ExtensionId("acme.test"));
        var publicWorkspace = (IWorkspace)scopedPublic;
        Assert.IsType<NoWorkspace>(publicWorkspace.State.CurrentValue.Value);

        // Literal variables can be arbitrary non-empty strings ("c", "realy", "mem:/shared/sdk")
        Assert.IsType<PathVariableUpdated>((await pathVars.SetGlobalAsync("drive", "c", ct)).Value);
        Assert.IsType<PathVariableUpdated>((await pathVars.SetGlobalAsync("user", "realy", ct)).Value);
        Assert.IsType<PathVariableUpdated>((await pathVars.SetGlobalAsync("sdk", "mem:/shared/sdk", ct)).Value);

        var created = await workspace.CreateWorkspaceAsync("TemplateWs", activate: true, ct);
        var multiExpr = ResourceLocation.Parse("mem:/mnt/${drive}/Users/${user}/test");
        var mountedMulti = Assert.IsType<MountSucceeded>(
            (await workspace.MountAsync(multiExpr, new UPath("/test"), MountMode.ReadWrite, ct)).Value);

        var expectedUri = new ResourceUri(new ResourceScheme("mem"), new UPath("/mnt/c/Users/realy/test"));
        Assert.Equal(expectedUri, mountedMulti.Mount.ResolvedSource);

        // Both ${drive} and ${user} are locked while the active mount uses them
        Assert.True(pathVars.IsGlobalVariableInUse("drive"));
        Assert.True(pathVars.IsGlobalVariableInUse("user"));
        Assert.IsType<PathVariableInUse>((await pathVars.SetGlobalAsync("drive", "d", ct)).Value);

        // Public IWorkspace.State projects OpenWorkspace + MountReady cleanly without exposing variables
        var openPublic = Assert.IsType<OpenWorkspace>(publicWorkspace.State.CurrentValue.Value);
        Assert.Equal("TemplateWs", openPublic.Name);
        var pubMount = Assert.Single(openPublic.Mounts);
        var pubReady = Assert.IsType<MountReady>(pubMount.Status.Value);
        Assert.Equal(expectedUri, pubReady.Root);
        Assert.True(publicWorkspace.TryGetWorkspacePath(expectedUri, out var mappedWsPath));
        Assert.Equal(new UPath("/test"), mappedWsPath);

        // Active workspace allows equivalent Source replacement (mem:/mnt/${drive}/${user}/test <-> literal URI)
        var replacedToLiteral = await workspace.UpdateWorkspaceMountSourceAsync(
            created.Id,
            new UPath("/test"),
            ResourceLocation.FromUri(expectedUri),
            ct);
        Assert.IsType<SourceUpdated>(replacedToLiteral.Value);

        // Once replaced with literal URI, ${drive} and ${user} are immediately unlocked!
        Assert.False(pathVars.IsGlobalVariableInUse("drive"));
        Assert.False(pathVars.IsGlobalVariableInUse("user"));

        // Active workspace rejects non-equivalent Source replacement with structured SourceNotEquivalent
        var repoBSrcUri = new ResourceUri(new ResourceScheme("mem"), new UPath("/repo-b/src"));
        var rejectedNonEquiv = await workspace.UpdateWorkspaceMountSourceAsync(
            created.Id,
            new UPath("/test"),
            ResourceLocation.FromUri(repoBSrcUri),
            ct);
        Assert.IsType<SourceNotEquivalent>(rejectedNonEquiv.Value);

        // Restart simulation: InitializeAsync restores active workspace from catalog.json
        using (var restartedPolicy = new WorkspaceAccessPolicy())
        using (var restartedVars = new PathVariableService(settings, fileSystems, restartedPolicy))
        using (var restartedWatcher = new VfsResourceWatcher(fileSystems))
        using (var restartedWorkspace = new WorkspaceService(
                   appHome,
                   fileSystems,
                   new DummyDocuments(),
                   new AllowCloseGuard(),
                   restartedWatcher,
                   restartedVars,
                   restartedPolicy,
                   NullLogger<WorkspaceService>.Instance,
                   catalogStorage: catalogStorage,
                   stateStorage: stateStorage))
        {
            await restartedWorkspace.InitializeAsync(ct);
            Assert.Equal(created.Id, restartedWorkspace.Current.Id);
            Assert.Single(restartedWorkspace.Current.Mounts);
        }

        // Unarchived workspace cannot be deleted directly; must be archived first
        await workspace.SaveExpandedPathsAsync(["/test"], ct);
        Assert.NotNull(await stateStorage.LoadSessionAsync(created.Id, ct));
        Assert.False(await workspace.DeleteWorkspaceAsync(created.Id, ct));
        Assert.Equal(created.Id, workspace.Current.Id);

        // Archiving closes the active workspace, freezes mutations, and blocks opening
        Assert.True(await workspace.ArchiveWorkspaceAsync(created.Id, ct));
        Assert.IsType<NoWorkspace>(publicWorkspace.State.CurrentValue.Value);
        Assert.True(workspace.FindWorkspace(created.Id)?.IsArchived);
        Assert.False(await workspace.SwitchWorkspaceAsync(created.Id, ct));
        Assert.False(await workspace.RenameWorkspaceAsync(created.Id, "ShouldFail", ct));
        Assert.IsType<MountRejected>((await workspace.MountToWorkspaceAsync(created.Id, ResourceLocation.FromUri(repoBSrcUri), new UPath("/b"), MountMode.ReadWrite, ct)).Value);

        // Restoring re-enables switching; re-archiving then allows permanent deletion
        Assert.True(await workspace.RestoreWorkspaceAsync(created.Id, ct));
        Assert.False(workspace.FindWorkspace(created.Id)?.IsArchived);
        Assert.True(await workspace.SwitchWorkspaceAsync(created.Id, ct));
        Assert.Equal(created.Id, workspace.Current.Id);

        Assert.True(await workspace.ArchiveWorkspaceAsync(created.Id, ct));
        Assert.True(await workspace.DeleteWorkspaceAsync(created.Id, ct));
        Assert.Null(await stateStorage.LoadSessionAsync(created.Id, ct));
        Assert.IsType<NoWorkspace>(publicWorkspace.State.CurrentValue.Value);
    }

    [Fact]
    public async Task WorkspaceExtensionStorage_IsEagerlyCreatedScopedIsolated_AndBidirectionallyPurged()
    {
        var ct = CancellationToken.None;
        await using var rootFs = new MemoryFileSystemAsync();
        await using var home = await AppHome.CreateAsync(rootFs, new UPath("/home"), ct: TestContext.Current.CancellationToken);
        await using var fileSystems = new FileSystemRegistry();
        await using var memFs = new MemoryFileSystemAsync();
        await memFs.CreateDirectoryAsync(new UPath("/proj"), ct);
        fileSystems.Register(new ResourceScheme("mem"), memFs);

        using var accessPolicy = new WorkspaceAccessPolicy();
        var settings = new InMemorySettings();
        using var pathVars = new PathVariableService(settings, fileSystems, accessPolicy);
        using var watcher = new VfsResourceWatcher(fileSystems);
        using var catalogStorage = new WorkspaceCatalogStorage(home);
        using var stateStorage = new WorkspaceStateStorage(home);
        using var workspace = new WorkspaceService(
            home,
            fileSystems,
            new DummyDocuments(),
            new AllowCloseGuard(),
            watcher,
            pathVars,
            accessPolicy,
            NullLogger<WorkspaceService>.Instance,
            catalogStorage: catalogStorage,
            stateStorage: stateStorage);

        var extA = new ExtensionId("acme.alpha");
        var extB = new ExtensionId("acme.beta");
        using var scopedA = (IDisposable)workspace.CreateScoped(extA);
        using var scopedB = (IDisposable)workspace.CreateScoped(extB);
        var wsA = (IWorkspace)scopedA;
        var wsB = (IWorkspace)scopedB;

        await workspace.EnsureExtensionStorageAsync(extA, ct);
        await workspace.EnsureExtensionStorageAsync(extB, ct);
        var ws1 = await workspace.CreateWorkspaceAsync("WsOne", activate: true, ct);
        var openA1 = Assert.IsType<OpenWorkspace>(wsA.State.CurrentValue.Value);
        var openB1 = Assert.IsType<OpenWorkspace>(wsB.State.CurrentValue.Value);

        // OpenWorkspace structural equality compares workspace data while ignoring per-extension Storage reference
        Assert.Equal(openA1, openB1);
        Assert.NotSame(openA1.Storage, openB1.Storage);

        // Opening a workspace creates every registered extension's Data and Cache directories up front
        var ws1RelRoot = UPath.Root / AppHomeLayout.WorkspacesSubdirectory / ws1.Id.Value.ToString("D");
        foreach (var ext in new[] { "acme.alpha", "acme.beta" })
        {
            Assert.True(await home.Data.DirectoryExistsAsync(ws1RelRoot / ext, TestContext.Current.CancellationToken));
            Assert.True(await home.Cache.DirectoryExistsAsync(ws1RelRoot / ext, TestContext.Current.CancellationToken));
        }

        // DataUri / CacheUri are canonical ResourceUris
        await openA1.Storage.Data.WriteAllTextAsync("/index.json", "{\"ext\":\"alpha\"}", ct);
        await openB1.Storage.Cache.WriteAllTextAsync("/probe.cache", "x", ct);
        var betaCacheUri = openB1.Storage.CacheUri;
        Assert.Equal(ResourceUri.File($"/home/data/workspaces/{ws1.Id.Value:D}/acme.alpha"), openA1.Storage.DataUri);
        Assert.Equal(ResourceUri.File($"/home/cache/workspaces/{ws1.Id.Value:D}/acme.beta"), betaCacheUri);
        Assert.True(await home.Data.FileExistsAsync(ws1RelRoot / "acme.alpha" / "index.json", TestContext.Current.CancellationToken));

        // Create second workspace and write both data & cache for extB so we can test both purge axes independently
        var ws2 = await workspace.CreateWorkspaceAsync("WsTwo", activate: true, ct);
        var openB2 = Assert.IsType<OpenWorkspace>(wsB.State.CurrentValue.Value);
        await openB2.Storage.Data.WriteAllTextAsync("/ws2.txt", "beta-ws2", ct);
        await openB2.Storage.Cache.WriteAllTextAsync("/ws2.cache", "cached", ct);

        // Axis 1: Deleting archived ws1 wipes all extensions' data & cache under ws1 across both zones, leaving ws2 intact
        Assert.True(await workspace.ArchiveWorkspaceAsync(ws1.Id, ct));
        Assert.True(await workspace.DeleteWorkspaceAsync(ws1.Id, ct));
        Assert.False(await home.Data.DirectoryExistsAsync(ws1RelRoot, TestContext.Current.CancellationToken));
        Assert.False(await home.Cache.DirectoryExistsAsync(ws1RelRoot, TestContext.Current.CancellationToken));

        var ws2RelRoot = UPath.Root / AppHomeLayout.WorkspacesSubdirectory / ws2.Id.Value.ToString("D");
        Assert.True(await home.Data.FileExistsAsync(ws2RelRoot / "acme.beta" / "ws2.txt", TestContext.Current.CancellationToken));
        Assert.True(await home.Cache.FileExistsAsync(ws2RelRoot / "acme.beta" / "ws2.cache", TestContext.Current.CancellationToken));

        // Axis 2: ExtensionPackageStore cache/data purge cleans top-level Cache and Data zones independently
        var packageStore = new Noqaro.Workbench.Extensibility.ExtensionPackageStore(home);
        await packageStore.PurgeExtensionCacheAsync(extB, ct);
        Assert.False(await home.Cache.DirectoryExistsAsync(ws2RelRoot / "acme.beta", TestContext.Current.CancellationToken));
        Assert.True(await home.Data.FileExistsAsync(ws2RelRoot / "acme.beta" / "ws2.txt", TestContext.Current.CancellationToken));

        await packageStore.PurgeExtensionDataAsync(extB, ct);
        Assert.False(await home.Data.DirectoryExistsAsync(ws2RelRoot / "acme.beta", TestContext.Current.CancellationToken));
        Assert.True(await home.Data.DirectoryExistsAsync(ws2RelRoot / "acme.alpha", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MountEditorDialogViewModel_ValidatesTargetNamesAndSuggestsVariablesHeadlessly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fs = new MemoryFileSystemAsync();
        await fs.CreateDirectoryAsync("/repos/proj", ct);
        await using var fsRegistry = new FileSystemRegistry(registerBuiltIns: false);
        fsRegistry.Register(ResourceScheme.File, fs);

        var settings = new InMemorySettings();
        using var accessPolicy = new WorkspaceAccessPolicy();
        using var pathVars = new PathVariableService(settings, fsRegistry, accessPolicy);
        await pathVars.SetGlobalAsync("Repos", "file:///repos", ct);
        await pathVars.SetGlobalAsync("Assets", "file:///assets", ct);
        using var l10n = new LocalizationService(settings, AppearanceSettings.Language, NullLogger<LocalizationService>.Instance);
        l10n.Initialize();

        var record = new ManagedWorkspaceRecord(
            WorkspaceId.New(),
            "Demo",
            [],
            ImmutableDictionary<string, string>.Empty,
            ImmutableDictionary<string, string>.Empty,
            [],
            DateTimeOffset.UtcNow);

        var vm = new MountEditorDialogViewModel(
            record,
            isWorkspaceActive: false,
            editingMountIndex: -1,
            pathVars,
            fsRegistry,
            new NullPathPicker(),
            l10n);

        Assert.All(vm.AvailableVariables, static chip => Assert.DoesNotContain("·", chip.Tooltip));

        // Top field (SourceBox) is validated first when empty, and no noisy status row is shown while blank
        Assert.False(vm.HasStatusRow);
        var emptyIssue = Assert.NotNull(vm.Validate());
        Assert.Equal(MountEditorDialogViewModel.SourceFieldTarget, emptyIssue.TargetName);
        Assert.Equal(OutlineKind.Error, emptyIssue.Severity);

        // Clicking a variable chip while empty fills "${Var}/"
        var reposChip = vm.AvailableVariables.Single(static c => c.Name == "Repos");
        var assetsChip = vm.AvailableVariables.Single(static c => c.Name == "Assets");
        vm.UseVariableCommand.Execute(reposChip);
        Assert.Equal("${Repos}/", vm.SourceText);

        // Entering a literal path under ${Repos} auto-derives MountPath AND surfaces an explicit opt-in variable suggestion
        vm.MountPathText = string.Empty;
        vm.SourceText = "file:///repos/proj";
        Assert.Equal("/proj", vm.MountPathText);
        Assert.True(vm.HasVariableSuggestion);
        Assert.Equal("${Repos}/proj", vm.SuggestedVariableExpression);
        Assert.False(vm.CanExpandToLiteral);
        Assert.Null(vm.Validate());

        // Invalid mount path targets MountPathBox
        vm.MountPathText = "///";
        var mountPathIssue = Assert.NotNull(vm.Validate());
        Assert.Equal(MountEditorDialogViewModel.MountPathFieldTarget, mountPathIssue.TargetName);
        Assert.Equal(OutlineKind.Error, mountPathIssue.Severity);

        // Restore valid mount path and apply explicit variable suggestion
        vm.MountPathText = "/proj";
        vm.ApplyVariableSuggestionCommand.Execute(null);
        Assert.Equal("${Repos}/proj", vm.SourceText);
        Assert.False(vm.HasVariableSuggestion);
        Assert.True(vm.CanExpandToLiteral);
        Assert.Equal("file:/repos/proj", vm.StatusPathText);
        Assert.Null(vm.Validate());

        // Explicit 1-click expand back to literal URI
        vm.ExpandToLiteralCommand.Execute(null);
        Assert.Equal("file:/repos/proj", vm.SourceText);
        Assert.False(vm.CanExpandToLiteral);
        Assert.True(vm.HasVariableSuggestion);

        // Smart variable chip click collapses matching prefix, swaps leading variable, and toggles back to literal
        vm.UseVariableCommand.Execute(reposChip);
        Assert.Equal("${Repos}/proj", vm.SourceText);
        vm.UseVariableCommand.Execute(assetsChip);
        Assert.Equal("${Assets}/proj", vm.SourceText);
        vm.UseVariableCommand.Execute(reposChip);
        Assert.Equal("${Repos}/proj", vm.SourceText);
        vm.UseVariableCommand.Execute(reposChip);
        Assert.Equal("file:/repos/proj", vm.SourceText);

        // Segmented AccessModeIndex syncs bidirectionally with IsReadOnly
        vm.AccessModeIndex = 1;
        Assert.True(vm.IsReadOnly);
        vm.IsReadOnly = false;
        Assert.Equal(0, vm.AccessModeIndex);

        // Source with undefined variable -> Warning severity on SourceBox (does not block OK)
        vm.SourceText = "file:/${UNDEF_ROOT}/proj";
        var undefVarIssue = Assert.NotNull(vm.Validate());
        Assert.Equal(MountEditorDialogViewModel.SourceFieldTarget, undefVarIssue.TargetName);
        Assert.Equal(OutlineKind.Warning, undefVarIssue.Severity);
    }

    [Fact]
    public void BuildExportManifest_ExportsMountsVerbatimWithoutImplicitVariableRewritingOrLeakingLocalValues()
    {
        var record = new ManagedWorkspaceRecord(
            WorkspaceId.New(),
            "PortableAndLiteral",
            [
                // Literal path that happens to share prefix with a variable MUST stay 100% literal on export
                new MountDefinition(new UPath("/literal"), ResourceLocation.Parse("file:/mnt/c/Users/dev/repos/app"), MountMode.ReadWrite),
                new MountDefinition(new UPath("/specs"), ResourceLocation.Parse("${DocsRoot}/specs"), MountMode.ReadOnly)
            ],
            LocalVariables: ImmutableDictionary<string, string>.Empty
                .Add("DocsRoot", "file:/mnt/c/Users/dev/secret-private-docs")
                .Add("UnusedSecret", "file:/mnt/c/Users/dev/do-not-export"),
            VariableHints: ImmutableDictionary<string, string>.Empty
                .Add("DocsRoot", "Shared specification folder")
                .Add("UnusedHint", "Should be omitted because no mount references it"),
            Excludes: [".git", "bin"],
            LastOpenedUtc: DateTimeOffset.UtcNow);

        var manifest = WorkspaceManifestTransferService.BuildExportManifest(record);
        var json = WorkspaceManifestCodec.Serialize(manifest);

        Assert.Equal("PortableAndLiteral", manifest.Name);
        Assert.Equal(2, manifest.Mounts.Length);
        Assert.Equal("file:/mnt/c/Users/dev/repos/app", manifest.Mounts[0].Source.ToString());
        Assert.Equal("${DocsRoot}/specs", manifest.Mounts[1].Source.ToString());
        Assert.Equal(MountMode.ReadOnly, manifest.Mounts[1].Mode);

        // Only hints for referenced variables are exported; local variable values are never written to JSON
        var singleHint = Assert.Single(manifest.VariableHints);
        Assert.Equal("DocsRoot", singleHint.Key);
        Assert.Equal("Shared specification folder", singleHint.Value);
        Assert.DoesNotContain("secret-private-docs", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("do-not-export", json, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class NullPathPicker : IPathPickerService
    {
        public Task<ResourceUri?> PickAsync(PathPickerRequest request) => Task.FromResult<ResourceUri?>(null);
    }

    private sealed class AllowCloseGuard : IWorkspaceCloseGuard
    {
        public Task<bool> CloseResourcesAsync(Func<ResourceUri, bool> predicate, CancellationToken cancellationToken) =>
            Task.FromResult(true);
    }

    private sealed class DummyDocuments : IDocuments
    {
        public ReadOnlyReactiveProperty<ImmutableArray<DocumentInfo>> OpenDocuments { get; } =
            new ReactiveProperty<ImmutableArray<DocumentInfo>>([]);
        public Observable<DocumentInfo> Opened => Observable.Empty<DocumentInfo>();
        public Observable<DocumentInfo> Saved => Observable.Empty<DocumentInfo>();
        public Observable<DocumentInfo> Closed => Observable.Empty<DocumentInfo>();

        public Task<DocumentOpenResult<TDocument>> OpenAsync<TDocument>(
            ResourceUri resource,
            CancellationToken cancellationToken = default)
            where TDocument : class, IDocument =>
            throw new NotSupportedException();

        public Task<DocumentOpenResult<IDocument>> OpenAsync(
            DocumentModelId modelId,
            ResourceUri resource,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DocumentSaveResult> SaveAsync(
            DocumentId documentId,
            SaveConflictPolicy conflictPolicy = SaveConflictPolicy.Reject,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DocumentSaveResult> SaveAsAsync(
            DocumentId documentId,
            ResourceUri destination,
            SaveAsMode mode = SaveAsMode.CreateNew,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DocumentReloadResult> ReloadAsync(
            DocumentId documentId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task CloseAsync(DocumentId documentId) =>
            Task.CompletedTask;
    }

    private sealed class InMemorySettings : ISettings
    {
        private readonly Dictionary<string, object?> _values = [];
        private readonly Dictionary<string, object> _subjects = [];

        public T Get<T>(Setting<T> setting) where T : notnull =>
            _values.TryGetValue(setting.Id.Value, out var val) && val is T typed ? typed : setting.DefaultValue;

        public Task SetAsync<T>(Setting<T> setting, T value, CancellationToken ct = default) where T : notnull
        {
            _values[setting.Id.Value] = value;
            if (_subjects.TryGetValue(setting.Id.Value, out var subj) && subj is ReactiveProperty<T> prop)
                prop.Value = value;
            return Task.CompletedTask;
        }

        public Task ResetAsync<T>(Setting<T> setting, CancellationToken ct = default) where T : notnull
        {
            _values.Remove(setting.Id.Value);
            if (_subjects.TryGetValue(setting.Id.Value, out var subj) && subj is ReactiveProperty<T> prop)
                prop.Value = setting.DefaultValue;
            return Task.CompletedTask;
        }

        public ReadOnlyReactiveProperty<T> Observe<T>(Setting<T> setting) where T : notnull
        {
            if (!_subjects.TryGetValue(setting.Id.Value, out var existing))
            {
                existing = new ReactiveProperty<T>(Get(setting));
                _subjects[setting.Id.Value] = existing;
            }
            return (ReactiveProperty<T>)existing;
        }
    }
}
