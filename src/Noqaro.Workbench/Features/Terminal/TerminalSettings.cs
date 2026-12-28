using System.Collections.Immutable;
using Noqaro.Extensibility;
using Noqaro.Workbench.Runtime;

namespace Noqaro.Workbench.Features.Terminal;

public sealed record CustomTerminalProfile(
    string Id,
    string Name,
    string Executable,
    ImmutableArray<string> Arguments = default,
    string WorkingDirectory = "",
    ImmutableDictionary<string, string>? Environment = null,
    bool SuppressApplicationTitle = false)
{
    public ImmutableArray<string> EffectiveArguments => Arguments.IsDefault ? [] : Arguments;
    public ImmutableDictionary<string, string> EffectiveEnvironment => Environment ?? ImmutableDictionary<string, string>.Empty;

    public TerminalProfile ToTerminalProfile() => new(
        Id.Trim(),
        Name.Trim(),
        Executable.Trim(),
        EffectiveArguments,
        IsDefault: false,
        IsBuiltIn: false,
        WorkingDirectory: WorkingDirectory ?? string.Empty,
        Environment: EffectiveEnvironment,
        SuppressApplicationTitle: SuppressApplicationTitle);
}

public static class TerminalSettings
{
    private static ExtensionId Owner => HostContract.WorkbenchOwner;

    public static readonly Setting<string> DefaultProfileId = new(
        Owner,
        "terminal.default-profile",
        string.Empty);

    public static readonly Setting<ImmutableArray<CustomTerminalProfile>> CustomProfiles = new(
        Owner,
        "terminal.custom-profiles",
        []);

    public static readonly Setting<int> FontSize = new(
        Owner,
        "terminal.font-size",
        13);

    public static readonly Setting<int> Scrollback = new(
        Owner,
        "terminal.scrollback",
        5000);

    public static readonly Setting<bool> SmartCopy = new(
        Owner,
        "terminal.smart-copy",
        true);

    public static readonly Setting<bool> InterceptWorkbenchShortcuts = new(
        Owner,
        "terminal.intercept-workbench-shortcuts",
        true);
}
