using System.Collections.Immutable;
using Noqaro.Extensibility;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Workspace;
using R3;

namespace Noqaro.Workbench.Features.Terminal;

internal sealed class TerminalProfileService : IDisposable
{
    private readonly SettingsService _settings;
    private readonly WorkspaceService _workspace;
    private readonly FileSystemRegistry _fileSystems;
    private readonly WorkbenchTabHost _editors;
    private readonly ImmutableArray<TerminalProfile> _builtInProfiles;
    private readonly ReactiveProperty<ImmutableArray<TerminalProfile>> _profiles;
    private readonly CompositeDisposable _subscriptions = [];
    private int _nextEditorTabSeq;

    public TerminalProfileService(
        TerminalLauncher launcher,
        SettingsService settings,
        WorkspaceService workspace,
        FileSystemRegistry fileSystems,
        WorkbenchTabHost editors)
    {
        _settings = settings;
        _workspace = workspace;
        _fileSystems = fileSystems;
        _editors = editors;
        _builtInProfiles = launcher.DiscoverProfiles();
        _profiles = new ReactiveProperty<ImmutableArray<TerminalProfile>>(BuildMergedProfiles());

        _subscriptions.Add(settings.Observe(TerminalSettings.DefaultProfileId).Skip(1).Subscribe(_ => RefreshProfiles()));
        _subscriptions.Add(settings.Observe(TerminalSettings.CustomProfiles).Skip(1).Subscribe(_ => RefreshProfiles()));
    }

    public ImmutableArray<TerminalProfile> BuiltInProfiles => _builtInProfiles;
    public ReadOnlyReactiveProperty<ImmutableArray<TerminalProfile>> Profiles => _profiles;
    public ImmutableArray<TerminalProfile> CurrentProfiles => _profiles.CurrentValue;

    public TerminalProfile DefaultProfile
    {
        get
        {
            var current = _profiles.CurrentValue;
            foreach (var profile in current)
            {
                if (profile.IsDefault)
                    return profile;
            }

            return current[0];
        }
    }

    public int FontSize => Math.Clamp(_settings.Get(TerminalSettings.FontSize), 10, 28);
    public int Scrollback => Math.Clamp(_settings.Get(TerminalSettings.Scrollback), 500, 100_000);
    public bool SmartCopy => _settings.Get(TerminalSettings.SmartCopy);
    public bool InterceptWorkbenchShortcuts => _settings.Get(TerminalSettings.InterceptWorkbenchShortcuts);

    public Observable<int> FontSizeChanged => _settings.Observe(TerminalSettings.FontSize).Select(static v => Math.Clamp(v, 10, 28));

    public string CreateEditorInstanceKey(TerminalProfile profile) =>
        $"{profile.Id}/{Interlocked.Increment(ref _nextEditorTabSeq)}";

    public TerminalProfile ResolveProfile(string profileId)
    {
        if (!string.IsNullOrWhiteSpace(profileId))
        {
            foreach (var profile in _profiles.CurrentValue)
            {
                if (string.Equals(profile.Id, profileId, StringComparison.Ordinal))
                    return profile;
            }
        }

        return DefaultProfile;
    }

    public string ResolveWorkingDirectory(TerminalProfile profile)
    {
        var workspaceRoot = TryGetFirstLocalWorkspaceRoot();

        if (!string.IsNullOrWhiteSpace(profile.WorkingDirectory))
        {
            var expanded = profile.WorkingDirectory.Trim();
            if (workspaceRoot is not null)
                expanded = expanded.Replace("${workspace}", workspaceRoot, StringComparison.OrdinalIgnoreCase);

            if (Directory.Exists(expanded))
                return expanded;
        }

        if (workspaceRoot is not null)
            return workspaceRoot;

        if (_editors.SelectedDocumentTab is { Resource: var activeRes } &&
            _fileSystems.TryToLocalPath(new ResourceUri(activeRes.Scheme, activeRes.Path.GetParentOrRoot()), out var localParent) &&
            Directory.Exists(localParent))
        {
            return localParent;
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private string? TryGetFirstLocalWorkspaceRoot()
    {
        foreach (var mount in _workspace.Mounts)
        {
            if (mount.ResolvedSource is { } resolved &&
                _fileSystems.TryToLocalPath(resolved, out var local) &&
                Directory.Exists(local))
            {
                return local;
            }
        }

        return null;
    }

    private void RefreshProfiles() => _profiles.Value = BuildMergedProfiles();

    private ImmutableArray<TerminalProfile> BuildMergedProfiles()
    {
        var preferredId = _settings.Get(TerminalSettings.DefaultProfileId)?.Trim() ?? string.Empty;
        var custom = _settings.Get(TerminalSettings.CustomProfiles);
        var builder = ImmutableArray.CreateBuilder<TerminalProfile>(_builtInProfiles.Length + (custom.IsDefault ? 0 : custom.Length));

        foreach (var builtIn in _builtInProfiles)
            builder.Add(builtIn with { IsDefault = false, IsBuiltIn = true });

        if (!custom.IsDefault)
        {
            var seenIds = new HashSet<string>(_builtInProfiles.Select(static p => p.Id), StringComparer.Ordinal);
            foreach (var item in custom)
            {
                if (string.IsNullOrWhiteSpace(item.Id) ||
                    string.IsNullOrWhiteSpace(item.Name) ||
                    string.IsNullOrWhiteSpace(item.Executable))
                {
                    continue;
                }

                if (!seenIds.Add(item.Id))
                    continue;

                builder.Add(item.ToTerminalProfile());
            }
        }

        var defaultIndex = 0;
        if (preferredId.Length > 0)
        {
            for (var i = 0; i < builder.Count; i++)
            {
                if (string.Equals(builder[i].Id, preferredId, StringComparison.Ordinal))
                {
                    defaultIndex = i;
                    break;
                }
            }
        }

        if (builder.Count > 0)
            builder[defaultIndex] = builder[defaultIndex] with { IsDefault = true };

        return builder.ToImmutable();
    }

    public void Dispose()
    {
        _subscriptions.Dispose();
        _profiles.Dispose();
    }
}
