using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Noqaro.Workbench.Features.Logging;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Settings;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Threading;

namespace Noqaro.Workbench.Features.Settings;

internal sealed record LogLevelOption(LogLevel Level, string Label);

internal sealed partial class LoggingSettingsViewModel : ViewModelBase, ISettingsPage, IDisposable
{
    private readonly SettingsService _settings;
    private readonly AppHome? _home;
    private readonly IClipboard? _clipboard;
    private readonly IDisposable _subscription;
    private bool _syncing;

    public IReadOnlyList<LogLevelOption> LevelOptions { get; } =
    [
        new(LogLevel.Trace, "Trace"),
        new(LogLevel.Debug, "Debug"),
        new(LogLevel.Information, "Information"),
        new(LogLevel.Warning, "Warning"),
        new(LogLevel.Error, "Error")
    ];

    [ObservableProperty]
    public partial LogLevelOption? SelectedLevel { get; set; }

    [ObservableProperty]
    public partial decimal? MaxFileSizeMb { get; set; } = 10;

    [ObservableProperty]
    public partial decimal? MaxRetainedFiles { get; set; } = 10;

    [ObservableProperty]
    public partial bool EnableRedaction { get; private set; } = true;

    public string LogsDirectoryPath { get; }
    public bool HasLogsDirectoryPath => !string.IsNullOrWhiteSpace(LogsDirectoryPath);
    public bool CanCopyLogsPath => _clipboard is not null && HasLogsDirectoryPath;
    public bool CanOpenLogsFolder => _home?.PhysicalRoot is not null;

    public LoggingSettingsViewModel(
        SettingsService settings,
        ILocalization localization,
        IUiDispatcher ui,
        AppHome? home = null,
        IClipboard? clipboard = null)
        : base(localization, ui)
    {
        _settings = settings;
        _home = home;
        _clipboard = clipboard;
        LogsDirectoryPath = home?.ToPhysicalPath(AppHomeLayout.LogsZone, Zio.UPath.Root)
            ?? (home?.PhysicalRoot is { } root ? Path.Combine(root, "logs") : string.Empty);
        Refresh();
        _subscription = _settings.SubscribeDocument(_ => ui.Post(Refresh));
    }

    partial void OnSelectedLevelChanged(LogLevelOption? value)
    {
        if (_syncing || value is null)
            return;

        _settings.SetAsync(LoggingSettings.MinimumLevel, value.Level).ObserveBackground();
    }

    partial void OnMaxFileSizeMbChanged(decimal? value)
    {
        if (_syncing || value is not { } number)
            return;

        var clamped = Math.Clamp((int)decimal.Round(number), 1, 100);
        _settings.SetAsync(LoggingSettings.MaxFileSizeMb, clamped).ObserveBackground();
    }

    partial void OnMaxRetainedFilesChanged(decimal? value)
    {
        if (_syncing || value is not { } number)
            return;

        var clamped = Math.Clamp((int)decimal.Round(number), 1, 50);
        _settings.SetAsync(LoggingSettings.MaxRetainedFiles, clamped).ObserveBackground();
    }

    [RelayCommand]
    private Task ToggleRedactionAsync() =>
        _settings.SetAsync(LoggingSettings.EnableRedaction, !EnableRedaction);

    [RelayCommand]
    private async Task CopyLogsPathAsync()
    {
        if (_clipboard is not null && HasLogsDirectoryPath)
            await _clipboard.WriteTextAsync(LogsDirectoryPath);
    }

    [RelayCommand]
    private void OpenLogsFolder()
    {
        if (_home?.PhysicalRoot is not { } root)
            return;

        var logsDir = Path.Combine(root, "logs");
        Directory.CreateDirectory(logsDir);
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = logsDir,
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private void Refresh()
    {
        _syncing = true;
        try
        {
            var level = _settings.Get(LoggingSettings.MinimumLevel);
            SelectedLevel = LevelOptions.FirstOrDefault(o => o.Level == level) ?? LevelOptions[2];
            MaxFileSizeMb = Math.Clamp(_settings.Get(LoggingSettings.MaxFileSizeMb), 1, 100);
            MaxRetainedFiles = Math.Clamp(_settings.Get(LoggingSettings.MaxRetainedFiles), 1, 50);
            EnableRedaction = _settings.Get(LoggingSettings.EnableRedaction);
        }
        finally
        {
            _syncing = false;
        }
    }

    public void Dispose() => _subscription.Dispose();
}
