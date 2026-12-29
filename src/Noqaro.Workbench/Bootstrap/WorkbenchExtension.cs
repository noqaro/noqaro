using System.Collections.Immutable;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Noqaro.Extensibility;
using Noqaro.Workbench.Commands;
using Noqaro.Workbench.Chrome;
using Noqaro.Workbench.Features.About;
using Noqaro.Workbench.Features.Commands;
using Noqaro.Workbench.Features.Diagnostics;
using Noqaro.Workbench.Features.Documents;
using Noqaro.Workbench.Features.Extensions;
using Noqaro.Workbench.Features.FileAssociations;
using Noqaro.Workbench.Features.Keymap;
using Noqaro.Workbench.Features.Knowledge;
using Noqaro.Workbench.Features.Logging;
using Noqaro.Workbench.Features.Privacy;
using Noqaro.Workbench.Features.Settings;
using Noqaro.Workbench.Features.Terminal;
using Noqaro.Workbench.Features.TextEditor;
using Noqaro.Workbench.Features.Workspace;
using Noqaro.Workbench.Shell.Windowing;

namespace Noqaro.Workbench.Hosting;

[Extension(
    HostContract.WorkbenchOwnerId,
    L10n.Keys.ExtensionName,
    Description = L10n.Keys.ExtensionDescription,
    Publisher = "Noqaro",
    License = "Proprietary",
    HomepageUrl = "https://noqaro.com",
    Support = "https://noqaro.com/support")]
public sealed class WorkbenchExtension : NoqaroExtension
{
    public static Assembly Assembly => typeof(WorkbenchExtension).Assembly;

    private static readonly ImmutableArray<string> TextEditorAssociations = ["*.txt"];

    public override void Configure(IExtensionApplicationBuilder builder)
    {
        builder
            .AddSetting(WorkbenchSettings.KeyboardBindings)
            .AddSetting(WorkbenchSettings.DocumentAssociations)
            .AddSetting(WorkbenchSettings.FileSystemProviders)
            .AddSetting(WorkbenchSettings.VaultAutoLockTimeout)
            .AddSetting(WorkbenchSettings.DeveloperMode)
            .AddSetting(WorkbenchSettings.ShowHiddenFiles)
            .AddSetting(WorkbenchSettings.LargeFileWarningThresholdMb)
            .AddSetting(WorkbenchSettings.WorkspaceExcludes)
            .AddSetting(WorkbenchSettings.PathVariables)
            .AddSetting(WorkbenchSettings.WorkspaceSearchMaxEntries)
            .AddSetting(AppearanceSettings.Theme)
            .AddSetting(AppearanceSettings.ToolStripeLabels)
            .AddSetting(AppearanceSettings.Language)
            .AddSetting(AppearanceSettings.Background)
            .AddSetting(LoggingSettings.MinimumLevel)
            .AddSetting(LoggingSettings.MaxFileSizeMb)
            .AddSetting(LoggingSettings.MaxRetainedFiles)
            .AddSetting(LoggingSettings.EnableRedaction)
            .AddSetting(TerminalSettings.DefaultProfileId)
            .AddSetting(TerminalSettings.CustomProfiles)
            .AddSetting(TerminalSettings.FontSize)
            .AddSetting(TerminalSettings.Scrollback)
            .AddSetting(TerminalSettings.SmartCopy)
            .AddSetting(TerminalSettings.InterceptWorkbenchShortcuts)
            .AddSetting(KnowledgeSettings.PreferredLanguage)
            .AddSetting(PrivacySettings.GlobalPrivacyControl)
            .AddSetting(TextEditorSettings.FontSize)
            .AddSetting(TextEditorSettings.LineHeight)
            .AddSetting(TextEditorSettings.LineNumbers)
            .AddSetting(TextEditorSettings.ShowIndentGuides)
            .AddSetting(TextEditorSettings.ShowWhitespace)
            .AddSetting(TextEditorSettings.HighlightActiveLine)
            .AddSetting(TextEditorSettings.InsertSpaces)
            .AddSetting(TextEditorSettings.TabSize)
            .AddSetting(TextEditorSettings.AutoClosePairs)
            .AddSetting(TextEditorSettings.WordWrap)
            .AddSetting(TextEditorSettings.WordWrapColumn);

        builder
            .AddSettingsPage<AppearanceSettingsViewModel, AppearanceSettingsView>("appearance", new SettingsPageOptions
            {
                Title = L10n.SettingsPageAppearance,
                Description = L10n.SettingsPageAppearanceDescription,
                Order = 0
            })
            .AddSettingsPage<WorkspaceSettingsViewModel, WorkspaceSettingsView>("workspace", new SettingsPageOptions
            {
                Title = L10n.SettingsPageWorkspace,
                Description = L10n.SettingsPageWorkspaceDescription,
                Order = 20
            })
            .AddSettingsPage<TextEditorSettingsViewModel, TextEditorSettingsView>("text-editor", new SettingsPageOptions
            {
                Title = L10n.SettingsPageTextEditor,
                Description = L10n.SettingsPageTextEditorDescription,
                Order = 40
            })
            .AddSettingsPage<TerminalSettingsViewModel, TerminalSettingsView>("terminal", new SettingsPageOptions
            {
                Title = L10n.SettingsPageTerminal,
                Description = L10n.SettingsPageTerminalDescription,
                Order = 50
            })
            .AddSettingsPage<AccountsSettingsViewModel, AccountsSettingsView>("accounts", new SettingsPageOptions
            {
                Title = L10n.SettingsPageAccounts,
                Description = L10n.SettingsPageAccountsDescription,
                Order = 60
            })
            .AddSettingsPage<VaultSettingsViewModel, VaultSettingsView>("vault", new SettingsPageOptions
            {
                Title = L10n.SettingsPageVault,
                Description = L10n.SettingsPageVaultDescription,
                Order = 70
            })
            .AddSettingsPage<PrivacySettingsViewModel, PrivacySettingsView>("privacy", new SettingsPageOptions
            {
                Title = L10n.SettingsPagePrivacy,
                Description = L10n.SettingsPagePrivacyDescription,
                Order = 80
            })
            .AddSettingsPage<LoggingSettingsViewModel, LoggingSettingsView>("logging", new SettingsPageOptions
            {
                Title = L10n.SettingsPageLogging,
                Description = L10n.SettingsPageLoggingDescription,
                Order = 90
            })
            .AddSettingsPage<SystemSettingsViewModel, SystemSettingsView>("system", new SettingsPageOptions
            {
                Title = L10n.SettingsPageSystem,
                Description = L10n.SettingsPageSystemDescription,
                Order = 100
            });

        builder
            .AddToolWindow<FileExplorerViewModel, FileExplorer>(KnownWorkbenchIds.ToolWindows.Explorer.LocalName, new ToolWindowOptions
            {
                Title = L10n.ToolWindowExplorer,
                Location = ToolWindowLocation.Left,
                Description = L10n.ToolWindowExplorerDescription,
                Order = 0,
                IsVisibleByDefault = true,
                Icon = IntellijIcons.Nodes.Folder
            })
            .AddToolWindow<TerminalViewModel, TerminalView>(KnownWorkbenchIds.ToolWindows.Terminal.LocalName, new ToolWindowOptions
            {
                Title = L10n.ToolWindowTerminal,
                Location = ToolWindowLocation.Bottom,
                Description = L10n.ToolWindowTerminalDescription,
                Order = 10,
                Icon = IntellijIcons.FileTypes.Shell
            })
            .AddToolWindow<LogsViewModel, LogsView>(KnownWorkbenchIds.ToolWindows.Logs.LocalName, new ToolWindowOptions
            {
                Title = L10n.ToolWindowLogs,
                Location = ToolWindowLocation.Bottom,
                Description = L10n.ToolWindowLogsDescription,
                Order = 15,
                Icon = IntellijIcons.Nodes.LogFolder
            })
            .AddToolWindow<ProblemsViewModel, ProblemsView>(KnownWorkbenchIds.ToolWindows.Problems.LocalName, new ToolWindowOptions
            {
                Title = L10n.ToolWindowProblems,
                Location = ToolWindowLocation.Bottom,
                Description = L10n.ToolWindowProblemsDescription,
                Order = 5,
                Icon = IntellijIcons.Toolwindows.Problems
            });

        builder.AddViewTab<ExtensionsViewModel, ExtensionsView>(KnownWorkbenchIds.ViewTabs.Extensions.LocalName, new ViewTabOptions
        {
            Title = L10n.ViewExtensionsTitle,
            Icon = IntellijIcons.Nodes.Plugin
        });

        builder.AddViewTab<KnowledgeBaseViewModel, KnowledgeBaseView>(KnownWorkbenchIds.ViewTabs.KnowledgeBase.LocalName, new ViewTabOptions
        {
            Title = L10n.ViewKbTitle,
            Icon = IntellijIcons.General.Learn
        });

        builder.AddViewTab<WorkspacesViewModel, WorkspacesView>(KnownWorkbenchIds.ViewTabs.Workspaces.LocalName, new ViewTabOptions
        {
            Title = L10n.ViewWorkspacesTitle,
            Icon = IntellijIcons.Nodes.Folder
        });

        builder.AddViewTab<TerminalTabViewModel, TerminalTabView>(KnownWorkbenchIds.ViewTabs.Terminal.LocalName, new ViewTabOptions
        {
            Title = L10n.ToolWindowTerminal,
            Icon = IntellijIcons.FileTypes.Shell
        });

        builder.AddViewTab<ContributionsViewModel, ContributionsView>(KnownWorkbenchIds.ViewTabs.Contributions.LocalName, new ViewTabOptions
        {
            Title = L10n.ViewContributionsTitle,
            Icon = IntellijIcons.Toolwindows.ToolWindowInspection
        });

        builder.AddViewTab<ServicesViewModel, ServicesView>(KnownWorkbenchIds.ViewTabs.Services.LocalName, new ViewTabOptions
        {
            Title = L10n.ViewServicesTitle,
            Icon = IntellijIcons.Toolwindows.Services
        });

        builder.AddViewTab<KeymapViewModel, KeymapView>(KnownWorkbenchIds.ViewTabs.Keymap.LocalName, new ViewTabOptions
        {
            Title = L10n.ViewKeymapTitle,
            Icon = IntellijIcons.General.Keyboard
        });

        builder.AddViewTab<FileAssociationsViewModel, FileAssociationsView>(KnownWorkbenchIds.ViewTabs.FileAssociations.LocalName, new ViewTabOptions
        {
            Title = L10n.ViewFileAssociationsTitle,
            Icon = IntellijIcons.FileTypes.AnyType
        });

        builder.Services.AddSingleton<TextEncodingPreferenceStore>();
        builder.AddDocument<TextDocument, TextDocumentFormat, TextDocumentContent>("text", new DocumentOptions
        {
            DisplayName = L10n.DocText
        })
        .AddEditor<TextEditorSession, TextEditorView>(
            "text",
            new EditorOptions
            {
                DisplayName = L10n.EditorText,
                SupportsConcurrentEditors = true,
                Icon = IntellijIcons.FileTypes.Text,
                FilePatterns = TextEditorAssociations
            },
            commands => commands
                .Add("editor.undo", s => s.UndoCommand, new CommandOptions { Title = L10n.CommandDocumentUndo, Description = L10n.CommandDocumentUndoDescription, Order = 0, KeyBindings = ["Ctrl+Z"], Icon = IntellijIcons.General.Undo })
                .Add("editor.redo", s => s.RedoCommand, new CommandOptions { Title = L10n.CommandDocumentRedo, Description = L10n.CommandDocumentRedoDescription, Order = 1, KeyBindings = ["Ctrl+Y"], Icon = IntellijIcons.General.Redo })
                .Add("editor.find", s => s.FindCommand, new CommandOptions { Title = L10n.CommandEditorFind, Description = L10n.CommandEditorFindDescription, Order = 2, KeyBindings = ["Ctrl+F"], Icon = IntellijIcons.General.Search })
                .Add("editor.replace", s => s.ReplaceCommand, new CommandOptions { Title = L10n.CommandEditorReplace, Description = L10n.CommandEditorReplaceDescription, Order = 3, KeyBindings = ["Ctrl+H"], Icon = IntellijIcons.General.Refresh })
                .Add("editor.goto-line", s => s.GoToLineCommand, new CommandOptions { Title = L10n.CommandEditorGotoLine, Description = L10n.CommandEditorGotoLineDescription, Order = 4, KeyBindings = ["Ctrl+G"], Icon = IntellijIcons.General.Locate })
                .Add("editor.select-next-match", s => s.SelectNextMatchCommand, new CommandOptions { Title = L10n.CommandEditorSelectNextMatch, Description = L10n.CommandEditorSelectNextMatchDescription, Order = 5, KeyBindings = ["Ctrl+D"], Icon = IntellijIcons.General.Search })
                .Add("editor.add-caret-above", s => s.AddCaretAboveCommand, new CommandOptions { Title = L10n.CommandEditorAddCaretAbove, Description = L10n.CommandEditorAddCaretAboveDescription, Order = 6, KeyBindings = ["Ctrl+Alt+Up"], Icon = IntellijIcons.General.ChevronUp })
                .Add("editor.add-caret-below", s => s.AddCaretBelowCommand, new CommandOptions { Title = L10n.CommandEditorAddCaretBelow, Description = L10n.CommandEditorAddCaretBelowDescription, Order = 7, KeyBindings = ["Ctrl+Alt+Down"], Icon = IntellijIcons.General.ChevronDown })
                .Add("editor.toggle-word-wrap", s => s.ToggleWordWrapCommand, new CommandOptions { Title = L10n.CommandEditorToggleWordWrap, Description = L10n.CommandEditorToggleWordWrapDescription, Order = 8, KeyBindings = ["Alt+Z"], Icon = IntellijIcons.General.SoftWrap })
                .Add("editor.toggle-line-comment", s => s.ToggleLineCommentCommand, new CommandOptions { Title = L10n.CommandEditorToggleLineComment, Description = L10n.CommandEditorToggleLineCommentDescription, Order = 9, KeyBindings = ["Ctrl+Slash"], Icon = IntellijIcons.General.Edit })
                .Add("editor.move-line-up", s => s.MoveLineUpCommand, new CommandOptions { Title = L10n.CommandEditorMoveLineUp, Description = L10n.CommandEditorMoveLineUpDescription, Order = 10, KeyBindings = ["Alt+Up"], Icon = IntellijIcons.General.ChevronUp })
                .Add("editor.move-line-down", s => s.MoveLineDownCommand, new CommandOptions { Title = L10n.CommandEditorMoveLineDown, Description = L10n.CommandEditorMoveLineDownDescription, Order = 11, KeyBindings = ["Alt+Down"], Icon = IntellijIcons.General.ChevronDown })
                .Add("editor.duplicate-line-down", s => s.DuplicateLineDownCommand, new CommandOptions { Title = L10n.CommandEditorDuplicateLineDown, Description = L10n.CommandEditorDuplicateLineDownDescription, Order = 12, KeyBindings = ["Shift+Alt+Down"], Icon = IntellijIcons.General.Copy })
                .Add("editor.delete-line", s => s.DeleteLineCommand, new CommandOptions { Title = L10n.CommandEditorDeleteLine, Description = L10n.CommandEditorDeleteLineDescription, Order = 13, KeyBindings = ["Ctrl+Shift+K"], Icon = IntellijIcons.General.Delete })
                .Add("editor.join-lines", s => s.JoinLinesCommand, new CommandOptions { Title = L10n.CommandEditorJoinLines, Description = L10n.CommandEditorJoinLinesDescription, Order = 14, KeyBindings = ["Ctrl+J"], Icon = IntellijIcons.General.Edit }));

        builder.Commands
            .Add<AboutCommands>("about.open", c => c.OpenCommand, new CommandOptions { Title = L10n.CommandAboutOpen, Description = L10n.CommandAboutOpenDescription, Order = 0, Icon = IntellijIcons.Status.Info })
            .Add<SettingsCommands>("settings.open", c => c.OpenCommand, new CommandOptions { Title = L10n.CommandSettingsOpen, Description = L10n.CommandSettingsOpenDescription, Order = 0, KeyBindings = ["Ctrl+Comma"], Icon = IntellijIcons.General.Settings })
            .Add<KeymapCommands>("keymap.open", c => c.OpenCommand, new CommandOptions { Title = L10n.CommandKeymapOpen, Description = L10n.CommandKeymapOpenDescription, Order = 1, Icon = IntellijIcons.General.Keyboard })
            .Add<FileAssociationsCommands>("file-associations.open", c => c.OpenCommand, new CommandOptions { Title = L10n.CommandFileAssociationsOpen, Description = L10n.CommandFileAssociationsOpenDescription, Order = 2, Icon = IntellijIcons.FileTypes.AnyType })
            .Add<ViewCommands>(commands => commands
                .Add("search-everywhere", c => c.SearchEverywhereCommand, new CommandOptions { Title = L10n.CommandSearchEverywhere, Description = L10n.CommandSearchEverywhereDescription, Order = 5, KeyBindings = ["Ctrl+T"], Icon = IntellijIcons.General.Search })
                .Add("command-palette", c => c.OpenCommandPaletteCommand, new CommandOptions { Title = L10n.CommandCommandPalette, Description = L10n.CommandCommandPaletteDescription, Order = 10, KeyBindings = ["Ctrl+Shift+P"], Icon = IntellijIcons.General.Search })
                .Add("quick-open", c => c.OpenFilePaletteCommand, new CommandOptions { Title = L10n.CommandQuickOpen, Description = L10n.CommandQuickOpenDescription, Order = 20, KeyBindings = ["Ctrl+P"], Icon = IntellijIcons.FileTypes.AnyType })
                .Add("open-tool-windows", c => c.OpenToolWindowsPaletteCommand, new CommandOptions { Title = L10n.CommandOpenToolWindows, Description = L10n.CommandOpenToolWindowsDescription, Order = 25, KeyBindings = ["Ctrl+Shift+T"], Icon = IntellijIcons.General.Layout })
                .Add("view.toggle-left-sidebar", c => c.ToggleLeftSidebarCommand, new CommandOptions { Title = L10n.CommandToggleLeftSidebar, Description = L10n.CommandToggleLeftSidebarDescription, Order = 30, KeyBindings = ["Ctrl+B"], Icon = IntellijIcons.Toolwindows.Project })
                .Add("view.toggle-bottom-panel", c => c.ToggleBottomPanelCommand, new CommandOptions { Title = L10n.CommandToggleBottomPanel, Description = L10n.CommandToggleBottomPanelDescription, Order = 40, KeyBindings = ["Ctrl+Shift+B"], Icon = IntellijIcons.Actions.MoveToBottomLeft })
                .Add("view.toggle-right-sidebar", c => c.ToggleRightSidebarCommand, new CommandOptions { Title = L10n.CommandToggleRightSidebar, Description = L10n.CommandToggleRightSidebarDescription, Order = 50, KeyBindings = ["Ctrl+Alt+B"], Icon = IntellijIcons.Actions.MoveToRightTop })
                .Add("view.focus-next-pane", c => c.FocusNextPaneCommand, new CommandOptions { Title = L10n.CommandFocusNextPane, Description = L10n.CommandFocusNextPaneDescription, Order = 60, KeyBindings = ["F6"], Icon = IntellijIcons.General.Layout })
                .Add("view.focus-previous-pane", c => c.FocusPreviousPaneCommand, new CommandOptions { Title = L10n.CommandFocusPreviousPane, Description = L10n.CommandFocusPreviousPaneDescription, Order = 65, KeyBindings = ["Shift+F6"], Icon = IntellijIcons.General.Layout })
                .Add("view.toggle-theme", c => c.ToggleThemeCommand, new CommandOptions { Title = L10n.CommandToggleTheme, Description = L10n.CommandToggleThemeDescription, Order = 70, Icon = IntellijIcons.General.Settings }))
            .Add<DocumentCommands>(commands => commands
                .Add("document.new-untitled", c => c.NewUntitledCommand, new CommandOptions { Title = L10n.CommandDocumentNewUntitled, Description = L10n.CommandDocumentNewUntitledDescription, Order = 5, KeyBindings = ["Ctrl+N"], Icon = IntellijIcons.General.Add })
                .Add("document.open", c => c.OpenCommand, new CommandOptions { Title = L10n.CommandDocumentOpen, Description = L10n.CommandDocumentOpenDescription, Order = 6, KeyBindings = ["Ctrl+O"], Icon = IntellijIcons.Welcome.Open })
                .Add("document.save", c => c.SaveCommand, new CommandOptions { Title = L10n.CommandDocumentSave, Description = L10n.CommandDocumentSaveDescription, Order = 30, KeyBindings = ["Ctrl+S"], Icon = IntellijIcons.General.Save })
                .Add("document.save-as", c => c.SaveAsCommand, new CommandOptions { Title = L10n.CommandDocumentSaveAs, Description = L10n.CommandDocumentSaveAsDescription, Order = 40, KeyBindings = ["Ctrl+Shift+S"], Icon = IntellijIcons.General.Save })
                .Add("document.reload", c => c.ReloadCommand, new CommandOptions { Title = L10n.CommandDocumentReload, Description = L10n.CommandDocumentReloadDescription, Order = 45, Icon = IntellijIcons.General.Refresh })
                .Add("tab.close", c => c.CloseActiveTabCommand, new CommandOptions { Title = L10n.CommandTabClose, Description = L10n.CommandTabCloseDescription, Order = 46, KeyBindings = ["Ctrl+W"], Icon = IntellijIcons.General.Close }))
            .Add<ExtensionCommands>("extensions.open", c => c.OpenCommand, new CommandOptions { Title = L10n.CommandExtensionsOpen, Description = L10n.CommandExtensionsOpenDescription, Order = 19, Icon = IntellijIcons.Nodes.Plugin })
            .Add<KnowledgeCommands>("kb.open", c => c.OpenCommand, new CommandOptions { Title = L10n.CommandKbOpen, Description = L10n.CommandKbOpenDescription, Order = 20, Icon = IntellijIcons.General.Learn })
            .Add<ContributionsCommands>("contributions.open", c => c.OpenCommand, new CommandOptions { Title = L10n.CommandContributionsOpen, Description = L10n.CommandContributionsOpenDescription, Order = 21, Icon = IntellijIcons.Toolwindows.ToolWindowInspection })
            .Add<ServicesCommands>("services.open", c => c.OpenCommand, new CommandOptions { Title = L10n.CommandServicesOpen, Description = L10n.CommandServicesOpenDescription, Order = 22, Icon = IntellijIcons.Toolwindows.Services })
            .Add<WorkspaceCommands>(commands => commands
                .Add("workspace.manage", c => c.ManageCommand, new CommandOptions { Title = L10n.CommandWorkspaceManage, Description = L10n.CommandWorkspaceManageDescription, Order = 8, Icon = IntellijIcons.Nodes.Folder })
                .Add("workspace.mount-folder", c => c.MountFolderCommand, new CommandOptions { Title = L10n.CommandWorkspaceMountFolder, Description = L10n.CommandWorkspaceMountFolderDescription, Order = 15, Icon = IntellijIcons.General.Add })
                .Add("workspace.import-manifest", c => c.ImportManifestCommand, new CommandOptions { Title = L10n.CommandWorkspaceImportManifest, Description = L10n.CommandWorkspaceImportManifestDescription, Order = 17, Icon = IntellijIcons.General.ShowAsTree })
                .Add("workspace.export-manifest", c => c.ExportManifestCommand, new CommandOptions { Title = L10n.CommandWorkspaceExportManifest, Description = L10n.CommandWorkspaceExportManifestDescription, Order = 18, Icon = IntellijIcons.General.Save })
                .Add("workspace.close", c => c.CloseCommand, new CommandOptions { Title = L10n.CommandWorkspaceClose, Description = L10n.CommandWorkspaceCloseDescription, Order = 20, Icon = IntellijIcons.Nodes.Folder }))
            .Add<TerminalCommands>(commands => commands
                .Add("terminal.toggle", c => c.ToggleCommand, new CommandOptions { Title = L10n.CommandTerminalToggle, Description = L10n.CommandTerminalToggleDescription, Order = 30, KeyBindings = ["Ctrl+Grave"], Icon = IntellijIcons.FileTypes.Shell })
                .Add("terminal.new", c => c.NewCommand, new CommandOptions { Title = L10n.CommandTerminalNew, Description = L10n.CommandTerminalNewDescription, Order = 31, KeyBindings = ["Ctrl+Shift+Grave"], Icon = IntellijIcons.General.Add })
                .Add("terminal.new-in-editor", c => c.NewInEditorCommand, new CommandOptions { Title = L10n.CommandTerminalNewInEditor, Description = L10n.CommandTerminalNewInEditorDescription, Order = 32, Icon = IntellijIcons.General.Layout })
                .Add("terminal.clear", c => c.ClearCommand, new CommandOptions { Title = L10n.CommandTerminalClear, Description = L10n.CommandTerminalClearDescription, Order = 33, Icon = IntellijIcons.General.Delete })
                .Add("terminal.close", c => c.CloseCommand, new CommandOptions { Title = L10n.CommandTerminalClose, Description = L10n.CommandTerminalCloseDescription, Order = 34, KeyBindings = ["Ctrl+Shift+W"], Icon = IntellijIcons.General.Close }));
    }
}

public static class WorkbenchFeaturesServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        public void AddNoqaroWorkbenchFeatures()
        {
            services.AddSingleton<WorkspaceManifestTransferService>();
            services.AddSingleton<WorkspaceMountDialogService>();
            services.AddSingleton<TerminalProfileService>();
            services.AddSingleton<ExtensionFocusRequestStore>();
            services.AddSingleton<AboutDialogLauncher>();
            services.AddSingleton<SettingsDialogLauncher>();
        }
    }
}
