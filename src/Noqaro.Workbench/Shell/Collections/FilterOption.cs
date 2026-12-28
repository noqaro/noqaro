namespace Noqaro.Workbench.Shell.Collections;

internal sealed record FilterOption<T>(T Value, string Label)
{
    public override string ToString() => Label;
}
