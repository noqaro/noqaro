using R3;

namespace Noqaro.Kernel;

public interface IUiDispatcher
{
    bool CheckAccess();
    void VerifyAccess();
    void Post(Action action);
    Task InvokeAsync(Action action);
    Task InvokeAsync(Func<Task> action);
    Task<T> InvokeAsync<T>(Func<T> func);
    Task<T> InvokeAsync<T>(Func<Task<T>> action);

    Action<T> OnUi<T>(Action<T> handler) =>
        value => Post(() => handler(value));

    IDisposable SubscribeState<T>(ReadOnlyReactiveProperty<T> source, Action<T> apply)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(apply);

        var scheduled = 0;
        var disposed = 0;

        void ScheduleFlush()
        {
            if (Volatile.Read(ref disposed) != 0 || Interlocked.Exchange(ref scheduled, 1) != 0)
                return;

            Post(() =>
            {
                Volatile.Write(ref scheduled, 0);
                if (Volatile.Read(ref disposed) == 0)
                    apply(source.CurrentValue);
            });
        }

        var subscription = source.Subscribe(_ => ScheduleFlush());
        return Disposable.Create(() =>
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                subscription.Dispose();
        });
    }
}

public sealed class ImmediateUiDispatcher : IUiDispatcher
{
    public static ImmediateUiDispatcher Instance { get; } = new();

    public bool CheckAccess() => true;
    public void VerifyAccess() { }
    public void Post(Action action) => action();

    public Task InvokeAsync(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    public Task InvokeAsync(Func<Task> action) => action();
    public Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(func());
    public Task<T> InvokeAsync<T>(Func<Task<T>> action) => action();
}
