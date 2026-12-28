using System.Collections.Immutable;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Threading;
using R3;
using Zio;

namespace Noqaro.Workbench.Features.Diagnostics;

public sealed class ProblemItemViewModel
{
    public ProblemItemViewModel(
        DiagnosticEntry entry,
        Action<ProblemItemViewModel> navigate,
        Func<ProblemItemViewModel, Task> applyFix)
    {
        Entry = entry;
        var d = entry.Diagnostic;
        Code = d.Code;
        Message = d.Message;
        Severity = d.Severity;
        SourceLabel = entry.SourceId.Value;

        string fileName = d.Resource.IsInitialized ? d.Resource.Path.GetName() : string.Empty;
        if (string.IsNullOrEmpty(fileName))
            fileName = d.Resource.ToString();
        ResourceLabel = string.IsNullOrWhiteSpace(d.LocationDetail)
            ? fileName
            : $"{fileName} ({d.LocationDetail})";

        Icon = d.Severity switch
        {
            DiagnosticSeverity.Error => IntellijIcons.Status.Error,
            DiagnosticSeverity.Warning => IntellijIcons.Status.Warning,
            _ => IntellijIcons.Status.Info
        };

        Fix = d.Fix;
        NavigateCommand = new RelayCommand(() => navigate(this));
        ApplyFixCommand = new AsyncRelayCommand(() => applyFix(this), () => Fix is not null);
    }

    public DiagnosticEntry Entry { get; }
    public string Code { get; }
    public string Message { get; }
    public DiagnosticSeverity Severity { get; }
    public string SourceLabel { get; }
    public string ResourceLabel { get; }
    public IconSource Icon { get; }
    public DiagnosticAction? Fix { get; }
    public bool HasFix => Fix is not null;
    public string FixTitle => Fix?.Title ?? string.Empty;
    public IRelayCommand NavigateCommand { get; }
    public IAsyncRelayCommand ApplyFixCommand { get; }
}

public sealed partial class ProblemsViewModel : ViewModelBase, IToolWindow, IDisposable
{
    private readonly IDiagnostics _diagnostics;
    private readonly IEditors _editors;
    private readonly CommandService? _commandService;
    private readonly IUiDispatcher _ui;
    private readonly IDisposable _subscription;
    private ImmutableArray<DiagnosticEntry> _rawEntries = [];
    private bool _disposed;

    public ProblemsViewModel(
        IDiagnostics diagnostics,
        IEditors editors,
        ILocalization localization,
        IUiDispatcher ui,
        CommandService? commandService = null)
        : base(localization, ui)
    {
        _diagnostics = diagnostics;
        _editors = editors;
        _commandService = commandService;
        _ui = ui;

        _subscription = _diagnostics.All.Subscribe(entries =>
            _ui.Post(() =>
            {
                _rawEntries = entries;
                RebuildList();
            }));
    }

    public ObservableCollection<ProblemItemViewModel> Items { get; } = [];
    public IconSource ErrorIcon => IntellijIcons.Status.Error;
    public IconSource WarningIcon => IntellijIcons.Status.Warning;
    public IconSource InfoIcon => IntellijIcons.Status.Info;

    [ObservableProperty]
    public partial ProblemItemViewModel? SelectedItem { get; set; }

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowErrors { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowWarnings { get; set; } = true;

    [ObservableProperty]
    public partial bool ShowInfo { get; set; } = true;

    [ObservableProperty]
    public partial int ErrorCount { get; private set; }

    [ObservableProperty]
    public partial int WarningCount { get; private set; }

    [ObservableProperty]
    public partial int InfoCount { get; private set; }

    [ObservableProperty]
    public partial bool HasItems { get; private set; }

    partial void OnFilterTextChanged(string value) => RebuildList();
    partial void OnShowErrorsChanged(bool value) => RebuildList();
    partial void OnShowWarningsChanged(bool value) => RebuildList();
    partial void OnShowInfoChanged(bool value) => RebuildList();

    public void ActivateItem(ProblemItemViewModel? item)
    {
        if (_disposed || item is null || !item.Entry.Resource.IsInitialized)
            return;

        _editors.OpenAsync(item.Entry.Resource).ObserveBackground();
    }

    public async Task ApplyFixAsync(ProblemItemViewModel? item)
    {
        if (_disposed || item?.Fix is not { } fix || _commandService is null)
            return;

        await _commandService.ExecuteAsync(fix.CommandId).ConfigureAwait(true);
    }

    private void RebuildList()
    {
        if (_disposed)
            return;

        int errors = 0;
        int warnings = 0;
        int infos = 0;
        foreach (var e in _rawEntries)
        {
            switch (e.Diagnostic.Severity)
            {
                case DiagnosticSeverity.Error: errors++; break;
                case DiagnosticSeverity.Warning: warnings++; break;
                default: infos++; break;
            }
        }

        ErrorCount = errors;
        WarningCount = warnings;
        InfoCount = infos;

        Items.Clear();
        string query = FilterText.Trim();
        bool hasQuery = !string.IsNullOrEmpty(query);

        foreach (var entry in _rawEntries)
        {
            bool sevAllowed = entry.Diagnostic.Severity switch
            {
                DiagnosticSeverity.Error => ShowErrors,
                DiagnosticSeverity.Warning => ShowWarnings,
                _ => ShowInfo
            };
            if (!sevAllowed)
                continue;

            if (hasQuery &&
                !entry.Diagnostic.Message.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !entry.Diagnostic.Code.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !entry.Resource.ToString().Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Items.Add(new ProblemItemViewModel(entry, ActivateItem, ApplyFixAsync));
        }

        HasItems = Items.Count > 0;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _subscription.Dispose();
    }
}
