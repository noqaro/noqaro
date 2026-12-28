using System.Collections;
using System.Collections.Concurrent;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Editors;
using Noqaro.Workbench.Extensibility;
using Noqaro.Workbench.Features.Keyboard;
using Noqaro.Workbench.Shell.Threading;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Workspace;
using R3;

namespace Noqaro.Workbench.Shell.Chrome;

internal sealed class WorkbenchCommands : IDisposable
{
    private readonly CommandService _commands;
    private readonly IUiDispatcher _ui;
    private readonly ConcurrentDictionary<CommandId, IAsyncRelayCommand> _cache = new();
    private readonly ConcurrentDictionary<IAsyncRelayCommand, CommandId> _idByCommand = new();
    private readonly IDisposable _workbenchSubscription;
    private readonly IDisposable _editorContextSubscription;
    private readonly IDisposable _activeTabSubscription;
    private readonly IDisposable _workspaceSubscription;
    private readonly IDisposable _contributionSubscription;
    private readonly IDisposable _commandCanExecuteSubscription;

    public WorkbenchCommands(
        CommandService commands,
        WorkbenchStore workbench,
        WorkbenchTabHost editors,
        WorkspaceService workspace,
        ContributionRegistry contributions,
        IUiDispatcher ui)
    {
        _commands = commands;
        _ui = ui;
        _workbenchSubscription = workbench.State.Skip(1).Subscribe(_ => NotifyAllCanExecuteChanged());
        _editorContextSubscription = editors.Context.Skip(1).Subscribe(_ => NotifyAllCanExecuteChanged());
        _activeTabSubscription = editors.ActiveTab.Skip(1).Subscribe(_ => NotifyAllCanExecuteChanged());
        _workspaceSubscription = workspace.HostState.Skip(1).Subscribe(_ => NotifyAllCanExecuteChanged());
        _contributionSubscription = contributions.Subscribe(_ => NotifyAllCanExecuteChanged(), emitCurrent: false);
        _commandCanExecuteSubscription = commands.CanExecuteChanged.Subscribe(NotifyCommandCanExecuteChanged);
    }

    public ICommand this[string commandId] => Get(new CommandId(commandId));

    public IAsyncRelayCommand Get(CommandId commandId) =>
        _cache.GetOrAdd(commandId, id =>
        {
            var relay = new AsyncRelayCommand(
                ct => _commands.ExecuteAsync(id, ct),
                () => _commands.CanExecute(id));
            _idByCommand[relay] = id;
            return relay;
        });

    public void RefreshMenuItems(IEnumerable items, KeyMap? keyMap = null)
    {
        foreach (var item in items)
        {
            if (item is not MenuItem menuItem)
                continue;

            if (menuItem.Command is IRelayCommand command)
                command.NotifyCanExecuteChanged();

            if (keyMap is not null &&
                menuItem.Command is IAsyncRelayCommand asyncCommand &&
                _idByCommand.TryGetValue(asyncCommand, out var commandId))
            {
                menuItem.InputGesture = keyMap.ByCommand.TryGetValue(commandId, out var seq) &&
                                         AvaloniaKeyMapper.TryToKeyGesture(seq, out var gesture)
                    ? gesture
                    : null;
            }
        }
    }

    private void NotifyCommandCanExecuteChanged(CommandId commandId)
    {
        if (!_cache.TryGetValue(commandId, out var command))
            return;

        _ui.Post(command.NotifyCanExecuteChanged);
    }

    public void NotifyAllCanExecuteChanged()
    {
        if (_cache.IsEmpty)
            return;

        _ui.Post(() =>
        {
            foreach (var command in _cache.Values)
                command.NotifyCanExecuteChanged();
        });
    }

    public void Dispose()
    {
        _commandCanExecuteSubscription.Dispose();
        _workbenchSubscription.Dispose();
        _editorContextSubscription.Dispose();
        _activeTabSubscription.Dispose();
        _workspaceSubscription.Dispose();
        _contributionSubscription.Dispose();
    }
}

public sealed class WorkbenchCommandExtension(string commandId) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"Commands[{commandId}]") { Mode = BindingMode.OneTime };
}
