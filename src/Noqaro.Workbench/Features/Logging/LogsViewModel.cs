using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Noqaro.Controls.Editor;
using Noqaro.Extensibility;
using Noqaro.Text;
using Noqaro.Workbench.Features.TextEditor;
using Noqaro.Workbench.FileSystem;
using Noqaro.Workbench.Home;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Pickers;
using Noqaro.Workbench.Shell.Threading;
using R3;
using Zio;

namespace Noqaro.Workbench.Features.Logging;

internal sealed record LogArchiveOption(UPath? Path, string Label)
{
    public bool IsLive => Path is null;
}

internal sealed record LogSourceOption(string? SourceId, string Label);

internal sealed partial class LogsViewModel : ViewModelBase, IToolWindow, IInitialize, IDisposable
{
    private readonly WorkbenchLogService _logService;
    private readonly LogArchiveReader _archiveReader;
    private readonly IPathPickerService _pathPicker;
    private readonly FileSystemRegistry _fileSystems;
    private readonly INotifications _notifications;
    private readonly ILocalization _localization;
    private readonly IUiDispatcher _ui;
    private readonly AppHome? _home;
    private readonly IDisposable _liveSubscription;
    private readonly Lock _pendingGate = new();
    private readonly List<LogRecord> _pendingLiveRecords = [];

    private List<LogRecord> _allRecords = [];
    private List<LogRecord> _filteredRecords = [];
    private bool _flushScheduled;
    private bool _syncing;
    private int _disposed;

    public EditorSession EditorSession { get; }
    public EditorViewOptions EditorOptions { get; } = EditorViewOptions.Default with
    {
        FontSize = 12.5,
        HighlightActiveLine = false,
        ShowIndentGuides = false
    };

    public ObservableCollection<LogArchiveOption> ArchiveOptions { get; } = [];
    public ObservableCollection<LogSourceOption> SourceOptions { get; } = [];

    [ObservableProperty]
    public partial LogArchiveOption? SelectedArchive { get; set; }

    [ObservableProperty]
    public partial LogSourceOption? SelectedSource { get; set; }

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowDebug { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowInfo { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowWarning { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowError { get; set; } = true;

    [ObservableProperty]
    public partial int DebugCount { get; private set; }

    [ObservableProperty]
    public partial int InfoCount { get; private set; }

    [ObservableProperty]
    public partial int WarningCount { get; private set; }

    [ObservableProperty]
    public partial int ErrorCount { get; private set; }

    [ObservableProperty]
    public partial bool FollowTail { get; set; } = true;

    public bool CanOpenLogsFolder => _home?.PhysicalRoot is not null;

    public LogsViewModel(
        WorkbenchLogService logService,
        LogArchiveReader archiveReader,
        IPathPickerService pathPicker,
        FileSystemRegistry fileSystems,
        INotifications notifications,
        ILocalization localization,
        IUiDispatcher ui,
        AppHome? home = null)
        : base(localization, ui)
    {
        _logService = logService;
        _archiveReader = archiveReader;
        _pathPicker = pathPicker;
        _fileSystems = fileSystems;
        _notifications = notifications;
        _localization = localization;
        _ui = ui;
        _home = home;

        EditorSession = EditorSession.Create(new ReplicaId(1), Rope.Empty, LineEnding.Lf);
        EditorSession.IsReadOnly = true;

        LoadLiveSnapshot();

        _liveSubscription = _logService.Entries.Subscribe(OnLiveEntryReceived);
    }

    public Task InitializeAsync(CancellationToken cancellationToken) => RefreshArchiveOptionsAsync(cancellationToken);

    protected override void OnLocaleChanged()
    {
        _syncing = true;
        try
        {
            if (ArchiveOptions.Count > 0 && ArchiveOptions[0].IsLive)
            {
                var wasSelected = SelectedArchive?.IsLive == true;
                ArchiveOptions[0] = new LogArchiveOption(null, _localization[L10n.LogsArchiveLive]);
                if (wasSelected)
                    SelectedArchive = ArchiveOptions[0];
            }

            if (SourceOptions.Count > 0 && SourceOptions[0].SourceId is null)
            {
                var wasAll = SelectedSource?.SourceId is null;
                SourceOptions[0] = new LogSourceOption(null, _localization[L10n.LogsSourceAll]);
                if (wasAll)
                    SelectedSource = SourceOptions[0];
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    partial void OnSelectedArchiveChanged(LogArchiveOption? value)
    {
        if (_syncing || value is null)
            return;

        if (value.IsLive)
            LoadLiveSnapshot();
        else
            LoadArchiveAsync(value.Path!.Value).ObserveBackground();
    }

    partial void OnSelectedSourceChanged(LogSourceOption? value)
    {
        if (!_syncing)
            RebuildFilteredView();
    }

    partial void OnFilterTextChanged(string value)
    {
        if (!_syncing)
            RebuildFilteredView();
    }

    partial void OnShowDebugChanged(bool value)
    {
        if (!_syncing)
            RebuildFilteredView();
    }

    partial void OnShowInfoChanged(bool value)
    {
        if (!_syncing)
            RebuildFilteredView();
    }

    partial void OnShowWarningChanged(bool value)
    {
        if (!_syncing)
            RebuildFilteredView();
    }

    partial void OnShowErrorChanged(bool value)
    {
        if (!_syncing)
            RebuildFilteredView();
    }

    partial void OnFollowTailChanged(bool value)
    {
        if (value)
            ScrollToEnd();
    }

    [RelayCommand]
    private void OpenFind() => EditorSession.OpenSearch(expandReplace: false);

    [RelayCommand]
    private async Task RefreshArchivesAsync()
    {
        await RefreshArchiveOptionsAsync(CancellationToken.None).ConfigureAwait(true);
        if (SelectedArchive is { IsLive: true })
            LoadLiveSnapshot();
        else if (SelectedArchive is { Path: { } path })
            LoadArchiveAsync(path).ObserveBackground();
    }

    [RelayCommand]
    private void ClearView()
    {
        if (SelectedArchive?.IsLive != true)
            return;

        _logService.ClearLiveBuffer();
        _allRecords.Clear();
        RebuildFilteredView();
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

    [RelayCommand]
    private async Task ExportAsync(CancellationToken ct)
    {
        var defaultName = SelectedArchive is { IsLive: false, Path: { } p }
            ? p.GetName()
            : $"noqaro-logs-{DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.jsonl";

        var picked = await _pathPicker.PickAsync(new PathPickerRequest(
            _localization[L10n.LogsExportTitle],
            new SaveFile(ResourceUri.File(UPath.Root / defaultName)),
            ConfirmText: _localization[L10n.CommonSave]));

        if (picked is not { } destination)
            return;

        if (_fileSystems.TryGet(destination.Scheme) is not { } fs)
            return;

        var snapshot = _filteredRecords.ToArray();
        try
        {
            await using var stream = await fs.OpenFileAsync(destination.Path, FileMode.Create, FileAccess.Write, FileShare.Read, ct).ConfigureAwait(false);
            if (destination.Path.FullName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            {
                await LogArchiveReader.ExportAsJsonlAsync(snapshot, stream, ct).ConfigureAwait(false);
            }
            else
            {
                var formatted = LogTextFormatter.Format(snapshot);
                var bytes = Encoding.UTF8.GetBytes(formatted.Text);
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _notifications.Post(_localization[L10n.LogsExportTitle], ex.Message, NotificationSeverity.Error);
        }
    }

    private void OnLiveEntryReceived(LogRecord record)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        bool schedule = false;
        lock (_pendingGate)
        {
            _pendingLiveRecords.Add(record);
            if (!_flushScheduled)
            {
                _flushScheduled = true;
                schedule = true;
            }
        }

        if (schedule)
            _ui.Post(FlushPendingLiveEntries);
    }

    private void FlushPendingLiveEntries()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        LogRecord[] batch;
        lock (_pendingGate)
        {
            _flushScheduled = false;
            if (_pendingLiveRecords.Count == 0)
                return;

            batch = [.. _pendingLiveRecords];
            _pendingLiveRecords.Clear();
        }

        if (SelectedArchive?.IsLive != true)
            return;

        _allRecords.AddRange(batch);
        if (_allRecords.Count > WorkbenchLogService.DefaultRingBufferCapacity)
            _allRecords.RemoveRange(0, _allRecords.Count - WorkbenchLogService.DefaultRingBufferCapacity);

        EnsureSourceOptions(_allRecords);
        RebuildFilteredView();
    }

    private async Task RefreshArchiveOptionsAsync(CancellationToken ct)
    {
        var archives = await _archiveReader.ListArchivesAsync(ct).ConfigureAwait(true);
        _syncing = true;
        try
        {
            var previousPath = SelectedArchive?.Path;
            ArchiveOptions.Clear();
            ArchiveOptions.Add(new LogArchiveOption(null, _localization[L10n.LogsArchiveLive]));

            foreach (var archive in archives)
            {
                var kb = Math.Max(1, (archive.SizeBytes + 1023) / 1024);
                ArchiveOptions.Add(new LogArchiveOption(archive.Path, $"{archive.FileName} ({kb} KB)"));
            }

            SelectedArchive = previousPath is { } p
                ? ArchiveOptions.FirstOrDefault(o => o.Path == p) ?? ArchiveOptions[0]
                : ArchiveOptions[0];
        }
        finally
        {
            _syncing = false;
        }
    }

    private void LoadLiveSnapshot()
    {
        _allRecords = [.. _logService.GetSnapshot()];
        EnsureSourceOptions(_allRecords);
        RebuildFilteredView();
    }

    private async Task LoadArchiveAsync(UPath path)
    {
        var loaded = await _archiveReader.ReadArchiveAsync(path);
        await _ui.InvokeAsync(() =>
        {
            if (Volatile.Read(ref _disposed) != 0 || SelectedArchive?.Path != path)
                return;

            _allRecords = [.. loaded];
            EnsureSourceOptions(_allRecords);
            RebuildFilteredView();
        });
    }

    private void EnsureSourceOptions(List<LogRecord> records)
    {
        _syncing = true;
        try
        {
            var currentSource = SelectedSource?.SourceId;
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var opt in SourceOptions)
            {
                if (opt.SourceId is not null)
                    known.Add(opt.SourceId);
            }

            if (SourceOptions.Count == 0)
                SourceOptions.Add(new LogSourceOption(null, _localization[L10n.LogsSourceAll]));

            foreach (var r in records)
            {
                if (known.Add(r.Source))
                    SourceOptions.Add(new LogSourceOption(r.Source, r.Source));
            }

            SelectedSource = currentSource is null
                ? SourceOptions[0]
                : SourceOptions.FirstOrDefault(o => string.Equals(o.SourceId, currentSource, StringComparison.OrdinalIgnoreCase))
                  ?? SourceOptions[0];
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RebuildFilteredView()
    {
        var sourceFilter = SelectedSource?.SourceId;
        var query = FilterText.Trim();

        int dbg = 0, inf = 0, wrn = 0, err = 0;
        var filtered = new List<LogRecord>(_allRecords.Count);

        foreach (var record in _allRecords)
        {
            if (sourceFilter is not null && !string.Equals(record.Source, sourceFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            switch (record.Level)
            {
                case LogLevel.Trace:
                case LogLevel.Debug:
                    dbg++;
                    if (!ShowDebug) continue;
                    break;
                case LogLevel.Information:
                    inf++;
                    if (!ShowInfo) continue;
                    break;
                case LogLevel.Warning:
                    wrn++;
                    if (!ShowWarning) continue;
                    break;
                case LogLevel.Error:
                case LogLevel.Critical:
                    err++;
                    if (!ShowError) continue;
                    break;
            }

            if (query.Length > 0 && !MatchesQuery(record, query))
                continue;

            filtered.Add(record);
        }

        DebugCount = dbg;
        InfoCount = inf;
        WarningCount = wrn;
        ErrorCount = err;
        _filteredRecords = filtered;

        var formatted = LogTextFormatter.Format(filtered);
        var targetRope = Rope.FromChars(formatted.Text);
        var transition = EditorSession.Document.Edit(snap => ChangeSet.Minimal(snap.Text, targetRope));

        DocumentSnapshot currentSnap = transition.Current;
        EditorSession.Document.SetStyleLayer(LayerKey<StyleSpan>.Syntax, currentSnap.Bind(formatted.StyleSpans));
        EditorSession.Document.SetFoldRegions(currentSnap.Bind(formatted.FoldRegions));
        EditorSession.SetLineHighlights(currentSnap.Bind(formatted.LineHighlights));

        if (FollowTail && SelectedArchive?.IsLive == true)
            ScrollToEnd();
    }

    private void ScrollToEnd()
    {
        var primary = EditorSession.State.CurrentValue.Selections.Primary;
        if (primary.Anchor != primary.Head)
            return;

        var text = EditorSession.Document.Current.Text;
        var lastLineStart = text.ToByteOffset(new TextPosition(Math.Max(0, text.LineCount - 1), 0));
        EditorSession.Execute(new SetSelections(SelectionSet.Single(new SelectionRange(lastLineStart, lastLineStart))));
    }

    private static bool MatchesQuery(LogRecord record, string query)
    {
        if (record.Message.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            record.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            record.Source.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (record.Exception is not null && record.Exception.Contains(query, StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var prop in record.Properties)
        {
            if (prop.Key.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                prop.Value.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _liveSubscription.Dispose();
        EditorSession.Dispose();
    }
}
