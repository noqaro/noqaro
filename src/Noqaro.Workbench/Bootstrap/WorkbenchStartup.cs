using System.Collections.Immutable;
using Noqaro.Workbench.Platform.Activation;

namespace Noqaro.Workbench.Bootstrap;

internal sealed class WorkbenchStartup(
    WorkbenchLaunchOptions options,
    string homePath,
    LaunchArgs? launchArgs = null,
    SingleInstanceActivationBridge? bridge = null)
{
    private readonly LaunchArgs _launchArgs = launchArgs ?? LaunchArgs.Empty;
    private int _restartApproved;

    public WorkbenchLaunchOptions Options { get; } = options;
    public string HomePath { get; } = homePath;
    public ImmutableArray<string> InitialTargets => _launchArgs.Targets;
    public SingleInstanceActivationBridge? Bridge { get; } = bridge;

    public void ApproveRestart() => Interlocked.Exchange(ref _restartApproved, 1);

    public WorkbenchExit ResolveExit(int exitCode) =>
        Volatile.Read(ref _restartApproved) != 0
            ? new RestartExit(_launchArgs.ToRestartArgs())
            : new NormalExit(exitCode);
}
