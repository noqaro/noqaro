using Noqaro.Extensibility;

namespace Noqaro.Workbench.Primitives;

public sealed record LoadIdle
{
    private LoadIdle() { }
    public static LoadIdle Instance { get; } = new();
}

public sealed record LoadPending(long Generation);

public sealed record LoadReady<T>(long Generation, T Value);

public sealed record LoadFailed(long Generation, string Message);

public union LoadState<T>(LoadIdle, LoadPending, LoadReady<T>, LoadFailed);

public static class LoadStateExtensions
{
    extension<T>(LoadState<T> state)
    {
        public bool IsLoading => state is LoadPending;
        public bool HasError => state is LoadFailed;

        public string? ErrorMessage => state switch
        {
            LoadFailed failed => failed.Message,
            _ => null
        };

        public T? ValueOrDefault => state switch
        {
            LoadReady<T> ready => ready.Value,
            _ => default
        };

        public long Generation => state switch
        {
            LoadIdle => 0,
            LoadPending pending => pending.Generation,
            LoadReady<T> ready => ready.Generation,
            LoadFailed failed => failed.Generation
        };
    }
}
