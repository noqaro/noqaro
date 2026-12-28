using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Noqaro.Jewel.Controls;
using Noqaro.Jewel.Icons;
using Xunit;

namespace Noqaro.Jewel.Tests;

public sealed class QuickPickTests
{
    [AvaloniaFact]
    public void ActionPopupMode_HidesFilterForSmallList_ShowsCenteredTitle_AndSkipsDisabledAndGroupHeaders()
    {
        var disabled = new QuickPickItem<string>("locked", "Locked", AllIconsKeys.Status.Warning, Group: "Git", IsEnabled: false, Tooltip: "Read-only");
        var first = new QuickPickItem<string>("commit", "Commit...", AllIconsKeys.General.Edit, Detail: "Ctrl+K", Group: "Git");
        var second = new QuickPickItem<string>("history", "Show History...", Icon: null, Group: "Local History");

        var picker = new QuickPick
        {
            Title = "VCS Operations",
            AdText = "Hold Shift for options",
            FilterMode = QuickPickFilterMode.Auto,
        };
        picker.SetItems([disabled, first, second]);

        var window = new Window { Width = 400, Height = 300, Content = picker };
        window.Show();
        window.UpdateLayout();

        // <= 6 items in Auto mode -> Action Popup (centered title, no filter bar)
        Assert.False(picker.IsFilterVisible);
        Assert.True(picker.ShowCenteredTitle);
        Assert.False(picker.ShowSplitHeader);
        Assert.Equal("Hold Shift for options", picker.AdText);

        // DisplayEntries = [Group("Git"), disabled, first, Group("Local History"), second]
        Assert.Equal(5, picker.DisplayEntries.Count);
        Assert.IsType<QuickPickGroupHeaderEntry>(picker.DisplayEntries[0]);
        var secondEntry = Assert.IsType<QuickPickItemEntry>(picker.DisplayEntries[4]);
        Assert.True(secondEntry.ReserveIconSlot); // Unified icon gutter because other items have icons

        // Initial selection skips group header and disabled item -> selects 'first'
        Assert.Same(first, picker.SelectedItem);

        // Down skips group header ("Local History") -> selects 'second'
        picker.MoveSelection(1);
        Assert.Same(second, picker.SelectedItem);

        // Down wraps past group header and disabled -> back to 'first'
        picker.MoveSelection(1);
        Assert.Same(first, picker.SelectedItem);

        window.Close();
    }

    [AvaloniaFact]
    public void SearchableMode_ShowsSplitHeader_FiltersByTitleDetailAndGroup()
    {
        var first = new QuickPickItem<string>("txt", "Text Editor", AllIconsKeys.General.Edit, Detail: ".txt", Group: "Built-in");
        var second = new QuickPickItem<string>("todo", "Todo Board", AllIconsKeys.General.ShowAsTree, Detail: ".noqtodo", Group: "Extensions");

        var picker = new QuickPick
        {
            Title = "Open With",
            Subtitle = "Untitled-1.txt",
            FilterMode = QuickPickFilterMode.Always,
        };
        picker.SetItems([first, second]);

        var window = new Window { Width = 500, Height = 300, Content = picker };
        window.Show();
        window.UpdateLayout();

        Assert.True(picker.IsFilterVisible);
        Assert.False(picker.ShowCenteredTitle);
        Assert.True(picker.ShowSplitHeader);

        // Filter by Detail ('.noqtodo')
        picker.SearchText = "noqtodo";
        Assert.Equal(2, picker.DisplayEntries.Count); // Group("Extensions") + second
        Assert.Same(second, picker.SelectedItem);

        window.Close();
    }

    [AvaloniaFact]
    public async Task AsyncSelectionHandler_ShowsInPlaceFeedback_RemovesRejectedItem_AndClosesOnAccept()
    {
        var blocked = new QuickPickItem<string>("blocked", "Blocked Editor");
        var valid = new QuickPickItem<string>("valid", "Valid Editor");

        var picker = new QuickPick();
        picker.SetItems([blocked, valid]);

        QuickPickItemBase? closedResult = null;
        var closeCount = 0;
        picker.Completed += (_, result) =>
        {
            closeCount++;
            closedResult = result;
        };

        picker.AsyncSelectionHandler = (item, _) =>
        {
            var typed = (QuickPickItem<string>)item;
            return typed.Value == "blocked"
                ? ValueTask.FromResult<QuickPickFeedback?>(QuickPickFeedback.Warning("Incompatible model", removeSelectedItem: true))
                : ValueTask.FromResult<QuickPickFeedback?>(null);
        };

        var window = new Window { Width = 500, Height = 300, Content = picker };
        window.Show();
        window.UpdateLayout();

        // Selecting blocked item keeps picker open, shows warning banner, and removes blocked item
        await picker.ConfirmItemAsync(blocked);
        Assert.Equal(0, closeCount);
        Assert.True(picker.HasFeedback);
        Assert.Equal("Incompatible model", picker.FeedbackMessage);
        Assert.Equal(BannerSeverity.Warning, picker.FeedbackSeverity);
        Assert.Single(picker.DisplayEntries);
        Assert.Same(valid, picker.SelectedItem);

        // Selecting valid item closes picker with 'valid'
        await picker.ConfirmItemAsync(valid);
        Assert.Equal(1, closeCount);
        Assert.Same(valid, closedResult);

        window.Close();
    }

    [AvaloniaFact]
    public void EscapeKey_ClosesQuickPickWithNullResult()
    {
        var picker = new QuickPick { Title = "Choose" };
        picker.SetItems([new QuickPickItem<int>(1, "Item 1")]);

        var closed = false;
        QuickPickItemBase? closedResult = new QuickPickItem<int>(99, "Sentinel");
        picker.Completed += (_, result) =>
        {
            closed = true;
            closedResult = result;
        };

        var window = new Window { Width = 500, Height = 300, Content = picker };
        window.Show();
        window.UpdateLayout();

        picker.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.True(closed);
        Assert.Null(closedResult);

        window.Close();
    }

    [AvaloniaFact]
    public async Task PopupWindow_EnforcesSingleInstancePerGroup_AndCompletesOnDismiss()
    {
        var owner = new Window { Width = 640, Height = 400, Content = new Border() };
        owner.Show();
        owner.UpdateLayout();

        var first = new PopupWindow { Content = new TextBlock { Text = "First" } };
        first.ShowOwned(owner, groupKey: "test-group");

        var second = new PopupWindow { Content = new TextBlock { Text = "Second" } };
        second.ShowOwned(owner, groupKey: "test-group");

        // Opening a second popup in the same group automatically dismisses the first
        Assert.Null(await first.CompletionTask);

        second.Complete("selected");
        Assert.Equal("selected", await second.CompletionTask);

        owner.Close();
    }
}
