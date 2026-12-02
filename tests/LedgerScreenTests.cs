using Kiln;
using Xunit;

namespace KilnStorageTerminal.Tests;

// The ledger's screen (0.8.0, Kiln's UI kit): the pure rules behind what it shows.
public sealed class LedgerScreenTests
{
    private static readonly TerminalPanel.NamedStock[] Stock =
        [new("Amber", 7, 12), new("Iron Bars", 9, 386), new("Oak Logs", 3, 2410), new("Wolf Pelts", 11, 386)];

    [Fact]
    public void StockKeepsNameOrderOrPutsTheLargestCountsFirst()
    {
        Assert.Same(Stock, TerminalPanel.Sort(Stock, 0));
        Assert.Equal(new uint[] { 3, 9, 11, 7 }, TerminalPanel.Sort(Stock, 1).Select(row => row.Id));
        Assert.Equal(new uint[] { 11 }, TerminalPanel.View(Stock, " PELTS ", 1).Select(row => row.Id));
        Assert.Equal(new uint[] { 3, 9, 11 }, TerminalPanel.View(Stock, "s", 1).Select(row => row.Id));
        Assert.Empty(TerminalPanel.View(Stock, "obsidian", 1));
    }

    [Fact]
    public void ChestSearchMatchesNamesOnlyAndStatesComeInWords()
    {
        BindingRow[] chests =
        [
            new(Guid.NewGuid(), "Kitchen Chest", Present: true, Paid: true),
            new(Guid.NewGuid(), "Forge Chest", Present: false, Paid: true),
            new(Guid.NewGuid(), "Old Crate", Present: false, Missing: true)
        ];
        Assert.Same(chests, TerminalPanel.ChestRows(chests, "  "));
        Assert.Equal(new[] { "Kitchen Chest", "Forge Chest" }, TerminalPanel.ChestRows(chests, "CHEST").Select(row => row.Name));
        Assert.Equal(("In reach", UiTone.Ok), TerminalPanel.ChestState(chests[0]));
        Assert.Equal(("Out of reach", UiTone.Warn), TerminalPanel.ChestState(chests[1]));
        Assert.Equal(("Missing", UiTone.Bad), TerminalPanel.ChestState(chests[2]));
        NearbyRow[] nearby = [new(new(10), "Sunspire Chest", 42), new(new(11), "Crate", 12)];
        Assert.Equal(new EntityId(10), Assert.Single(TerminalPanel.NearbyRows(nearby, "sun")).Entity);
    }

    [Fact]
    public void FootMessageBadgesWorkWarningsAndOldReadingsButNotPlainMessages()
    {
        Assert.Equal(new("Withdrawing items…", "Working", UiTone.Info), TerminalPanel.Status("old", true, true, "Withdrawing items…"));
        Assert.Equal("Last reading", TerminalPanel.Status("", false, true, null).Badge);
        Assert.StartsWith("Last available reading", TerminalPanel.Status("", false, true, null).Text);
        Assert.Equal(new("Transfers are unavailable right now.", "Warning", UiTone.Warn),
            TerminalPanel.Status("Transfers are unavailable right now.", true, false, null));
        Assert.Equal(new("3 items moved to your backpack.", null, UiTone.Neutral),
            TerminalPanel.Status("3 items moved to your backpack.", false, false, null));
        Assert.Equal("", TerminalPanel.Status("", false, false, null).Text);
    }

    [Fact]
    public void HintsAreOneListPerViewAndDeviceAndBackSaysWhereItGoes()
    {
        var pad = TerminalPanel.HintsFor(TerminalPanel.PageMode.Items, pad: true, steps: false);
        Assert.Same(pad, TerminalPanel.HintsFor(TerminalPanel.PageMode.Items, pad: true, steps: false));
        Assert.Contains(pad, hint => hint.Action == UiHintAction.Search && hint.Label == "Split");
        Assert.Contains(pad, hint => hint.Action == UiHintAction.Alt && hint.Label == "Move");
        Assert.Equal("Close", pad[^1].Label);
        var keys = TerminalPanel.HintsFor(TerminalPanel.PageMode.Items, pad: false, steps: false);
        Assert.Contains(keys, hint => hint.Key == "Shift");
        Assert.Contains(keys, hint => hint.Key == "Ctrl");
        Assert.Equal("Back", TerminalPanel.HintsFor(TerminalPanel.PageMode.Nearby, pad: true, steps: true)[^1].Label);
        // Esc always closes a Kiln screen: the keyboard's Back legend never says Back
        Assert.Equal("Close", TerminalPanel.HintsFor(TerminalPanel.PageMode.Nearby, pad: false, steps: true)[^1].Label);
        Assert.All(Enum.GetValues<TerminalPanel.PageMode>(), mode =>
            Assert.Equal(UiHintAction.Back, TerminalPanel.HintsFor(mode, false, false)[^1].Action));
        // a narrow window keeps the hints that are not in the inspector, and Back
        Assert.Equal(new[] { UiHintAction.Search, UiHintAction.Back },
            TerminalPanel.HintsFor(TerminalPanel.PageMode.Items, pad: false, steps: false, compact: true).Select(hint => hint.Action));
        Assert.Equal(new[] { UiHintAction.Alt, UiHintAction.Search, UiHintAction.Back },
            TerminalPanel.HintsFor(TerminalPanel.PageMode.Items, pad: true, steps: false, compact: true).Select(hint => hint.Action));
        Assert.NotSame(keys, TerminalPanel.HintsFor(TerminalPanel.PageMode.Items, pad: false, steps: false, compact: true));
    }

    [Theory]
    [InlineData(900, 270, 80, 8, false, 3, 294, 80)]
    [InlineData(500, 270, 80, 8, false, 1, 500, 80)]
    [InlineData(880, 64, 0, 8, true, 13, 60, 60)]
    [InlineData(40, 64, 0, 8, true, 1, 40, 40)]
    public void GridsFitTilesOfAtLeastTheirWidthAndSlotsOfAtMostTheirSide(float width, float cell, float height, float gap, bool square,
        int columns, float cellW, float cellH)
    {
        var grid = TerminalPanel.Grid.Of(width, cell, height, gap, square);
        Assert.Equal(columns, grid.Columns);
        Assert.Equal(cellW, grid.CellW);
        Assert.Equal(cellH, grid.CellH);
        Assert.True(grid.Columns * grid.CellW + (grid.Columns - 1) * gap <= width);
        Assert.Equal(0, grid.Rows(0));
        Assert.Equal(2, grid.Rows(grid.Columns + 1));
        Assert.Equal(2 * cellH + gap, grid.Height(2));
    }

    [Fact]
    public void SlotCountsShortenPastFourDigits()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal("9,999", LedgerLook.Short(9_999));
            Assert.Equal("12.4k", LedgerLook.Short(12_400));
            Assert.Equal("124k", LedgerLook.Short(124_400));
            Assert.Equal("1.2M", LedgerLook.Short(1_240_000));
            Assert.Equal("3.5B", LedgerLook.Short(3_500_000_000));
            Assert.Equal("1000k", LedgerLook.Short(999_999));
            Assert.Equal("120.4B", LedgerLook.Short(120_400_000_000));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void TilesShowCountsAndNamesNeverRawIds()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal("2,410", new TerminalPanel.NamedStock("Oak Logs", 3, 2410).CountText);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
        Assert.DoesNotContain("0x", TerminalPanel.UnknownItem);
        // a search still finds a row by its id
        Assert.Equal(new uint[] { 9 }, TerminalPanel.Search(Stock, "0x00000009").Select(row => row.Id));
    }

    [Fact]
    public void EmptyBackpackInspectorUsesTheEmblemInsteadOfAnItemZeroImage()
    {
        var empty = new BackpackRow(SlotId.Of(new(701), 1), default, 0, default, 0);
        Assert.Null(TerminalPanel.BagInspectorFace(empty));
        Assert.Null(TerminalPanel.BagInspectorFace(empty with { Shown = new(99) }));
    }

    [Fact]
    public void FilledBackpackInspectorKeepsTheItemsShownFace()
    {
        var filled = new BackpackRow(SlotId.Of(new(701), 1), new(7), 3, default, 0);
        Assert.Equal(new ItemId(7), TerminalPanel.BagInspectorFace(filled));
        Assert.Equal(new ItemId(99), TerminalPanel.BagInspectorFace(filled with { Shown = new(99) }));
    }

    [Fact]
    public void UnbindAllSaysHowManyPagesReturn()
    {
        Assert.Equal("Unbind the one bound chest? Its Ledger Page returns to your backpack.", TerminalPanel.UnbindAllQuestion(1, 1));
        Assert.Equal("Unbind all 4 chests? Their 3 Ledger Pages return to your backpack.", TerminalPanel.UnbindAllQuestion(4, 3));
        Assert.EndsWith("so no page returns.", TerminalPanel.UnbindAllQuestion(2, 0));
    }
}
