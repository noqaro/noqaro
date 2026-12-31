using R3;

namespace Noqaro.Kernel;

public readonly struct Lifetime : IEquatable<Lifetime>
{
    private readonly LifetimeDefinition? _definition;

    internal Lifetime(LifetimeDefinition? definition)
    {
        _definition = definition;
    }

    public static Lifetime Eternal => default;

    public static Lifetime Terminated => LifetimeDefinition.TerminatedInstance.Lifetime;

    public bool IsEternal => _definition is null;

    public bool IsAlive => _definition is null || _definition.IsAlive;

    public bool IsTerminated => _definition is not null && !_definition.IsAlive;

    public CancellationToken Token => _definition?.Token ?? CancellationToken.None;

    public bool TryOnTermination(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return _definition is null || _definition.TryRegister(() =>
        {
            action();
            return ValueTask.CompletedTask;
        });
    }

    public bool TryOnTermination(IDisposable disposable)
    {
        ArgumentNullException.ThrowIfNull(disposable);
        return _definition is null || _definition.TryRegister(() =>
        {
            disposable.Dispose();
            return ValueTask.CompletedTask;
        });
    }

    public bool TryOnTermination(IAsyncDisposable disposable)
    {
        ArgumentNullException.ThrowIfNull(disposable);
        return _definition is null || _definition.TryRegister(disposable.DisposeAsync);
    }

    public bool TryOnTermination(Func<ValueTask> cleanup)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        return _definition is null || _definition.TryRegister(cleanup);
    }

    public void OnTermination(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (!TryOnTermination(action))
            action();
    }

    public void OnTermination(IDisposable disposable)
    {
        ArgumentNullException.ThrowIfNull(disposable);
        if (!TryOnTermination(disposable))
            disposable.Dispose();
    }

    public LifetimeDefinition CreateChild()
    {
        if (IsTerminated)
            return LifetimeDefinition.CreateAlreadyTerminated();

        var child = new LifetimeDefinition();
        if (_definition is { } parent)
        {
            Func<ValueTask> forward = child.TerminateAsync;
            if (!parent.TryRegister(forward))
                child.Terminate();
            else
                child.Lifetime.OnTermination(() => parent.Unregister(forward));
        }

        return child;
    }

    public void RunBackground(Func<CancellationToken, Task> work, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (IsTerminated)
            return;

        var token = Token;
        _ = ExecuteAsync(work, token, onError);

        static async Task ExecuteAsync(
            Func<CancellationToken, Task> operation,
            CancellationToken ct,
            Action<Exception>? errorHandler)
        {
            try
            {
                await operation(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                if (errorHandler is not null)
                    errorHandler(ex);
                else
                    ObservableSystem.GetUnhandledExceptionHandler().Invoke(ex);
            }
        }
    }

    public bool Equals(Lifetime other) => ReferenceEquals(_definition, other._definition);
    public override bool Equals(object? obj) => obj is Lifetime other && Equals(other);
    public override int GetHashCode() => _definition?.GetHashCode() ?? 0;
    public static bool operator ==(Lifetime left, Lifetime right) => left.Equals(right);
    public static bool operator !=(Lifetime left, Lifetime right) => !left.Equals(right);
}

public sealed class LifetimeDefinition : IDisposable, IAsyncDisposable
{
    private const int StateAlive = 0;
    private const int StateTerminating = 1;
    private const int StateTerminated = 2;

    internal static readonly LifetimeDefinition TerminatedInstance = CreateAlreadyTerminated();

    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly CancellationToken _token;
    private List<Func<ValueTask>>? _cleanups = [];
    private int _state;

    public LifetimeDefinition()
    {
        _token = _cts.Token;
    }

    internal static LifetimeDefinition CreateAlreadyTerminated()
    {
        var def = new LifetimeDefinition();
        def.Terminate();
        return def;
    }

    public Lifetime Lifetime => new(this);

    public bool IsAlive => Volatile.Read(ref _state) == StateAlive;

    internal CancellationToken Token => _token;

    internal bool TryRegister(Func<ValueTask> cleanup)
    {
        lock (_gate)
        {
            if (_state != StateAlive || _cleanups is null)
                return false;

            _cleanups.Add(cleanup);
            return true;
        }
    }

    internal void Unregister(Func<ValueTask> cleanup)
    {
        lock (_gate)
        {
            if (_state == StateAlive && _cleanups is not null)
                _cleanups.Remove(cleanup);
        }
    }

    public void Terminate()
    {
        var cleanups = BeginTermination();
        if (cleanups is null)
            return;

        List<Exception>? errors = null;
        for (var i = cleanups.Count - 1; i >= 0; i--)
        {
            try
            {
                var vt = cleanups[i]();
                if (!vt.IsCompletedSuccessfully)
                    vt.AsTask().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                (errors ??= []).Add(ex);
            }
        }

        FinishTermination();
        if (errors is { Count: > 0 })
            throw new AggregateException(errors);
    }

    public async ValueTask TerminateAsync()
    {
        var cleanups = BeginTermination();
        if (cleanups is null)
            return;

        List<Exception>? errors = null;
        for (var i = cleanups.Count - 1; i >= 0; i--)
        {
            try
            {
                await cleanups[i]().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                (errors ??= []).Add(ex);
            }
        }

        FinishTermination();
        if (errors is { Count: > 0 })
            throw new AggregateException(errors);
    }

    private List<Func<ValueTask>>? BeginTermination()
    {
        List<Func<ValueTask>>? cleanups;
        lock (_gate)
        {
            if (_state != StateAlive)
                return null;

            _state = StateTerminating;
            cleanups = _cleanups;
            _cleanups = null;
        }

        try
        {
            _cts.Cancel();
        }
        catch
        {
        }

        return cleanups;
    }

    private void FinishTermination()
    {
        Volatile.Write(ref _state, StateTerminated);
        _cts.Dispose();
    }

    public void Dispose() => Terminate();

    public ValueTask DisposeAsync() => TerminateAsync();
}

public static class LifetimeExtensions
{
    extension<T>(T disposable) where T : IDisposable
    {
        public T AttachTo(Lifetime lifetime)
        {
            lifetime.OnTermination(disposable);
            return disposable;
        }
    }
}
