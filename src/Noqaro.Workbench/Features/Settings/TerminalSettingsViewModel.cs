using System.Collections.Immutable;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Terminal;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench.Features.Settings;

internal sealed record TerminalProfileOption(string Id, string Label);

internal sealed class CustomTerminalProfileRow(
    CustomTerminalProfile profile,
    Action<CustomTerminalProfile> onEdit,
    Action<CustomTerminalProfile> onDelete)
{
    public CustomTerminalProfile Profile { get; } = profile;
    public string Name => Profile.Name;
    public string CommandPreview => Profile.EffectiveArguments.Length > 0
        ? $"{Profile.Executable} {string.Join(' ', Profile.EffectiveArguments)}"
        : Profile.Executable;

    public IRelayCommand EditCommand { get; } = new RelayCommand(() => onEdit(profile));
    public IRelayCommand DeleteCommand { get; } = new RelayCommand(() => onDelete(profile));
}

internal sealed partial class TerminalSettingsViewModel : ViewModelBase, ISettingsPage, IDisposable
{
    private readonly SettingsService _settings;
    private readonly TerminalProfileService _profiles;
    private readonly ILocalization _localization;
    private readonly CompositeDisposable _subscriptions = [];
    private bool _syncing;
    private string? _editingProfileId;

    public TerminalSettingsViewModel(
        SettingsService settings,
        TerminalProfileService profiles,
        ILocalization localization,
        IUiDispatcher ui)
        : base(localization, ui)
    {
        _settings = settings;
        _profiles = profiles;
        _localization = localization;

        SyncFromSettings();

        _subscriptions.Add(_profiles.Profiles.Skip(1).Subscribe(ui.OnUi<ImmutableArray<TerminalProfile>>(_ => SyncFromSettings())));
        _subscriptions.Add(_settings.Observe(TerminalSettings.FontSize).Skip(1).Subscribe(ui.OnUi<int>(_ => SyncFromSettings())));
        _subscriptions.Add(_settings.Observe(TerminalSettings.Scrollback).Skip(1).Subscribe(ui.OnUi<int>(_ => SyncFromSettings())));
        _subscriptions.Add(_settings.Observe(TerminalSettings.SmartCopy).Skip(1).Subscribe(ui.OnUi<bool>(_ => SyncFromSettings())));
        _subscriptions.Add(_settings.Observe(TerminalSettings.InterceptWorkbenchShortcuts).Skip(1).Subscribe(ui.OnUi<bool>(_ => SyncFromSettings())));
    }

    public ObservableCollection<TerminalProfileOption> ProfileOptions { get; } = [];
    public ObservableCollection<CustomTerminalProfileRow> CustomProfiles { get; } = [];

    [ObservableProperty]
    public partial TerminalProfileOption? SelectedDefaultProfile { get; set; }

    [ObservableProperty]
    public partial decimal? FontSize { get; set; }

    [ObservableProperty]
    public partial decimal? Scrollback { get; set; }

    [ObservableProperty]
    public partial bool SmartCopy { get; set; }

    [ObservableProperty]
    public partial bool InterceptWorkbenchShortcuts { get; set; }

    [ObservableProperty]
    public partial bool HasCustomProfiles { get; set; }

    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    [ObservableProperty]
    public partial string EditTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditExecutable { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditArguments { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditWorkingDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string EditEnvironmentText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool EditSuppressApplicationTitle { get; set; }

    [ObservableProperty]
    public partial string ValidationError { get; set; } = string.Empty;

    partial void OnSelectedDefaultProfileChanged(TerminalProfileOption? value)
    {
        if (_syncing || value is null)
            return;

        _settings.SetAsync(TerminalSettings.DefaultProfileId, value.Id).ObserveBackground();
    }

    partial void OnFontSizeChanged(decimal? value)
    {
        if (_syncing || value is not { } num)
            return;

        var clamped = Math.Clamp((int)num, 10, 28);
        _settings.SetAsync(TerminalSettings.FontSize, clamped).ObserveBackground();
    }

    partial void OnScrollbackChanged(decimal? value)
    {
        if (_syncing || value is not { } num)
            return;

        var clamped = Math.Clamp((int)num, 500, 100_000);
        _settings.SetAsync(TerminalSettings.Scrollback, clamped).ObserveBackground();
    }

    [RelayCommand]
    private Task ToggleSmartCopyAsync() =>
        _settings.SetAsync(TerminalSettings.SmartCopy, !SmartCopy);

    [RelayCommand]
    private Task ToggleInterceptWorkbenchShortcutsAsync() =>
        _settings.SetAsync(TerminalSettings.InterceptWorkbenchShortcuts, !InterceptWorkbenchShortcuts);

    [RelayCommand]
    private void StartAddProfile()
    {
        _editingProfileId = null;
        EditTitle = _localization[L10n.SettingsTerminalAddProfile];
        EditName = string.Empty;
        EditExecutable = string.Empty;
        EditArguments = string.Empty;
        EditWorkingDirectory = string.Empty;
        EditEnvironmentText = string.Empty;
        EditSuppressApplicationTitle = false;
        ValidationError = string.Empty;
        IsEditing = true;
    }

    private void StartEditProfile(CustomTerminalProfile profile)
    {
        _editingProfileId = profile.Id;
        EditTitle = _localization[L10n.SettingsTerminalEditProfile];
        EditName = profile.Name;
        EditExecutable = profile.Executable;
        EditArguments = string.Join(' ', profile.EffectiveArguments);
        EditWorkingDirectory = profile.WorkingDirectory;
        EditEnvironmentText = string.Join(
            Environment.NewLine,
            profile.EffectiveEnvironment.OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(static kv => $"{kv.Key}={kv.Value}"));
        EditSuppressApplicationTitle = profile.SuppressApplicationTitle;
        ValidationError = string.Empty;
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        IsEditing = false;
        ValidationError = string.Empty;
    }

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        var name = EditName.Trim();
        var executable = EditExecutable.Trim();
        if (name.Length == 0 || executable.Length == 0)
        {
            ValidationError = _localization[L10n.SettingsTerminalProfileRequired];
            return;
        }

        var args = ParseArguments(EditArguments);
        var workingDir = EditWorkingDirectory.Trim();
        var env = ParseEnvironment(EditEnvironmentText);

        var current = _settings.Get(TerminalSettings.CustomProfiles);
        var list = current.IsDefault ? ImmutableArray<CustomTerminalProfile>.Empty : current;

        if (_editingProfileId is { } existingId)
        {
            var idx = -1;
            for (var i = 0; i < list.Length; i++)
            {
                if (string.Equals(list[i].Id, existingId, StringComparison.Ordinal))
                {
                    idx = i;
                    break;
                }
            }

            var updated = new CustomTerminalProfile(existingId, name, executable, args, workingDir, env, EditSuppressApplicationTitle);
            list = idx >= 0 ? list.SetItem(idx, updated) : list.Add(updated);
        }
        else
        {
            var id = $"custom-{Guid.NewGuid():N}"[..15];
            list = list.Add(new CustomTerminalProfile(id, name, executable, args, workingDir, env, EditSuppressApplicationTitle));
        }

        await _settings.SetAsync(TerminalSettings.CustomProfiles, list);
        IsEditing = false;
        ValidationError = string.Empty;
    }

    private void DeleteProfile(CustomTerminalProfile profile)
    {
        DeleteProfileAsync(profile).ObserveBackground();
    }

    private async Task DeleteProfileAsync(CustomTerminalProfile profile)
    {
        var current = _settings.Get(TerminalSettings.CustomProfiles);
        if (current.IsDefault || current.Length == 0)
            return;

        var updated = current.Where(p => !string.Equals(p.Id, profile.Id, StringComparison.Ordinal)).ToImmutableArray();
        await _settings.SetAsync(TerminalSettings.CustomProfiles, updated);

        if (string.Equals(_settings.Get(TerminalSettings.DefaultProfileId), profile.Id, StringComparison.Ordinal))
            await _settings.SetAsync(TerminalSettings.DefaultProfileId, string.Empty);

        if (string.Equals(_editingProfileId, profile.Id, StringComparison.Ordinal))
            IsEditing = false;
    }

    private void SyncFromSettings()
    {
        _syncing = true;
        try
        {
            ProfileOptions.Clear();
            TerminalProfileOption? selected = null;
            foreach (var profile in _profiles.CurrentProfiles)
            {
                var option = new TerminalProfileOption(profile.Id, profile.DisplayName);
                ProfileOptions.Add(option);
                if (profile.IsDefault)
                    selected = option;
            }

            SelectedDefaultProfile = selected ?? ProfileOptions.FirstOrDefault();
            FontSize = _profiles.FontSize;
            Scrollback = _profiles.Scrollback;
            SmartCopy = _profiles.SmartCopy;
            InterceptWorkbenchShortcuts = _profiles.InterceptWorkbenchShortcuts;

            CustomProfiles.Clear();
            var custom = _settings.Get(TerminalSettings.CustomProfiles);
            if (!custom.IsDefault)
            {
                foreach (var item in custom)
                    CustomProfiles.Add(new CustomTerminalProfileRow(item, StartEditProfile, DeleteProfile));
            }

            HasCustomProfiles = CustomProfiles.Count > 0;
        }
        finally
        {
            _syncing = false;
        }
    }

    internal static ImmutableArray<string> ParseArguments(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        var result = ImmutableArray.CreateBuilder<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
            result.Add(current.ToString());

        return result.ToImmutable();
    }

    internal static ImmutableDictionary<string, string> ParseEnvironment(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return ImmutableDictionary<string, string>.Empty;

        var builder = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = line.IndexOf('=');
            if (eq <= 0)
                continue;

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (key.Length > 0)
                builder[key] = value;
        }

        return builder.ToImmutable();
    }

    public void Dispose() => _subscriptions.Dispose();
}
