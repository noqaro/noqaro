using System.Windows.Input;

namespace Noqaro.Extensibility;

public sealed record CommandSucceeded
{
    private CommandSucceeded() { }
    public static CommandSucceeded Instance { get; } = new();
}

public sealed record CommandUnknown(CommandId Id);

public sealed record CommandUnavailable(CommandId Id);

public sealed record CommandCanceled(CommandId Id);

public sealed record CommandFailed(CommandId Id, string ErrorMessage);

public union CommandResult(
    CommandSucceeded,
    CommandUnknown,
    CommandUnavailable,
    CommandCanceled,
    CommandFailed);

public interface ICommandBuilder
{
    ICommandBuilder Add(
        string localName,
        Func<IServiceProvider, ICommand> commandFactory,
        CommandOptions options);

    ICommandBuilder Add<TCommands>(
        string localName,
        Func<TCommands, ICommand> commandSelector,
        CommandOptions options)
        where TCommands : class;

    ICommandBuilder Add<TCommands>(Action<ICommandBuilder<TCommands>> configure)
        where TCommands : class;
}

public interface ICommandBuilder<out TTarget>
    where TTarget : class
{
    ICommandBuilder<TTarget> Add(
        string localName,
        Func<TTarget, ICommand> commandSelector,
        CommandOptions options);
}
