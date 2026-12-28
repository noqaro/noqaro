using Noqaro.Workbench.Platform.Activation;

namespace Noqaro.Workbench.Bootstrap;

internal sealed class WorkbenchStartupOptions(
    WorkbenchLaunchOptions launchOptions,
    string homePath,
    SingleInstanceActivationBridge? singleInstanceBridge = null,
    string? initialActivationPayload = null)
{
    private int _restartApproved;

    public WorkbenchLaunchOptions LaunchOptions { get; } = launchOptions;
    public string HomePath { get; } = homePath;
    public SingleInstanceActivationBridge? SingleInstanceBridge { get; } = singleInstanceBridge;
    public string? InitialActivationPayload { get; } = initialActivationPayload;
    public bool IsRestartApproved => Volatile.Read(ref _restartApproved) != 0;

    public void ApproveRestart() => Interlocked.Exchange(ref _restartApproved, 1);
}
