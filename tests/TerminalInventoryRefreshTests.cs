using Kiln;
using Xunit;

namespace KilnStorageTerminal.Tests;

public sealed class TerminalInventoryRefreshTests
{
    [Fact]
    public void StockRefreshRetainsTheTopItemAndPartialRow()
    {
        var scroll = new TerminalGridScroll();
        ulong[] before = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        scroll.Remember(before.Length, 3, 20, 44, i => before[i]);
        scroll.ContentsChanged();

        ulong[] after = [20, 21, 22, .. before];
        Assert.Equal(64f, scroll.ScrollTarget(after.Length, 3, 20, i => after[i])!.Value, 3);
    }

    [Fact]
    public void StockRefreshDoesNotOverrideScrollingWhenTheAnchorRowStaysPut()
    {
        var scroll = new TerminalGridScroll();
        ulong[] items = [1, 2, 3, 4, 5, 6, 7, 8, 9];
        scroll.Remember(items.Length, 3, 20, 24, i => items[i]);
        scroll.ContentsChanged();

        Assert.Null(scroll.ScrollTarget(items.Length, 3, 20, i => items[i]));
    }

    [Fact]
    public void GridResizeRetainsTheAnchorAndSearchCanResetTheGrid()
    {
        var scroll = new TerminalGridScroll();
        ulong[] items = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];
        scroll.Remember(items.Length, 3, 20, 44, i => items[i]);

        Assert.Equal(80f, scroll.ScrollTarget(items.Length, 2, 25, i => items[i])!.Value, 3);
        scroll.ResetTop();
        Assert.Equal(0f, scroll.ScrollTarget(1, 2, 25, i => items[i]));
    }

    [Fact]
    public void BackpackSelectionUpdatesCountsButDoesNotSelectReplacementStacks()
    {
        var slot = SlotId.Of(new(701), 3);
        var selected = new BackpackRow(slot, new(7), 36, default, 0);
        var updated = selected with { Count = 35 };
        Assert.Equal(updated, TerminalPanel.RefreshBagSelection(selected, [updated]));
        Assert.Null(TerminalPanel.RefreshBagSelection(selected, [selected with { Item = new(8) }]));
        Assert.Null(TerminalPanel.RefreshBagSelection(selected, [selected with { Slot = SlotId.Of(new(701), 4) }]));
        var gear = selected with { Count = 1, ItemEntity = new(1020), Stamp = 1 };
        Assert.Equal(gear, TerminalPanel.RefreshBagSelection(gear, [gear]));
        Assert.Null(TerminalPanel.RefreshBagSelection(gear, [gear with { Stamp = 2 }]));
    }
}
