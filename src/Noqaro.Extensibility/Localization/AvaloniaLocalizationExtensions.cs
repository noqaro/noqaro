using System.ComponentModel;
using System.Reflection;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;

namespace Noqaro.Extensibility;

[EditorBrowsable(EditorBrowsableState.Never)]
public readonly record struct LocalizedResourceKey(
    string? AssemblyName,
    string Key,
    Assembly? FallbackAssembly = null);

public sealed class LocalizeExtension(string key) : MarkupExtension
{
    public LocalizeExtension() : this(string.Empty)
    {
    }

    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var uriHost = (serviceProvider.GetService(typeof(IUriContext)) as IUriContext)?.BaseUri
            is { IsAbsoluteUri: true, Host.Length: > 0 } uri
            ? uri.Host
            : null;
        var rootAssembly = (serviceProvider.GetService(typeof(IRootObjectProvider)) as IRootObjectProvider)?
            .RootObject?.GetType().Assembly;

        var assemblyName = uriHost ?? rootAssembly?.GetName().Name;
        return new DynamicResourceExtension(new LocalizedResourceKey(assemblyName, Key, rootAssembly))
            .ProvideValue(serviceProvider);
    }
}
