using System.Buffers.Text;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Noqaro.Extensibility;
using Zio;

namespace Noqaro.Samples.HelloWorkbench;

[Extension(
    "samples.hello-workbench",
    L10n.Keys.ExtName,
    Description = L10n.Keys.ExtDescription,
    Publisher = "Noqaro Samples",
    License = "MIT",
    HomepageUrl = "https://noqaro.com/docs/sdk",
    Support = "https://github.com/noqaro/noqaro/issues",
    ReadmePath = "README.md")]
public sealed class HelloWorkbenchExtension : NoqaroExtension
{
    public override void Configure(IExtensionApplicationBuilder builder)
    {
        builder.Services.AddSingleton<GreetCounterState>();
        builder.Services.AddHostedService<ActivationAuditService>();

        builder.Commands.Add<HelloCommands>(commands => commands
            .Add("greet", c => c.GreetCommand, new CommandOptions
            {
                Title = L10n.CmdGreet,
                Description = L10n.CmdGreetDescription,
                KeyBindings = ["Ctrl+Shift+H"],
                Icon = IntellijIcons.General.RunAnything
            })
            .Add("reset-counter", c => c.ResetCounterCommand, new CommandOptions
            {
                Title = L10n.CmdResetCounter,
                Description = L10n.CmdResetCounterDescription,
                Icon = IntellijIcons.General.Refresh
            }));
    }
}

public sealed partial class ActivationAuditService(
    IExtensionInfo info,
    GreetCounterState counter,
    TimeProvider time,
    ILogger<ActivationAuditService>? logger = null) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (logger is not null)
            LogActivated(logger, info.Id, info.Version);

        await counter.LoadAsync(info.Storage.Data, cancellationToken);
        await info.Storage.Data.WriteAllTextAsync(
            "/activation.log",
            $"Activated {info.Id} v{info.Version} at {time.GetUtcNow():O}{Environment.NewLine}",
            cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Activated {ExtensionId} v{Version}")]
    private static partial void LogActivated(ILogger logger, ExtensionId extensionId, string version);
}

internal static class GreetCounterStore
{
    private static readonly UPath CounterPath = "/greet-count.txt";

    public static async Task<int> ReadAsync(IFileSystemAsync storage, CancellationToken ct)
    {
        if (!await storage.FileExistsAsync(CounterPath, ct))
            return 0;

        var bytes = await storage.ReadAllBytesAsync(CounterPath, ct);
        return Utf8Parser.TryParse(bytes, out int count, out _) && count >= 0 ? count : 0;
    }

    public static async Task WriteAsync(IFileSystemAsync storage, int count, CancellationToken ct)
    {
        var buffer = new byte[32];
        if (!count.TryFormat(buffer, out var written, default, CultureInfo.InvariantCulture))
            return;

        await using var stream = await storage.OpenFileAsync(CounterPath, FileMode.Create, FileAccess.Write, FileShare.None, ct);
        await stream.WriteAsync(buffer.AsMemory(0, written), ct);
    }

    public static async Task ResetAsync(IFileSystemAsync storage, CancellationToken ct)
    {
        if (await storage.FileExistsAsync(CounterPath, ct))
            await storage.DeleteFileAsync(CounterPath, ct);
    }
}

public sealed class GreetCounterState
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public async Task LoadAsync(IFileSystemAsync storage, CancellationToken ct) =>
        Volatile.Write(ref _count, await GreetCounterStore.ReadAsync(storage, ct));

    public async Task<int> IncrementAsync(IFileSystemAsync storage, CancellationToken ct)
    {
        var next = await GreetCounterStore.ReadAsync(storage, ct) + 1;
        await GreetCounterStore.WriteAsync(storage, next, ct);
        Volatile.Write(ref _count, next);
        return next;
    }

    public async Task ResetAsync(IFileSystemAsync storage, CancellationToken ct)
    {
        await GreetCounterStore.ResetAsync(storage, ct);
        Volatile.Write(ref _count, 0);
    }
}

public sealed partial class HelloCommands(
    IExtensionInfo info,
    GreetCounterState counter,
    ILocalization loc,
    IDialogs dialogs,
    INotifications notifications,
    IClipboard clipboard,
    ILogger<HelloCommands> logger)
{
    private enum GreetAction { Copy, Dismiss }

    public bool CanResetCounter => counter.Count > 0;

    [RelayCommand]
    public async Task GreetAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var count = await counter.IncrementAsync(info.Storage.Data, ct);
        ResetCounterCommand.NotifyCanExecuteChanged();
        LogGreeted(logger, count);

        var message = loc.GreetingBody(Environment.UserName, count);
        var choice = await notifications.AskAsync(
            loc.GreetingTitle,
            [
                new NotificationChoice<GreetAction>(GreetAction.Copy, loc.ActionCopy, isPrimary: true),
                new NotificationChoice<GreetAction>(GreetAction.Dismiss, loc.ActionDismiss)
            ],
            message,
            NotificationSeverity.Success,
            ct);

        if (choice is NotificationChosen<GreetAction> { Choice.Value: GreetAction.Copy })
        {
            await clipboard.WriteTextAsync(message);
            notifications.Post(
                loc.CopiedTitle,
                new NotificationOptions
                {
                    Message = loc.CopiedBody,
                    Severity = NotificationSeverity.Information,
                    Display = NotificationDisplay.Transient
                });
        }
    }

    [RelayCommand(CanExecute = nameof(CanResetCounter))]
    public async Task ResetCounterAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var confirmed = await dialogs.ConfirmAsync(
            loc.ResetConfirmBody,
            loc.ResetConfirmTitle,
            loc.ResetConfirmOk);

        if (!confirmed)
            return;

        await counter.ResetAsync(info.Storage.Data, ct);
        ResetCounterCommand.NotifyCanExecuteChanged();
        notifications.Post(loc.GreetingTitle, loc.ResetDoneBody, NotificationSeverity.Information);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Executed greet command (count={Count})")]
    private static partial void LogGreeted(ILogger logger, int count);
}
