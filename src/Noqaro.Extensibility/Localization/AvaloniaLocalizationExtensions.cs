using System.ComponentModel;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace Noqaro.Extensibility;

[EditorBrowsable(EditorBrowsableState.Never)]
public readonly record struct LocalizedResourceKey(string? AssemblyName, string Key);

public sealed class LocalizeExtension(string key) : MarkupExtension
{
    public string Key { get; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var assemblyName = (serviceProvider.GetService(typeof(IUriContext)) as IUriContext)?.BaseUri.Host
            ?? (serviceProvider.GetService(typeof(IRootObjectProvider)) as IRootObjectProvider)?.RootObject.GetType().Assembly.GetName().Name;
        return new DynamicResourceExtension(new LocalizedResourceKey(assemblyName, Key)).ProvideValue(serviceProvider);
    }
}
