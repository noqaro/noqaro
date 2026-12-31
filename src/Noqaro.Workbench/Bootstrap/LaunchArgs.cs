using System.Collections.Immutable;

namespace Noqaro.Workbench.Bootstrap;

internal sealed record LaunchArgs(
    string? HomePath,
    ImmutableArray<string> Targets)
{
    public static readonly LaunchArgs Empty = new(null, []);

    public static LaunchArgs Parse(ReadOnlySpan<string> args)
    {
        if (args.IsEmpty)
            return Empty;

        string? homePath = null;
        var targets = ImmutableArray.CreateBuilder<string>();
        var literalOnly = false;

        for (var i = 0; i < args.Length; i++)
        {
            var raw = args[i];
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var arg = raw.Trim();
            if (literalOnly)
            {
                targets.Add(arg);
                continue;
            }

            if (arg == "--")
            {
                literalOnly = true;
                continue;
            }

            if (arg.StartsWith("--home=", StringComparison.Ordinal))
            {
                var value = arg["--home=".Length..].Trim();
                if (value.Length > 0)
                    homePath = value;
                continue;
            }

            if (arg == "--home")
            {
                if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                    homePath = args[++i].Trim();
                continue;
            }

            if (arg.StartsWith("--", StringComparison.Ordinal))
                continue;

            targets.Add(arg);
        }

        return new LaunchArgs(homePath, targets.ToImmutable());
    }

    public ImmutableArray<string> ToRestartArgs() =>
        string.IsNullOrWhiteSpace(HomePath) ? [] : ["--home", HomePath];
}

internal sealed record NormalExit(int ExitCode);

internal sealed record RestartExit(ImmutableArray<string> Args);

internal union WorkbenchExit(NormalExit, RestartExit);
