using System.ComponentModel.DataAnnotations;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Noqaro.Extensibility;
using R3;

namespace Noqaro.Samples.WorkbenchViews;

public sealed class WorkbenchViewsOptions
{
    [Required, MaxLength(500)]
    public string DefaultNote { get; set; } = "Write quick notes here...";

    public bool ShowTimestamps { get; set; } = true;
}

[Extension(
    "samples.workbench-views",
    L10n.Keys.ExtName,
    Description = L10n.Keys.ExtDescription,
    Publisher = "Noqaro Samples",
    License = "MIT",
    HomepageUrl = "https://noqaro.com/docs/sdk",
    Support = "https://github.com/noqaro/noqaro/issues",
    ReadmePath = "README.md")]
public sealed class WorkbenchViewsExtension : NoqaroExtension
{
    public override void Configure(IExtensionApplicationBuilder builder)
    {
        builder.AddSettingsOptions<WorkbenchViewsOptions>("preferences")
            .ValidateDataAnnotations();

        builder
            .AddSettingsPage<ViewsSettingsViewModel, ViewsSettingsView>("preferences", new SettingsPageOptions
            {
                Title = L10n.PagePreferences,
                Description = L10n.PagePreferencesDescription
            })
            .AddToolWindow<ScratchpadViewModel, ScratchpadView>("scratchpad", new ToolWindowOptions
            {
                Title = L10n.TwScratchpad,
                Location = ToolWindowLocation.Right,
                Description = L10n.TwScratchpadDescription,
                Icon = IntellijIcons.General.Edit,
                Order = 50
            })
            .AddViewTab<OverviewViewModel, OverviewViewTabView>("overview", new ViewTabOptions
            {
                Title = L10n.TabOverview,
                Icon = IntellijIcons.General.Layout
            });

        builder.Commands
            .Add(
                "open-overview",
                sp => new AsyncRelayCommand(() => sp.GetRequiredService<IViewTabs>().OpenAsync<OverviewViewModel>()),
                new CommandOptions { Title = L10n.CmdOpenOverview })
            .Add(
                "show-scratchpad",
                sp => new RelayCommand(() => sp.GetRequiredService<IToolWindows>().Show<ScratchpadViewModel>()),
                new CommandOptions { Title = L10n.CmdShowScratchpad });
    }
}

public sealed partial class ViewsSettingsViewModel : ObservableObject, ISettingsPage, IDisposable
{
    private readonly IWritableOptions<WorkbenchViewsOptions> _options;
    private readonly ILocalization _loc;
    private readonly TimeProvider _time;
    private readonly IDisposable? _changeSub;

    [ObservableProperty]
    public partial string DefaultNote { get; set; }

    [ObservableProperty]
    public partial bool ShowTimestamps { get; set; }

    [ObservableProperty]
    public partial string? StatusText { get; private set; }

    public ViewsSettingsViewModel(IWritableOptions<WorkbenchViewsOptions> options, ILocalization loc, TimeProvider time)
    {
        _options = options;
        _loc = loc;
        _time = time;
        DefaultNote = options.CurrentValue.DefaultNote;
        ShowTimestamps = options.CurrentValue.ShowTimestamps;

        _changeSub = options.OnChange(next =>
        {
            DefaultNote = next.DefaultNote;
            ShowTimestamps = next.ShowTimestamps;
        });
    }

    [RelayCommand]
    private async Task SaveAsync(CancellationToken ct)
    {
        await _options.UpdateAsync(o =>
        {
            o.DefaultNote = DefaultNote ?? string.Empty;
            o.ShowTimestamps = ShowTimestamps;
        }, ct);
        StatusText = _loc.PrefSaved(_time.GetLocalNow().ToString("T", _loc.Culture.CurrentValue));
    }

    [RelayCommand]
    private async Task ResetAsync(CancellationToken ct)
    {
        await _options.ResetAsync(ct);
        var fresh = _options.CurrentValue;
        DefaultNote = fresh.DefaultNote;
        ShowTimestamps = fresh.ShowTimestamps;
        StatusText = _loc.PrefResetDone;
    }

    public void Dispose() => _changeSub?.Dispose();
}

public sealed partial class ScratchpadViewModel : ObservableObject, IToolWindow, IDisposable
{
    private readonly IToolWindowContext _context;
    private readonly IWritableOptions<WorkbenchViewsOptions> _options;
    private readonly IViewTabs _viewTabs;
    private readonly IDialogs _dialogs;
    private readonly ILocalization _loc;
    private readonly TimeProvider _time;
    private readonly CompositeDisposable _disposables = new();
    private readonly ReactiveProperty<ScratchpadState> _state;
    private bool _syncing;

    [ObservableProperty]
    public partial string Text { get; set; }

    public ScratchpadViewModel(
        IToolWindowContext context,
        IWritableOptions<WorkbenchViewsOptions> options,
        IViewTabs viewTabs,
        IDialogs dialogs,
        ILocalization loc,
        TimeProvider time)
    {
        _context = context;
        _options = options;
        _viewTabs = viewTabs;
        _dialogs = dialogs;
        _loc = loc;
        _time = time;

        var initial = options.CurrentValue;
        Text = initial.DefaultNote;
        _state = new ReactiveProperty<ScratchpadState>(new ScratchpadState(
            initial.DefaultNote,
            EntryCount: 0,
            initial.ShowTimestamps)).AddTo(_disposables);

        var showTimestamps = _state
            .Select(static s => s.ShowTimestamps)
            .ToReadOnlyReactiveProperty(initial.ShowTimestamps)
            .AddTo(_disposables);

        _context.Chrome.SetActions(
            ToolWindowAction.Toggle(
                L10n.TwActionTimestamps,
                showTimestamps,
                (_, ct) => DispatchAsync(new ScratchpadIntent.ToggleTimestamps(), ct),
                IntellijIcons.General.History),
            ToolWindowAction.Command(
                L10n.TwActionOverview,
                _ => _viewTabs.OpenAsync<OverviewViewModel>(),
                IntellijIcons.General.Layout));

        _context.Chrome.SetOverflowActions(
            ToolWindowAction.Command(
                L10n.TwActionPreview,
                _ => ShowPreviewDialogAsync(),
                IntellijIcons.Actions.Preview),
            ToolWindowAction.Separator,
            ToolWindowAction.Command(
                L10n.TwActionClear,
                () => Dispatch(new ScratchpadIntent.Clear()),
                IntellijIcons.General.Delete));

        _state.Select(static s => s.EntryCount)
            .DistinctUntilChanged()
            .Subscribe(UpdateSubtitle)
            .AddTo(_disposables);
        _loc.Culture.Skip(1).Subscribe(_ => UpdateSubtitle(_state.Value.EntryCount)).AddTo(_disposables);

        _state.Select(static s => s.Text).DistinctUntilChanged().Subscribe(text =>
        {
            if (Text == text)
                return;

            _syncing = true;
            try
            {
                Text = text;
            }
            finally
            {
                _syncing = false;
            }
        }).AddTo(_disposables);

        options.OnChange(next => Dispatch(new ScratchpadIntent.SyncTimestamps(next.ShowTimestamps)))?
            .AddTo(_disposables);
    }

    partial void OnTextChanged(string value)
    {
        if (!_syncing)
            Dispatch(new ScratchpadIntent.SetText(value ?? string.Empty));
    }

    [RelayCommand]
    private void AppendEntry() =>
        Dispatch(new ScratchpadIntent.AppendEntry(_loc.TwEntryText, _time.GetLocalNow(), _loc.Culture.CurrentValue));

    public void Dispose() => _disposables.Dispose();

    private void Dispatch(ScratchpadIntent intent)
    {
        var (next, _) = ScratchpadDecider.Decide(_state.Value, intent);
        _state.Value = next;
    }

    private async Task DispatchAsync(ScratchpadIntent intent, CancellationToken ct = default)
    {
        var (next, effects) = ScratchpadDecider.Decide(_state.Value, intent);
        _state.Value = next;

        foreach (var effect in effects)
        {
            switch (effect)
            {
                case ScratchpadEffect.PersistShowTimestamps(var show):
                    await _options.UpdateAsync(o => o.ShowTimestamps = show, ct);
                    break;
            }
        }
    }

    private void UpdateSubtitle(int entryCount) =>
        _context.Chrome.SetSubtitle(entryCount > 0 ? _loc.TwSubtitle(entryCount) : null);

    private Task ShowPreviewDialogAsync()
    {
        var text = string.IsNullOrWhiteSpace(_state.Value.Text)
            ? _loc.TwPreviewEmpty
            : _state.Value.Text;

        var content = new ScrollViewer
        {
            MaxHeight = 320,
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }
        };

        return _dialogs.ShowContentAsync(_loc.TwPreviewTitle, content);
    }
}

public sealed partial class OverviewViewModel : ObservableObject, IViewTab
{
    private readonly IOptionsMonitor<WorkbenchViewsOptions> _options;
    private readonly ILocalization _loc;
    private readonly CompositeDisposable _disposables = new();

    [ObservableProperty]
    public partial string DefaultNote { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string TimestampsText { get; private set; } = string.Empty;

    public OverviewViewModel(IOptionsMonitor<WorkbenchViewsOptions> options, ILocalization loc)
    {
        _options = options;
        _loc = loc;

        options.OnChange(_ => Refresh())?.AddTo(_disposables);
        loc.Culture.Skip(1).Subscribe(_ => Refresh()).AddTo(_disposables);
        Refresh();
    }

    private void Refresh()
    {
        var current = _options.CurrentValue;
        DefaultNote = current.DefaultNote;
        TimestampsText = current.ShowTimestamps ? _loc.TabOverviewEnabled : _loc.TabOverviewDisabled;
    }

    public ValueTask DisposeAsync()
    {
        _disposables.Dispose();
        return ValueTask.CompletedTask;
    }
}
