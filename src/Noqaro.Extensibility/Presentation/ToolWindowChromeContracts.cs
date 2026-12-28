using System.Collections.Immutable;
using System.Windows.Input;
using Avalonia.Input;
using R3;

namespace Noqaro.Extensibility;

/// <summary>
/// Tool window chrome text: a <see cref="LocalizationKey"/> (re-translated when the active locale changes)
/// or a literal runtime <see cref="string"/>.
/// </summary>
public union ToolWindowText(LocalizationKey, string) : IEquatable<ToolWindowText>
{
    public bool Equals(ToolWindowText other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is ToolWindowText other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(ToolWindowText left, ToolWindowText right) => left.Equals(right);
    public static bool operator !=(ToolWindowText left, ToolWindowText right) => !left.Equals(right);
}

public sealed record ToolWindowTab(
    string Id,
    ToolWindowText Title,
    ToolWindowText? ToolTip = null,
    bool IsClosable = false,
    bool IsPinned = false,
    bool IsDirty = false);

public sealed record ToolWindowTitleHeader(ToolWindowText? Subtitle = null);

public sealed record ToolWindowTabsHeader(
    ImmutableArray<ToolWindowTab> Tabs,
    string? ActiveTabId = null,
    Action<string>? OnSelect = null,
    Action<string>? OnClose = null,
    ToolWindowCommandItem? AddTabAction = null)
{
    public ImmutableArray<ToolWindowTab> Tabs { get; init; } = Tabs.IsDefault ? [] : Tabs;
}

public union ToolWindowHeader(ToolWindowTitleHeader, ToolWindowTabsHeader) : IEquatable<ToolWindowHeader>
{
    public bool Equals(ToolWindowHeader other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is ToolWindowHeader other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(ToolWindowHeader left, ToolWindowHeader right) => left.Equals(right);
    public static bool operator !=(ToolWindowHeader left, ToolWindowHeader right) => !left.Equals(right);
}

/// <summary>Keyboard shortcut display hint (such as <c>"Ctrl+F"</c> or <c>"Alt+F1"</c>), validated on construction.</summary>
public sealed record ShortcutHint
{
    private readonly KeyGesture _gesture;

    public ShortcutHint(string gesture)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gesture);
        _gesture = KeyGesture.Parse(gesture);
        Value = gesture.Trim();
    }

    public string Value { get; }

    public bool Equals(ShortcutHint? other) =>
        other is not null && Equals(_gesture, other._gesture);

    public override int GetHashCode() => _gesture.GetHashCode();
    public override string ToString() => _gesture.ToString();

    public static implicit operator ShortcutHint(string gesture) => new(gesture);
}

public sealed class ToolWindowCommandItem
{
    private readonly Func<CancellationToken, Task>? _asyncInvoker;

    internal ToolWindowCommandItem(
        ToolWindowText title,
        ICommand command,
        IconSource icon,
        ShortcutHint? gestureHint,
        Func<CancellationToken, Task>? asyncInvoker = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        Title = title;
        Command = command;
        Icon = icon;
        GestureHint = gestureHint;
        _asyncInvoker = asyncInvoker;
    }

    public ToolWindowText Title { get; }
    public ICommand Command { get; }
    public IconSource Icon { get; }
    public ShortcutHint? GestureHint { get; }

    public Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        if (!Command.CanExecute(null))
            return Task.CompletedTask;

        if (_asyncInvoker is not null)
            return _asyncInvoker(cancellationToken);

        Command.Execute(null);
        return Task.CompletedTask;
    }
}

public sealed class ToolWindowToggleItem
{
    private static readonly ReadOnlyReactiveProperty<bool> AlwaysEnabled = new ReactiveProperty<bool>(true);
    private readonly Func<bool, CancellationToken, Task> _onToggle;

    internal ToolWindowToggleItem(
        ToolWindowText title,
        ReadOnlyReactiveProperty<bool> isChecked,
        Func<bool, CancellationToken, Task> onToggle,
        IconSource icon,
        ReadOnlyReactiveProperty<bool>? isEnabled,
        ShortcutHint? gestureHint)
    {
        ArgumentNullException.ThrowIfNull(isChecked);
        ArgumentNullException.ThrowIfNull(onToggle);
        Title = title;
        IsChecked = isChecked;
        _onToggle = onToggle;
        Icon = icon;
        IsEnabled = isEnabled ?? AlwaysEnabled;
        GestureHint = gestureHint;
    }

    public ToolWindowText Title { get; }
    public ReadOnlyReactiveProperty<bool> IsChecked { get; }
    public ReadOnlyReactiveProperty<bool> IsEnabled { get; }
    public IconSource Icon { get; }
    public ShortcutHint? GestureHint { get; }

    public Task ToggleAsync(bool isChecked, CancellationToken cancellationToken = default) =>
        IsEnabled.CurrentValue ? _onToggle(isChecked, cancellationToken) : Task.CompletedTask;
}

public sealed record ToolWindowSeparatorItem
{
    private ToolWindowSeparatorItem() { }
    public static ToolWindowSeparatorItem Instance { get; } = new();
}

public union ToolWindowToolbarItem(
    ToolWindowCommandItem,
    ToolWindowToggleItem) : IEquatable<ToolWindowToolbarItem>
{
    public bool Equals(ToolWindowToolbarItem other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is ToolWindowToolbarItem other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(ToolWindowToolbarItem left, ToolWindowToolbarItem right) => left.Equals(right);
    public static bool operator !=(ToolWindowToolbarItem left, ToolWindowToolbarItem right) => !left.Equals(right);
}

public union ToolWindowMenuItem(
    ToolWindowCommandItem,
    ToolWindowToggleItem,
    ToolWindowSeparatorItem) : IEquatable<ToolWindowMenuItem>
{
    public bool Equals(ToolWindowMenuItem other) => Equals(Value, other.Value);
    public override bool Equals(object? obj) => obj is ToolWindowMenuItem other && Equals(other);
    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
    public static bool operator ==(ToolWindowMenuItem left, ToolWindowMenuItem right) => left.Equals(right);
    public static bool operator !=(ToolWindowMenuItem left, ToolWindowMenuItem right) => !left.Equals(right);
}

public static class ToolWindowAction
{
    public static ToolWindowCommandItem Command(
        ToolWindowText title,
        ICommand command,
        IconSource icon = default,
        ShortcutHint? gestureHint = null) =>
        new(title, command, icon, gestureHint);

    public static ToolWindowCommandItem Command(
        ToolWindowText title,
        Action execute,
        IconSource icon = default,
        ReadOnlyReactiveProperty<bool>? canExecute = null,
        ShortcutHint? gestureHint = null)
    {
        ArgumentNullException.ThrowIfNull(execute);
        var cmd = new ReactiveDelegateCommand(_ =>
        {
            execute();
            return Task.CompletedTask;
        }, canExecute);
        return new ToolWindowCommandItem(title, cmd, icon, gestureHint, cmd.ExecuteAsync);
    }

    public static ToolWindowCommandItem Command(
        ToolWindowText title,
        Func<CancellationToken, Task> executeAsync,
        IconSource icon = default,
        ReadOnlyReactiveProperty<bool>? canExecute = null,
        ShortcutHint? gestureHint = null)
    {
        ArgumentNullException.ThrowIfNull(executeAsync);
        var cmd = new ReactiveDelegateCommand(executeAsync, canExecute);
        return new ToolWindowCommandItem(title, cmd, icon, gestureHint, cmd.ExecuteAsync);
    }

    public static ToolWindowToggleItem Toggle(
        ToolWindowText title,
        ReactiveProperty<bool> state,
        IconSource icon = default,
        ReadOnlyReactiveProperty<bool>? isEnabled = null,
        ShortcutHint? gestureHint = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new ToolWindowToggleItem(
            title,
            state,
            (next, _) =>
            {
                state.Value = next;
                return Task.CompletedTask;
            },
            icon,
            isEnabled,
            gestureHint);
    }

    public static ToolWindowToggleItem Toggle(
        ToolWindowText title,
        ReadOnlyReactiveProperty<bool> isChecked,
        Action<bool> onToggle,
        IconSource icon = default,
        ReadOnlyReactiveProperty<bool>? isEnabled = null,
        ShortcutHint? gestureHint = null)
    {
        ArgumentNullException.ThrowIfNull(onToggle);
        return new ToolWindowToggleItem(
            title,
            isChecked,
            (next, _) =>
            {
                onToggle(next);
                return Task.CompletedTask;
            },
            icon,
            isEnabled,
            gestureHint);
    }

    public static ToolWindowToggleItem Toggle(
        ToolWindowText title,
        ReadOnlyReactiveProperty<bool> isChecked,
        Func<bool, CancellationToken, Task> onToggleAsync,
        IconSource icon = default,
        ReadOnlyReactiveProperty<bool>? isEnabled = null,
        ShortcutHint? gestureHint = null) =>
        new(title, isChecked, onToggleAsync, icon, isEnabled, gestureHint);

    public static ToolWindowSeparatorItem Separator => ToolWindowSeparatorItem.Instance;

    private sealed class ReactiveDelegateCommand(
        Func<CancellationToken, Task> executeAsync,
        ReadOnlyReactiveProperty<bool>? canExecute) : ICommand
    {
        private readonly Lock _gate = new();
        private EventHandler? _handlers;
        private IDisposable? _subscription;

        public event EventHandler? CanExecuteChanged
        {
            add
            {
                if (canExecute is null || value is null)
                    return;

                lock (_gate)
                {
                    bool wasEmpty = _handlers is null;
                    _handlers += value;
                    if (wasEmpty)
                        _subscription = canExecute.Skip(1).Subscribe(_ => RaiseCanExecuteChanged());
                }
            }
            remove
            {
                if (canExecute is null || value is null)
                    return;

                lock (_gate)
                {
                    _handlers -= value;
                    if (_handlers is null)
                    {
                        _subscription?.Dispose();
                        _subscription = null;
                    }
                }
            }
        }

        public bool CanExecute(object? parameter) => canExecute?.CurrentValue ?? true;

        public void Execute(object? parameter)
        {
            if (CanExecute(parameter))
                _ = ExecuteAndReportAsync();

            async Task ExecuteAndReportAsync()
            {
                try
                {
                    await executeAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    ObservableSystem.GetUnhandledExceptionHandler().Invoke(ex);
                }
            }
        }

        public Task ExecuteAsync(CancellationToken ct) =>
            CanExecute(null) ? executeAsync(ct) : Task.CompletedTask;

        private void RaiseCanExecuteChanged()
        {
            EventHandler? snapshot;
            lock (_gate)
                snapshot = _handlers;
            snapshot?.Invoke(this, EventArgs.Empty);
        }
    }
}

public sealed class ToolWindowChrome
{
    private static readonly ToolWindowHeader DefaultHeader = new ToolWindowTitleHeader();

    private readonly ReactiveProperty<ToolWindowHeader> _header = new(DefaultHeader);
    private readonly ReactiveProperty<ImmutableArray<ToolWindowToolbarItem>> _actions = new([]);
    private readonly ReactiveProperty<ImmutableArray<ToolWindowMenuItem>> _overflowActions = new([]);
    private readonly ReactiveProperty<bool> _alwaysShowActions = new(false);

    public ReadOnlyReactiveProperty<ToolWindowHeader> Header => _header;
    public ReadOnlyReactiveProperty<ImmutableArray<ToolWindowToolbarItem>> Actions => _actions;
    public ReadOnlyReactiveProperty<ImmutableArray<ToolWindowMenuItem>> OverflowActions => _overflowActions;
    public ReadOnlyReactiveProperty<bool> AlwaysShowActions => _alwaysShowActions;

    public void SetHeader(ToolWindowHeader header) =>
        _header.Value = header.Value is null ? DefaultHeader : header;

    public void SetSubtitle(string? subtitle) =>
        _header.Value = string.IsNullOrWhiteSpace(subtitle)
            ? DefaultHeader
            : new ToolWindowTitleHeader(subtitle);

    public void SetSubtitle(ToolWindowText subtitle) =>
        _header.Value = subtitle.Value switch
        {
            null => DefaultHeader,
            string s when string.IsNullOrWhiteSpace(s) => DefaultHeader,
            _ => new ToolWindowTitleHeader(subtitle)
        };

    public void ClearSubtitle() =>
        _header.Value = DefaultHeader;

    public void SetTabs(
        ImmutableArray<ToolWindowTab> tabs,
        string? activeTabId = null,
        Action<string>? onSelect = null,
        Action<string>? onClose = null,
        ToolWindowCommandItem? addTabAction = null) =>
        _header.Value = new ToolWindowTabsHeader(
            tabs.IsDefault ? [] : tabs,
            activeTabId,
            onSelect,
            onClose,
            addTabAction);

    public void SelectTab(string? activeTabId)
    {
        if (_header.Value.Value is ToolWindowTabsHeader current &&
            !string.Equals(current.ActiveTabId, activeTabId, StringComparison.Ordinal))
        {
            _header.Value = current with { ActiveTabId = activeTabId };
        }
    }

    public void SetActions(params ReadOnlySpan<ToolWindowToolbarItem> actions) =>
        _actions.Value = [.. actions];

    public void SetOverflowActions(params ReadOnlySpan<ToolWindowMenuItem> items) =>
        _overflowActions.Value = [.. items];

    public void SetAlwaysShowActions(bool alwaysShow) =>
        _alwaysShowActions.Value = alwaysShow;
}
