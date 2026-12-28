using System.Collections.Immutable;
using System.Threading.Channels;

namespace Noqaro.Workbench.Features.Terminal;

public sealed record TerminalProfile(
    string Id,
    string DisplayName,
    string Executable,
    ImmutableArray<string> Arguments,
    bool IsDefault = false,
    bool IsBuiltIn = true,
    string WorkingDirectory = "",
    ImmutableDictionary<string, string>? Environment = null,
    bool SuppressApplicationTitle = false)
{
    public ImmutableArray<string> EffectiveArguments => Arguments.IsDefault ? [] : Arguments;
    public ImmutableDictionary<string, string> EffectiveEnvironment => Environment ?? ImmutableDictionary<string, string>.Empty;
}

public sealed record TerminalStartOptions(
    TerminalProfile Profile,
    string WorkingDirectory,
    int InitialCols,
    int InitialRows);

public closed record TerminalProcessEvent;

public sealed record TerminalOutputReceived(ReadOnlyMemory<byte> Payload) : TerminalProcessEvent;

public sealed record TerminalProcessExited(int ExitCode) : TerminalProcessEvent;

public interface ITerminalProcess : IAsyncDisposable
{
    ChannelReader<TerminalProcessEvent> Events { get; }

    ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken ct = default);

    void Resize(int cols, int rows);
}
