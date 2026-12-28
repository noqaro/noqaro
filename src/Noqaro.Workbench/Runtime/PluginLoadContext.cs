using System.Reflection;
using System.Runtime.Loader;

namespace Noqaro.Workbench.Runtime;

internal sealed record PluginLoadOptions(
    string ContextName,
    string EntryAssemblyPath,
    Func<AssemblyName, bool>? IsSharedHostAssembly = null);

internal sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;
    private readonly string _entryDirectory;
    private readonly Func<AssemblyName, bool> _isSharedHostAssembly;

    public PluginLoadContext(PluginLoadOptions options)
        : base(
            string.IsNullOrWhiteSpace(options.ContextName)
                ? throw new ArgumentException("ContextName must not be empty.", nameof(options))
                : options.ContextName,
            isCollectible: false)
    {
        EntryAssemblyPath = Path.GetFullPath(options.EntryAssemblyPath);
        if (!File.Exists(EntryAssemblyPath))
            throw new FileNotFoundException($"Extension entry assembly not found: '{EntryAssemblyPath}'.", EntryAssemblyPath);

        _entryDirectory = Path.GetDirectoryName(EntryAssemblyPath)!;
        _isSharedHostAssembly = options.IsSharedHostAssembly ?? IsDefaultHostSharedAssembly;
        _resolver = new AssemblyDependencyResolver(EntryAssemblyPath);
    }

    public string EntryAssemblyPath { get; }

    public static bool IsDefaultHostSharedAssembly(AssemblyName name) =>
        HostSharedAssemblies.IsHostSharedAssembly(name.Name);

    public Assembly LoadEntryAssembly() => LoadFromAssemblyPath(EntryAssemblyPath);

    protected override Assembly? Load(AssemblyName name)
    {
        if (_isSharedHostAssembly(name))
        {
            var host = Default.LoadFromAssemblyName(name);
            if (name.Version is not null && host.GetName().Version is { } hostVersion &&
                (hostVersion < name.Version || hostVersion.Major != name.Version.Major))
            {
                throw new FileLoadException(
                    $"Extension '{Name}' requires {name}, but host provides {host.FullName}.");
            }

            return host;
        }

        if (_resolver.ResolveAssemblyToPath(name) is { } resolvedPath && File.Exists(resolvedPath))
            return LoadFromAssemblyPath(resolvedPath);

        if (!string.IsNullOrWhiteSpace(name.Name))
        {
            var siblingPath = Path.Combine(_entryDirectory, name.Name + ".dll");
            if (File.Exists(siblingPath))
                return LoadFromAssemblyPath(siblingPath);
        }

        return null;
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        if (_resolver.ResolveUnmanagedDllToPath(unmanagedDllName) is { } resolvedPath && File.Exists(resolvedPath))
            return LoadUnmanagedDllFromPath(resolvedPath);

        return 0;
    }

    public static string ShadowCopyDirectory(string sourceDirectory, string shadowDirectory, string entryAssemblyFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(shadowDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryAssemblyFileName);

        Directory.CreateDirectory(shadowDirectory);
        CopyDirectoryContents(Path.GetFullPath(sourceDirectory), Path.GetFullPath(shadowDirectory));
        return Path.Combine(shadowDirectory, entryAssemblyFileName);
    }

    private static void CopyDirectoryContents(string sourceDir, string destinationDir)
    {
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            var destFile = Path.Combine(destinationDir, Path.GetFileName(file));
            using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var dst = new FileStream(destFile, FileMode.Create, FileAccess.Write, FileShare.Read);
            src.CopyTo(dst);
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            var destSubDir = Path.Combine(destinationDir, Path.GetFileName(subDir));
            Directory.CreateDirectory(destSubDir);
            CopyDirectoryContents(subDir, destSubDir);
        }
    }
}
