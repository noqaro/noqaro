using System.IO.Compression;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Text;
using Noqaro.Extensibility;
using Noqaro.Workbench.Runtime;
using Xunit;

namespace Noqaro.Tests;

public sealed class ExtensionLoaderTests : IDisposable
{
    private readonly string _sandboxRoot = Path.Combine(Path.GetTempPath(), $"noqaro-loader-tests-{Guid.NewGuid():N}");

    [Fact]
    public void PluginLoadContext_IsNonCollectible_SharesHostAssemblies_AndShadowsLinkedDirectoryWithoutLock()
    {
        Directory.CreateDirectory(_sandboxRoot);
        var sourceDir = Path.Combine(_sandboxRoot, "source-ext");
        var shadowDir = Path.Combine(_sandboxRoot, "shadow-ext");
        Directory.CreateDirectory(sourceDir);

        var sourceDll = Path.Combine(sourceDir, "DynamicPayload.dll");
        EmitDynamicAssembly("DynamicPayload", sourceDll);

        var shadowedEntry = PluginLoadContext.ShadowCopyDirectory(sourceDir, shadowDir, "DynamicPayload.dll");
        var alc = new PluginLoadContext(new PluginLoadOptions("demo.plugin", shadowedEntry));

        Assert.False(alc.IsCollectible);
        var asm = alc.LoadEntryAssembly();
        Assert.NotNull(asm.GetType("DynamicPayload.SampleDto"));

        // Shared host assembly resolves to AssemblyLoadContext.Default
        var sharedName = typeof(ExtensionId).Assembly.GetName();
        var resolvedShared = alc.LoadFromAssemblyName(sharedName);
        Assert.Same(typeof(ExtensionId).Assembly, resolvedShared);
        Assert.Same(AssemblyLoadContext.Default, AssemblyLoadContext.GetLoadContext(resolvedShared));

        // Original build output DLL remains unlocked on Windows so developers can rebuild in-place
        EmitDynamicAssembly("DynamicPayload", sourceDll);
        Assert.True(File.Exists(sourceDll));
    }

    [Fact]
    public async Task ExtensionArchiveReader_BlocksZipSlipAndEnforcesEntryLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        var extractDir = Path.Combine(_sandboxRoot, "extract");

        using (var zipSlipStream = CreateArchiveStream((HostContract.ManifestFileName, "{}"), ("../escape.txt", "bad")))
        {
            await Assert.ThrowsAsync<InvalidDataException>(async () =>
                await ExtensionArchiveReader.ExtractSafelyAsync(zipSlipStream, extractDir, ct: ct));
        }

        using (var tooManyStream = CreateArchiveStream((HostContract.ManifestFileName, "{}"), ("a.txt", "1"), ("b.txt", "2")))
        {
            await Assert.ThrowsAsync<InvalidDataException>(async () =>
                await ExtensionArchiveReader.ExtractSafelyAsync(tooManyStream, extractDir, maxEntries: 2, ct: ct));
        }
    }

    private static void EmitDynamicAssembly(string assemblyName, string outputPath)
    {
        var ab = new PersistedAssemblyBuilder(new AssemblyName(assemblyName), typeof(object).Assembly);
        var mb = ab.DefineDynamicModule(assemblyName);
        var tb = mb.DefineType($"{assemblyName}.SampleDto", TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class);
        tb.DefineField("Value", typeof(int), FieldAttributes.Public);
        tb.CreateType();
        ab.Save(outputPath);
    }

    private static MemoryStream CreateArchiveStream(params (string EntryName, string Content)[] entries)
    {
        var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var stream = entry.Open();
                var bytes = Encoding.UTF8.GetBytes(content);
                stream.Write(bytes, 0, bytes.Length);
            }
        }

        ms.Position = 0;
        return ms;
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            try { Directory.Delete(_sandboxRoot, recursive: true); } catch { }
        }
    }
}
