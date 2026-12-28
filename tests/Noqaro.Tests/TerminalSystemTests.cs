using System.Collections.Immutable;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Features.Settings;
using Noqaro.Workbench.Features.Terminal;
using Noqaro.Workbench.Runtime;
using Xunit;

namespace Noqaro.Tests;

public sealed class TerminalSystemTests
{
    private static KeyMap BuildTestKeyMap()
    {
        var bindings = ImmutableDictionary<CommandId, KeySequence>.Empty
            .Add(new CommandId($"{HostContract.WorkbenchOwnerId}/command-palette"), new KeySequence(new KeyChord(InputModifiers.Control | InputModifiers.Shift, InputKey.P)))
            .Add(new CommandId($"{HostContract.WorkbenchOwnerId}/view.focus-next-pane"), new KeySequence(new KeyChord(InputModifiers.None, InputKey.F6)))
            .Add(new CommandId($"{HostContract.WorkbenchOwnerId}/terminal.toggle"), new KeySequence(new KeyChord(InputModifiers.Control, InputKey.Grave)))
            .Add(new CommandId($"{HostContract.WorkbenchOwnerId}/settings.open"), new KeySequence(new KeyChord(InputModifiers.Control, InputKey.Comma)))
            .Add(new CommandId($"{HostContract.WorkbenchOwnerId}/quick-open"), new KeySequence(new KeyChord(InputModifiers.Control, InputKey.P)))
            .Add(new CommandId($"{HostContract.WorkbenchOwnerId}/document.save"), new KeySequence(new KeyChord(InputModifiers.Control, InputKey.S)));

        return (KeyMap)KeyMap.Build(1, bindings, new HashSet<KeyChord>()).Value!;
    }

    [Fact]
    public void ShortcutPolicy_SingleCtrlLetters_AlwaysPassToShell()
    {
        var map = BuildTestKeyMap();

        Assert.False(TerminalShortcutPolicy.ShouldInterceptWorkbenchCommand(
            map, new KeyChord(InputModifiers.Control, InputKey.P), interceptWorkbenchShortcuts: true));
        Assert.False(TerminalShortcutPolicy.ShouldInterceptWorkbenchCommand(
            map, new KeyChord(InputModifiers.Control, InputKey.S), interceptWorkbenchShortcuts: true));
        Assert.False(TerminalShortcutPolicy.ShouldInterceptWorkbenchCommand(
            map, new KeyChord(InputModifiers.Control, InputKey.C), interceptWorkbenchShortcuts: true));
        Assert.False(TerminalShortcutPolicy.ShouldInterceptWorkbenchCommand(
            map, new KeyChord(InputModifiers.Control, InputKey.D), interceptWorkbenchShortcuts: true));
    }

    [Fact]
    public void ShortcutPolicy_AlwaysReserved_InterceptedEvenWhenDisabled()
    {
        var map = BuildTestKeyMap();

        Assert.True(TerminalShortcutPolicy.ShouldInterceptWorkbenchCommand(
            map, new KeyChord(InputModifiers.Control | InputModifiers.Shift, InputKey.P), interceptWorkbenchShortcuts: false));
        Assert.True(TerminalShortcutPolicy.ShouldInterceptWorkbenchCommand(
            map, new KeyChord(InputModifiers.None, InputKey.F6), interceptWorkbenchShortcuts: false));
    }

    [Fact]
    public void ShortcutPolicy_WorkbenchReserved_RespectsToggle()
    {
        var map = BuildTestKeyMap();
        var toggleChord = new KeyChord(InputModifiers.Control, InputKey.Grave);
        var settingsChord = new KeyChord(InputModifiers.Control, InputKey.Comma);

        Assert.True(TerminalShortcutPolicy.ShouldInterceptWorkbenchCommand(map, toggleChord, interceptWorkbenchShortcuts: true));
        Assert.True(TerminalShortcutPolicy.ShouldInterceptWorkbenchCommand(map, settingsChord, interceptWorkbenchShortcuts: true));

        Assert.False(TerminalShortcutPolicy.ShouldInterceptWorkbenchCommand(map, toggleChord, interceptWorkbenchShortcuts: false));
        Assert.False(TerminalShortcutPolicy.ShouldInterceptWorkbenchCommand(map, settingsChord, interceptWorkbenchShortcuts: false));
    }

    [Fact]
    public void ConPtyEnvironmentBlock_MergesOverridesAndDoubleNullTerminates()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            return;

        var baseEnv = new Dictionary<string, string>
        {
            ["PATH"] = @"C:\Windows",
            ["FOO"] = "old",
        };
        var overrides = new Dictionary<string, string>
        {
            ["foo"] = "new",
            ["BAR"] = "123",
        };

        var block = WindowsConPtyTerminalProcess.BuildUnicodeEnvironmentBlock(overrides, baseEnv);

        Assert.EndsWith("\0\0", block, StringComparison.Ordinal);
        var entries = block.TrimEnd('\0').Split('\0');
        Assert.Equal(["BAR=123", "FOO=new", @"PATH=C:\Windows"], entries);
    }

    [Fact]
    public void TerminalSettingsParsers_HandleQuotesAndEnvironmentLines()
    {
        var args = TerminalSettingsViewModel.ParseArguments("--login -c \"echo hello world\" -i");
        Assert.Equal(["--login", "-c", "echo hello world", "-i"], args);

        var env = TerminalSettingsViewModel.ParseEnvironment("DOTNET_CLI_TELEMETRY_OPTOUT=1\nCONN=Host=localhost;Port=5432\ninvalidline\n");
        Assert.Equal(2, env.Count);
        Assert.Equal("1", env["DOTNET_CLI_TELEMETRY_OPTOUT"]);
        Assert.Equal("Host=localhost;Port=5432", env["CONN"]);
    }

    [Fact]
    public void TerminalDisplayTitle_FollowsWindowsTerminalOscTitleSpec()
    {
        // Normal OSC title overrides profile name
        Assert.Equal("vim main.cs", TerminalSessionViewModel.ResolveDisplayTitle("PowerShell", "  vim\tmain.cs\r\n", suppressApplicationTitle: false));

        // Empty or control-only OSC title falls back to profile name
        Assert.Equal("PowerShell", TerminalSessionViewModel.ResolveDisplayTitle("PowerShell", "", suppressApplicationTitle: false));
        Assert.Equal("PowerShell", TerminalSessionViewModel.ResolveDisplayTitle("PowerShell", "\x07\x1b   ", suppressApplicationTitle: false));

        // SuppressApplicationTitle locks to profile name
        Assert.Equal("Prod SSH", TerminalSessionViewModel.ResolveDisplayTitle("Prod SSH", "root@prod:~", suppressApplicationTitle: true));
    }

    [Fact]
    public void UnixPtyHelpers_MergeEnvironmentAndDecodeWaitStatus()
    {
        var baseEnv = new Dictionary<string, string>
        {
            ["PATH"] = "/usr/bin:/bin",
            ["TERM"] = "dumb",
            ["FOO"] = "base",
        };
        var overrides = new Dictionary<string, string>
        {
            ["FOO"] = "override",
            ["CUSTOM"] = "1",
        };

        var merged = UnixPtyTerminalProcess.BuildMergedEnvironment(overrides, baseEnv);
        Assert.Contains("TERM=xterm-256color", merged);
        Assert.Contains("COLORTERM=truecolor", merged);
        Assert.Contains("FOO=override", merged);
        Assert.Contains("CUSTOM=1", merged);
        Assert.Contains("PATH=/usr/bin:/bin", merged);

        Assert.Equal(0, UnixPtyTerminalProcess.DecodeWaitStatus(0));
        Assert.Equal(42, UnixPtyTerminalProcess.DecodeWaitStatus(42 << 8));
        Assert.Equal(130, UnixPtyTerminalProcess.DecodeWaitStatus(2));  // SIGINT
        Assert.Equal(143, UnixPtyTerminalProcess.DecodeWaitStatus(15)); // SIGTERM
    }

    [Fact]
    public async Task UnixPtyTerminalProcess_RunsInteractiveShellOnLinuxAndMacOS()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        var profile = new TerminalProfile("sh", "sh", "/bin/sh", ["-c", "stty size && echo PTY_OK"]);
        var options = new TerminalStartOptions(profile, Path.GetTempPath(), InitialCols: 92, InitialRows: 28);

        await using var proc = new UnixPtyTerminalProcess(options);
        proc.Resize(100, 32);

        var output = new System.Text.StringBuilder();
        int? exitCode = null;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await foreach (var ev in proc.Events.ReadAllAsync(cts.Token))
        {
            switch (ev)
            {
                case TerminalOutputReceived(var bytes):
                    output.Append(System.Text.Encoding.UTF8.GetString(bytes.Span));
                    break;
                case TerminalProcessExited(var code):
                    exitCode = code;
                    break;
            }
        }

        Assert.Equal(0, exitCode);
        Assert.Contains("PTY_OK", output.ToString(), StringComparison.Ordinal);
    }
}
