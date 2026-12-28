using Noqaro.Workbench.Documents;
using Noqaro.Extensibility;

namespace Noqaro.Workbench.Shell;

internal closed record ResourceIconTarget
{
    public sealed record Directory : ResourceIconTarget
    {
        public static Directory Instance { get; } = new();
    }

    public sealed record File(ResourceUri? Resource) : ResourceIconTarget;

    public sealed record OpenDocument(EditorId EditorId, ResourceUri Resource) : ResourceIconTarget;

    public sealed record ViewTab(IconSource DeclaredIcon) : ResourceIconTarget;
}

internal static class ResourceIcons
{
    public static IconSource Folder => IntellijIcons.Nodes.Folder;
    public static IconSource DefaultFile => IntellijIcons.FileTypes.AnyType;
    public static IconSource DefaultViewTab => IntellijIcons.Actions.MoveToWindow;

    public static IconSource Resolve(
        ResourceIconTarget target,
        Func<ResourceUri, IconSource> resolveFileEditorIcon,
        Func<EditorId, IconSource>? resolveOpenEditorIcon = null) => target switch
    {
        ResourceIconTarget.Directory => Folder,
        ResourceIconTarget.File({ } uri) => OrDefaultFile(resolveFileEditorIcon(uri)),
        ResourceIconTarget.File(null) => DefaultFile,
        ResourceIconTarget.OpenDocument(var editorId, var uri) =>
            (resolveOpenEditorIcon?.Invoke(editorId) ?? IconSource.None).Or(OrDefaultFile(resolveFileEditorIcon(uri))),
        ResourceIconTarget.ViewTab(var declared) => ForViewTab(declared),
    };

    public static IconSource ForEntry(
        bool isDirectory,
        ResourceUri? resource,
        Func<ResourceUri, IconSource> resolveFileEditorIcon) =>
        Resolve(
            isDirectory ? ResourceIconTarget.Directory.Instance : new ResourceIconTarget.File(resource),
            resolveFileEditorIcon);

    public static IconSource ForViewTab(IconSource declaredIcon) =>
        declaredIcon.Or(DefaultViewTab);

    public static IconSource OrDefaultFile(IconSource editorIcon) =>
        editorIcon.Or(DefaultFile);

    extension(EditorResolver resolver)
    {
        public IconSource ResolveIcon(ResourceIconTarget target) =>
            Resolve(target, resolver.ResolveFileIcon, resolver.TryGetEditorIcon);

        public IconSource ResolveEntryIcon(bool isDirectory, ResourceUri? resource) =>
            ForEntry(isDirectory, resource, resolver.ResolveFileIcon);

        public IconSource ResolveFileOrDefaultIcon(ResourceUri? resource) =>
            Resolve(new ResourceIconTarget.File(resource), resolver.ResolveFileIcon);

        public IconSource ResolveOpenDocumentIcon(EditorId editorId, ResourceUri resource) =>
            Resolve(new ResourceIconTarget.OpenDocument(editorId, resource), resolver.ResolveFileIcon, resolver.TryGetEditorIcon);
    }
}
