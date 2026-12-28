namespace Noqaro.Workbench.Primitives;

public readonly record struct HostInstanceId(string Value)
{
    public static HostInstanceId New() => new($"hst_{Guid.NewGuid():N}");
    public override string ToString() => Value;
}
