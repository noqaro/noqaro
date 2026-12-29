using Noqaro.Extensibility;
using Noqaro.Workbench.Primitives;

namespace Noqaro.Workbench.Shell.Windowing;

public static class KnownWorkbenchIds
{
    public static class ToolWindows
    {
        public static ToolWindowId Explorer { get; } = new(HostContract.WorkbenchOwner, "explorer");
        public static ToolWindowId Terminal { get; } = new(HostContract.WorkbenchOwner, "terminal");
        public static ToolWindowId Logs { get; } = new(HostContract.WorkbenchOwner, "logs");
        public static ToolWindowId Problems { get; } = new(HostContract.WorkbenchOwner, "problems");
    }

    public static class ViewTabs
    {
        public static ViewTabId Extensions { get; } = new(HostContract.WorkbenchOwner, "extensions.view");
        public static ViewTabId KnowledgeBase { get; } = new(HostContract.WorkbenchOwner, "kb.view");
        public static ViewTabId Workspaces { get; } = new(HostContract.WorkbenchOwner, "workspaces.view");
        public static ViewTabId Terminal { get; } = new(HostContract.WorkbenchOwner, "terminal.view");
        public static ViewTabId Contributions { get; } = new(HostContract.WorkbenchOwner, "contributions.view");
        public static ViewTabId Services { get; } = new(HostContract.WorkbenchOwner, "services.view");
        public static ViewTabId Keymap { get; } = new(HostContract.WorkbenchOwner, "keymap.view");
        public static ViewTabId FileAssociations { get; } = new(HostContract.WorkbenchOwner, "file-associations.view");
    }

    public static class Commands
    {
        public static CommandId ManageWorkspaces { get; } = new(HostContract.WorkbenchOwner, "workspace.manage");
        public static CommandId MountWorkspaceFolder { get; } = new(HostContract.WorkbenchOwner, "workspace.mount-folder");
        public static CommandId ImportWorkspaceManifest { get; } = new(HostContract.WorkbenchOwner, "workspace.import-manifest");
        public static CommandId ExportWorkspaceManifest { get; } = new(HostContract.WorkbenchOwner, "workspace.export-manifest");
        public static CommandId CloseWorkspace { get; } = new(HostContract.WorkbenchOwner, "workspace.close");
        public static CommandId SaveDocument { get; } = new(HostContract.WorkbenchOwner, "document.save");
        public static CommandId SaveDocumentAs { get; } = new(HostContract.WorkbenchOwner, "document.save-as");
        public static CommandId OpenSettings { get; } = new(HostContract.WorkbenchOwner, "settings.open");
        public static CommandId OpenKeymap { get; } = new(HostContract.WorkbenchOwner, "keymap.open");
        public static CommandId OpenFileAssociations { get; } = new(HostContract.WorkbenchOwner, "file-associations.open");
        public static CommandId OpenAbout { get; } = new(HostContract.WorkbenchOwner, "about.open");
        public static CommandId OpenContributions { get; } = new(HostContract.WorkbenchOwner, "contributions.open");
        public static CommandId OpenServices { get; } = new(HostContract.WorkbenchOwner, "services.open");
        public static CommandId OpenExtensions { get; } = new(HostContract.WorkbenchOwner, "extensions.open");
        public static CommandId OpenKnowledgeBase { get; } = new(HostContract.WorkbenchOwner, "kb.open");
        public static CommandId OpenCommandPalette { get; } = new(HostContract.WorkbenchOwner, "command-palette");
        public static CommandId OpenFilePalette { get; } = new(HostContract.WorkbenchOwner, "quick-open");
        public static CommandId OpenToolWindowsPalette { get; } = new(HostContract.WorkbenchOwner, "open-tool-windows");
        public static CommandId ToggleLeftSidebar { get; } = new(HostContract.WorkbenchOwner, "view.toggle-left-sidebar");
        public static CommandId ToggleBottomPanel { get; } = new(HostContract.WorkbenchOwner, "view.toggle-bottom-panel");
        public static CommandId ToggleRightSidebar { get; } = new(HostContract.WorkbenchOwner, "view.toggle-right-sidebar");
        public static CommandId EditorUndo { get; } = new(HostContract.WorkbenchOwner, "editor.undo");
        public static CommandId EditorRedo { get; } = new(HostContract.WorkbenchOwner, "editor.redo");
        public static CommandId GoToLine { get; } = new(HostContract.WorkbenchOwner, "editor.goto-line");
        public static CommandId ToggleWordWrap { get; } = new(HostContract.WorkbenchOwner, "editor.toggle-word-wrap");
        public static CommandId ToggleLineComment { get; } = new(HostContract.WorkbenchOwner, "editor.toggle-line-comment");
    }
}
