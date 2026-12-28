using System.Collections.Immutable;
using CsCheck;
using Noqaro.Extensibility;
using Noqaro.Workbench.Primitives;
using Noqaro.Workbench.Shell;
using Noqaro.Workbench.Shell.Chrome;
using Xunit;
using Zio;

namespace Noqaro.Tests;

public sealed class StatusBarNavigationTests
{
    [Fact]
    public void BuildSegments_UnifiesFolderIconAndEditorOrDefaultFileIcon()
    {
        var rootUri = new ResourceUri(new ResourceScheme("customfs"), UPath.Root);
        var mount = new HostWorkspaceMount(
            new MountId(Guid.NewGuid()),
            new MountDefinition(new UPath("/dnSpy-net-win64"), ResourceLocation.FromUri(rootUri)),
            new HostMountReady(rootUri, MountMode.ReadWrite, IsCaseSensitive: false));
        HostWorkspaceState workspace = new OpenHostWorkspace(
            new WorkspaceId(Guid.NewGuid()),
            "dnSpy-net-win64",
            [mount],
            ImmutableDictionary<string, string>.Empty,
            []);

        IconSource xmlIcon = IntellijIcons.FileTypes.Xml;
        IconSource ResolveEditorIcon(ResourceUri uri) =>
            uri.Path.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ? xmlIcon : IconSource.None;

        var matchedTarget = new NavigationTarget(
            new UPath("/dnSpy-net-win64/bin/debug/DotNet.ex.xml"),
            new ResourceUri(new ResourceScheme("customfs"), new UPath("/bin/debug/DotNet.ex.xml")),
            IsDirectory: false);

        var matchedSnapshot = BreadcrumbBuilder.BuildSegments(matchedTarget, workspace, ResolveEditorIcon);
        Assert.Equal(4, matchedSnapshot.Segments.Length);
        Assert.Equal(["dnSpy-net-win64", "bin", "debug", "DotNet.ex.xml"], matchedSnapshot.Segments.Select(static s => s.Name));

        // Mount root and any folder always use the single unified folder icon
        Assert.True(matchedSnapshot.Segments[0].ShowIcon);
        Assert.Equal(ResourceIcons.Folder, matchedSnapshot.Segments[0].Icon);
        Assert.False(matchedSnapshot.Segments[1].ShowIcon);
        Assert.True(matchedSnapshot.Segments[1].Icon.IsNone);
        Assert.False(matchedSnapshot.Segments[2].ShowIcon);
        Assert.True(matchedSnapshot.Segments[2].Icon.IsNone);

        // Matched file uses its editor icon
        Assert.True(matchedSnapshot.Segments[3].ShowIcon);
        Assert.Equal(xmlIcon, matchedSnapshot.Segments[3].Icon);

        // Unmatched file falls back to unified default file icon
        var unmatchedTarget = new NavigationTarget(
            new UPath("/dnSpy-net-win64/Accessibility.dll"),
            new ResourceUri(new ResourceScheme("customfs"), new UPath("/Accessibility.dll")),
            IsDirectory: false);

        var unmatchedSnapshot = BreadcrumbBuilder.BuildSegments(unmatchedTarget, workspace, ResolveEditorIcon);
        Assert.Equal(2, unmatchedSnapshot.Segments.Length);
        Assert.Equal(ResourceIcons.Folder, unmatchedSnapshot.Segments[0].Icon);
        Assert.Equal(ResourceIcons.DefaultFile, unmatchedSnapshot.Segments[1].Icon);
    }

    [Fact]
    public void ResourceIcons_ArbitraryTargets_EnforceUnifiedFolderAndEditorFallbackInvariants()
    {
        IconSource customEditorIcon = IntellijIcons.FileTypes.Csharp;
        IconSource altEditorIcon = new SvgIcon("<svg viewBox=\"0 0 16 16\"><circle cx=\"8\" cy=\"8\" r=\"6\"/></svg>");
        IconSource customViewIcon = IntellijIcons.Nodes.SecurityRole;

        var targetGen = Gen.Int[0, 6].Select(i => i switch
        {
            0 => (ResourceIconTarget)ResourceIconTarget.Directory.Instance,
            1 => new ResourceIconTarget.File(null),
            2 => new ResourceIconTarget.File(ResourceUri.File("/a/known.cs")),
            3 => new ResourceIconTarget.File(ResourceUri.File("/a/unknown.bin")),
            4 => new ResourceIconTarget.OpenDocument(new EditorId("acme.notes/alt"), ResourceUri.File("/a/known.cs")),
            5 => new ResourceIconTarget.ViewTab(customViewIcon),
            _ => new ResourceIconTarget.ViewTab(IconSource.None)
        });

        targetGen.Sample(target =>
        {
            var resolved = ResourceIcons.Resolve(
                target,
                uri => uri.Path.FullName.EndsWith(".cs", StringComparison.Ordinal) ? customEditorIcon : IconSource.None,
                editorId => editorId.Value == "acme.notes/alt" ? altEditorIcon : IconSource.None);

            switch (target)
            {
                case ResourceIconTarget.Directory:
                    Assert.Equal(ResourceIcons.Folder, resolved);
                    break;
                case ResourceIconTarget.File(null):
                    Assert.Equal(ResourceIcons.DefaultFile, resolved);
                    break;
                case ResourceIconTarget.File({ } u) when u.Path.FullName.EndsWith(".cs", StringComparison.Ordinal):
                    Assert.Equal(customEditorIcon, resolved);
                    break;
                case ResourceIconTarget.File:
                    Assert.Equal(ResourceIcons.DefaultFile, resolved);
                    break;
                case ResourceIconTarget.OpenDocument:
                    Assert.Equal(altEditorIcon, resolved);
                    break;
                case ResourceIconTarget.ViewTab(var declared):
                    Assert.Equal(declared.Or(ResourceIcons.DefaultViewTab), resolved);
                    break;
            }
        });
    }
}
