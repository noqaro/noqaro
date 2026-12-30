using System.Collections.Immutable;
using CsCheck;
using Noqaro.Extensibility;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Home;
using R3;
using Xunit;

namespace Noqaro.Tests;

public sealed class ExtensionLifecycleTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"noqaro-ext-life-unit-{Guid.NewGuid():N}");

    private closed record CatalogOp
    {
        public sealed record PutPackaged(int ExtIndex, int Version, int CommandSlot, bool Enabled) : CatalogOp;
        public sealed record LinkDev(int ExtIndex, int Version, int CommandSlot) : CatalogOp;
        public sealed record SetEnabled(int ExtIndex, bool Enabled) : CatalogOp;
        public sealed record Remove(int ExtIndex, bool SchedulePurge) : CatalogOp;
        public sealed record SetBundledEnabled(int BundledIndex, bool Enabled) : CatalogOp;
        public sealed record SimulateRestart : CatalogOp;
    }

    [Fact]
    public void ExtensionCatalogAndProjector_RandomSequence_PreservesOrthogonalAxesConflictAndRoundTripInvariants()
    {
        var extIds = new[]
        {
            ExtensionId.Parse("acme.alpha"),
            ExtensionId.Parse("acme.beta"),
            ExtensionId.Parse("acme.gamma"),
            ExtensionId.Parse("acme.delta")
        };
        var bundledIds = new[]
        {
            ExtensionId.Parse("bundled.one"),
            ExtensionId.Parse("bundled.two")
        };
        var hostIds = new ExtensionContributions(
            Commands: [new CommandDescriptor(CommandId.Parse("noqaro.workbench/host-cmd"), new ScopedLocalizationKey(HostContract.WorkbenchOwner, "host-cmd"))],
            ToolWindows: [],
            ViewTabs: [],
            Editors: [],
            Documents: [],
            Associations: [],
            FileSystems: [],
            Settings: [],
            SettingsPages: []);

        var opGen = Gen.OneOf<CatalogOp>(
            Gen.Int[0, 3].Select(Gen.Int[1, 5], Gen.Int[0, 3], Gen.Bool,
                static (e, v, c, en) => (CatalogOp)new CatalogOp.PutPackaged(e, v, c, en)),
            Gen.Int[0, 3].Select(Gen.Int[1, 5], Gen.Int[0, 3],
                static (e, v, c) => (CatalogOp)new CatalogOp.LinkDev(e, v, c)),
            Gen.Int[0, 3].Select(Gen.Bool,
                static (e, en) => (CatalogOp)new CatalogOp.SetEnabled(e, en)),
            Gen.Int[0, 3].Select(Gen.Bool,
                static (e, purge) => (CatalogOp)new CatalogOp.Remove(e, purge)),
            Gen.Int[0, 1].Select(Gen.Bool,
                static (b, en) => (CatalogOp)new CatalogOp.SetBundledEnabled(b, en)),
            Gen.Const((CatalogOp)new CatalogOp.SimulateRestart()));

        opGen.Array[1, 40].Sample(ops =>
        {
            var state = ExtensionCatalogState.Empty;
            var bootEntries = ImmutableDictionary<ExtensionId, ExtensionBootEntry>.Empty;
            var now = DateTimeOffset.UnixEpoch;
            var slotCounter = 0;

            foreach (var op in ops)
            {
                slotCounter++;
                switch (op)
                {
                    case CatalogOp.PutPackaged p:
                    {
                        var id = extIds[p.ExtIndex];
                        var (manifest, schemes) = MakeManifestAndSchemes(id, $"1.{p.Version}.0", p.CommandSlot);
                        var origin = new PackagedExtensionOrigin($"store/{id.Value}/1.{p.Version}.0-slot{slotCounter}", $"sha-{slotCounter}", now);
                        var enabled = state.Extensions.TryGetValue(id, out var existing) ? existing.IsEnabled : p.Enabled;
                        var entry = new CatalogExtensionEntry(id, manifest, origin, enabled, now, schemes);
                        state = ExtensionCatalogReducer.PutEntry(state, entry);
                        Assert.DoesNotContain(id, state.PendingPurgeDataExtensions);
                        break;
                    }
                    case CatalogOp.LinkDev l:
                    {
                        var id = extIds[l.ExtIndex];
                        var (manifest, schemes) = MakeManifestAndSchemes(id, $"1.{l.Version}.0", l.CommandSlot);
                        var origin = new LinkedDirectoryOrigin($"/dev/{id.Value}", now.AddMinutes(slotCounter));
                        var enabled = !state.Extensions.TryGetValue(id, out var existing) || existing.IsEnabled;
                        var entry = new CatalogExtensionEntry(id, manifest, origin, enabled, now, schemes);
                        state = ExtensionCatalogReducer.PutEntry(state, entry);
                        break;
                    }
                    case CatalogOp.SetEnabled se:
                    {
                        (state, _) = ExtensionCatalogReducer.SetEnabled(state, extIds[se.ExtIndex], se.Enabled);
                        break;
                    }
                    case CatalogOp.Remove rm:
                    {
                        var id = extIds[rm.ExtIndex];
                        var hadEntry = state.Extensions.ContainsKey(id);
                        (state, _) = ExtensionCatalogReducer.RemoveEntry(state, id, rm.SchedulePurge);
                        Assert.False(state.Extensions.ContainsKey(id));
                        if (hadEntry)
                            Assert.Equal(rm.SchedulePurge, state.PendingPurgeDataExtensions.Contains(id));
                        break;
                    }
                    case CatalogOp.SetBundledEnabled sb:
                    {
                        var id = bundledIds[sb.BundledIndex];
                        state = ExtensionCatalogReducer.SetBundledEnabled(state, id, sb.Enabled);
                        Assert.Equal(!sb.Enabled, state.DisabledBundledExtensions.Contains(id));
                        break;
                    }
                    case CatalogOp.SimulateRestart:
                    {
                        // Settle pending purges and rebuild boot snapshot via topological planner
                        state = state with { PendingPurgeDataExtensions = ImmutableHashSet<ExtensionId>.Empty };
                        var plan = ExtensionActivationPlanner.PlanBoot(state.OrderedExtensions, HostContract.SdkVersion);
                        var nextBoot = plan.ImmediateEntries.ToBuilder();
                        foreach (var scheduled in plan.ActivationOrder)
                            nextBoot[scheduled.Id] = new ExtensionBootEntry(scheduled, new RuntimeActive(now));

                        bootEntries = nextBoot.ToImmutable();
                        break;
                    }
                }

                // Invariant 1: Every stored entry's key matches its Id.
                foreach (var (key, value) in state.Extensions)
                    Assert.Equal(key, value.Id);

                // Invariant 2: Projected 3-axis records match boot vs target catalog orthogonally.
                var projected = ExtensionStateProjector.Project(
                    state,
                    bootEntries,
                    ImmutableDictionary<ExtensionId, BundledExtensionRegistration>.Empty,
                    sessionStarted: true);

                foreach (var record in projected.OrderedRecords)
                {
                    var expectedRestart = record.PackageChange.Value is not PackageUnchanged ||
                                          record.IsEnabled != record.BootEnabled;
                    Assert.Equal(expectedRestart, record.RequiresRestart);

                    if (record.PackageChange.Value is PackageStagedUninstall)
                        Assert.False(state.Extensions.ContainsKey(record.Id));
                    else
                        Assert.True(state.Extensions.ContainsKey(record.Id));
                }

                // Invariant 3: Document serialization round-trips ExtensionCatalogState identically.
                var roundTripped = ExtensionCatalogState.FromDocument(state.ToDocument());
                Assert.Equal(state, roundTripped);
            }
        });
    }

    [Fact]
    public async Task ExtensionCatalogStore_MutateAndReload_RoundTripsAtomically()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var home = new AppHome(Path.Combine(_tempRoot, "catalog-home"));
        using var store = new ExtensionCatalogStore(home);

        var extId = ExtensionId.Parse("acme.linked");
        var purgedId = ExtensionId.Parse("acme.purged");
        var bundledId = ExtensionId.Parse("bundled.sample");
        var now = DateTimeOffset.UtcNow;
        var (manifest, schemes) = MakeManifestAndSchemes(extId, "2.0.0", schemeSlot: 1);
        var entry = new CatalogExtensionEntry(
            extId,
            manifest,
            new LinkedDirectoryOrigin(Path.Combine(_tempRoot, "out"), now),
            IsEnabled: true,
            now,
            schemes);

        await store.MutateAsync(current =>
        {
            var next = ExtensionCatalogReducer.PutEntry(current, entry);
            next = ExtensionCatalogReducer.SetBundledEnabled(next, bundledId, enabled: false);
            next = next with { PendingPurgeDataExtensions = next.PendingPurgeDataExtensions.Add(purgedId) };
            return (next, true, true);
        }, ct);

        var loaded = await store.LoadAsync(ct);
        var loadedEntry = Assert.Single(loaded.OrderedExtensions);
        Assert.Equal(extId, loadedEntry.Id);
        Assert.True(loadedEntry.IsDevelopmentLink);
        Assert.Contains(bundledId, loaded.DisabledBundledExtensions);
        Assert.Contains(purgedId, loaded.PendingPurgeDataExtensions);
    }

    [Fact]
    public async Task ExtensionPackageStore_SweepUnreferencedPackagesAsync_RemovesOrphansAndStaging_KeepsReferencedAndProtectedSlots()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var home = new AppHome(Path.Combine(_tempRoot, "gc-home"));
        var store = new ExtensionPackageStore(home);

        var activeSlotRel = "store/acme.alpha/1.0.0-active";
        var protectedSlotRel = "store/acme.alpha/0.9.0-boot";
        var orphanSlotRel = "store/acme.alpha/0.8.0-orphan";
        var removedExtSlotRel = "store/acme.removed/1.0.0-dead";
        var leftoverStaging = home.ToPhysicalPath("extensions", new Zio.UPath("staging/crashed-tx"))!;

        foreach (var rel in new[] { activeSlotRel, protectedSlotRel, orphanSlotRel, removedExtSlotRel })
        {
            var physical = store.ToPhysicalStorePath(rel)!;
            Directory.CreateDirectory(physical);
            await File.WriteAllTextAsync(Path.Combine(physical, "marker.txt"), rel, ct);
        }
        Directory.CreateDirectory(leftoverStaging);
        await File.WriteAllTextAsync(Path.Combine(leftoverStaging, "partial.dll"), "tmp", ct);

        var alphaId = ExtensionId.Parse("acme.alpha");
        var (manifest, _) = MakeManifestAndSchemes(alphaId, "1.0.0", schemeSlot: 1);
        var catalog = ExtensionCatalogReducer.PutEntry(
            ExtensionCatalogState.Empty,
            new CatalogExtensionEntry(
                alphaId,
                manifest,
                new PackagedExtensionOrigin(activeSlotRel, "sha-active", DateTimeOffset.UtcNow),
                IsEnabled: true,
                DateTimeOffset.UtcNow));

        await store.SweepUnreferencedPackagesAsync(
            catalog,
            protectedStorePaths: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { protectedSlotRel },
            cancellationToken: ct);

        Assert.True(Directory.Exists(store.ToPhysicalStorePath(activeSlotRel)));
        Assert.True(Directory.Exists(store.ToPhysicalStorePath(protectedSlotRel)));
        Assert.False(Directory.Exists(store.ToPhysicalStorePath(orphanSlotRel)));
        Assert.False(Directory.Exists(store.ToPhysicalStorePath(removedExtSlotRel)));
        Assert.False(Directory.Exists(Path.GetDirectoryName(store.ToPhysicalStorePath(removedExtSlotRel))!));
        Assert.False(Directory.Exists(leftoverStaging));
    }

    private static (ExtensionManifest Manifest, ImmutableHashSet<ResourceScheme> Schemes) MakeManifestAndSchemes(
        ExtensionId id,
        string version,
        int schemeSlot)
    {
        var scheme = new ResourceScheme($"slot{schemeSlot}");

        var manifest = new ExtensionManifest(
            SchemaVersion: ExtensionManifest.CurrentSchemaVersion,
            Id: id,
            Version: version,
            DisplayName: new ScopedLocalizationKey(id, "ext-name"),
            Publisher: "Acme",
            License: "MIT",
            Support: "https://acme.example/support",
            Description: null,
            SdkRange: HostContract.DefaultSdkRange,
            EntryAssembly: $"{id.Value}.dll",
            EntryPointType: $"{id.Value}.TestExtension",
            HomepageUrl: "https://acme.example",
            ReadmeRelativePath: null,
            TermsRelativePath: null);

        return (manifest, [scheme]);
    }

    [Fact]
    public void ExtensionActivationPlanner_RandomDependencyGraphs_EnforcesTopologicalOrderCyclePruningAndDeterminism()
    {
        var ids = new[]
        {
            ExtensionId.Parse("zeta.base"),
            ExtensionId.Parse("alpha.ui"),
            ExtensionId.Parse("beta.tools"),
            ExtensionId.Parse("gamma.pack"),
            ExtensionId.Parse("bundled.core")
        };

        // Generate arbitrary directed edges (including cycles and edges to uninstalled 'external.missing'),
        // enabled flags, and input permutations.
        var missingId = ExtensionId.Parse("external.missing");
        var allTargets = ids.Append(missingId).ToArray();

        var edgeMaskGen = Gen.Int[0, (1 << allTargets.Length) - 1].Array[ids.Length];
        var recMaskGen = Gen.Int[0, (1 << allTargets.Length) - 1].Array[ids.Length];
        var enabledGen = Gen.Bool.Array[ids.Length];
        var permGen = Gen.Shuffle(Enumerable.Range(0, ids.Length).ToArray());

        edgeMaskGen.Select(recMaskGen, enabledGen, permGen).Sample((depMasks, recMasks, enabledFlags, perm) =>
        {
            var entries = new List<CatalogExtensionEntry>(ids.Length);
            var now = DateTimeOffset.UnixEpoch;

            foreach (var idx in perm)
            {
                var id = ids[idx];
                var isBundled = id.Value.StartsWith("bundled.", StringComparison.Ordinal);
                var deps = ImmutableArray.CreateBuilder<ExtensionDependency>();
                var recs = ImmutableArray.CreateBuilder<ExtensionRecommendation>();

                for (var t = 0; t < allTargets.Length; t++)
                {
                    var target = allTargets[t];
                    if (target == id)
                        continue;

                    if ((depMasks[idx] & (1 << t)) != 0)
                        deps.Add(new ExtensionDependency(target, new ScopedLocalizationKey(id, "dep-reason")));
                    else if ((recMasks[idx] & (1 << t)) != 0)
                        recs.Add(new ExtensionRecommendation(target, new ScopedLocalizationKey(id, "rec-reason")));
                }

                var manifest = new ExtensionManifest(
                    SchemaVersion: ExtensionManifest.CurrentSchemaVersion,
                    Id: id,
                    Version: "1.0.0",
                    DisplayName: new ScopedLocalizationKey(id, "ext-name"),
                    Publisher: "Acme",
                    License: "MIT",
                    Support: "https://acme.example/support",
                    SdkRange: HostContract.DefaultSdkRange,
                    EntryAssembly: $"{id.Value}.dll",
                    Dependencies: deps.ToImmutable(),
                    Recommendations: recs.ToImmutable());

                ExtensionOrigin origin = isBundled
                    ? new BundledExtensionOrigin(id.Value)
                    : new PackagedExtensionOrigin($"store/{id.Value}/1.0.0-slot", "sha", now);

                entries.Add(new CatalogExtensionEntry(id, manifest, origin, enabledFlags[idx], now));
            }

            var plan1 = ExtensionActivationPlanner.PlanBoot(entries, HostContract.SdkVersion);
            var reversedEntries = entries.AsEnumerable().Reverse().ToArray();
            var plan2 = ExtensionActivationPlanner.PlanBoot(reversedEntries, HostContract.SdkVersion);

            // Invariant 1: 100% deterministic regardless of input candidate enumeration order (and independent of Recommendations).
            Assert.Equal(
                plan1.ActivationOrder.Select(static e => e.Id),
                plan2.ActivationOrder.Select(static e => e.Id));

            // Invariant 2: Every candidate is accounted for in either ActivationOrder or ImmediateEntries (disjoint partition).
            var scheduledPositions = new Dictionary<ExtensionId, int>();
            for (var i = 0; i < plan1.ActivationOrder.Length; i++)
            {
                var item = plan1.ActivationOrder[i];
                Assert.True(item.IsEnabled);
                Assert.True(scheduledPositions.TryAdd(item.Id, i));
                Assert.False(plan1.ImmediateEntries.ContainsKey(item.Id));
            }

            Assert.Equal(entries.Count, scheduledPositions.Count + plan1.ImmediateEntries.Count);

            // Invariant 3: Every scheduled extension's required dependencies are ALSO scheduled AND appear strictly earlier!
            foreach (var item in plan1.ActivationOrder)
            {
                var myPos = scheduledPositions[item.Id];
                foreach (var dep in item.Manifest.Dependencies)
                {
                    Assert.True(scheduledPositions.TryGetValue(dep.Id, out var depPos));
                    Assert.True(depPos < myPos, $"Dependency '{dep.Id}' (pos {depPos}) must activate before '{item.Id}' (pos {myPos}).");
                }
            }

            // Invariant 4: Disabled entries are RuntimeInactive; enabled unscheduled entries are RuntimeBlocked.
            foreach (var entry in entries)
            {
                if (!entry.IsEnabled)
                {
                    Assert.IsType<RuntimeInactive>(plan1.ImmediateEntries[entry.Id].RuntimeState.Value);
                }
                else if (!scheduledPositions.ContainsKey(entry.Id))
                {
                    Assert.IsType<RuntimeBlocked>(plan1.ImmediateEntries[entry.Id].RuntimeState.Value);
                }
            }
        });
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
