using Avalonia.Controls;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Gallery.Controls;

namespace Noqaro.Jewel.Gallery.Pages;

public sealed class DialogAndPopupPage : GalleryPageView
{
    public DialogAndPopupPage()
        : base(
            "Dialog, MessageBox & JewelPopup",
            "Layout & Window",
            "模态/非模态系统窗口对话框（DialogWrapper 规范）、MessageBox 与可固定瞬态 JewelPopup。",
            BuildPlayground(),
            DocsMarkdown)
    {
    }

    private static Control BuildPlayground()
    {
        var modalBtn = new Button { Content = "Open Modal Dialog", Classes = { "default" } };
        modalBtn.Click += async (_, _) =>
        {
            await Dialog.ShowStandardAsync(
                new TextBlock { Text = "Standard modal dialog content.", Margin = new Avalonia.Thickness(16) },
                vm: null,
                owner: modalBtn,
                options: new DialogOptions
                {
                    Title = "Modal Dialog",
                    SizePreset = DialogSizePreset.Small,
                    Buttons = DialogButton.OKCancel,
                });
        };

        var msgBtn = new Button { Content = "Open MessageBox" };
        msgBtn.Click += async (_, _) =>
        {
            await MessageBox.ShowAsync(msgBtn, "Operation completed successfully.", "Information", MessageBoxIcon.Information, MessageBoxButton.OK);
        };

        var popup = new JewelPopup
        {
            Title = "Process List",
            CanPin = true,
            IsOpen = true,
            AdText = "Press Esc to dismiss",
            Width = 340,
            Content = new TextBlock { Text = "Indexing workspace...", Margin = new Avalonia.Thickness(12) },
        };

        return GallerySectionHelper.PageStack(
            GallerySectionHelper.Section("系统窗口对话框与消息框", GallerySectionHelper.WrapRow(modalBtn, msgBtn)),
            GallerySectionHelper.Section("JewelPopup 瞬态浮层容器", popup));
    }

    private const string DocsMarkdown = """
        ```csharp
        await Dialog.ShowStandardAsync(view, vm, owner, new DialogOptions { Title = "Settings", SizePreset = DialogSizePreset.Large });
        await MessageBox.ShowAsync(owner, "Delete item?", "Confirm", MessageBoxIcon.Warning, MessageBoxButton.OKCancel);
        ```
        """;
}
