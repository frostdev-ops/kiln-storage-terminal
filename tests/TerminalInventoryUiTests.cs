using Kiln;
using System.Numerics;
using Xunit;
using GestureModifier = KilnStorageTerminal.TerminalInventoryDrag.Modifier;

namespace KilnStorageTerminal.Tests;

public sealed class TerminalInventoryUiTests
{
    [Fact]
    public void SplitAllowsOnlyPositiveQuantitiesThatLeaveAnItemBehind()
    {
        Assert.Equal(0, TerminalPanel.SplitLimit(1));
        Assert.Equal(1, TerminalPanel.SplitLimit(2));
        Assert.Equal(6, TerminalPanel.SplitLimit(7));
        Assert.Equal(1, TerminalPanel.SplitLimit(1, fromDrop: true));
        Assert.Equal(7, TerminalPanel.SplitLimit(7, fromDrop: true));
        Assert.Equal(LedgerItemRequest.MaxQuantity, TerminalPanel.SplitLimit(long.MaxValue));
    }

    [Fact]
    public void SplitSliderValuesBecomeWholeAmountsInsideTheLimit()
    {
        Assert.Equal(6, TerminalPanel.SplitAmount(6, 6));
        Assert.Equal(3, TerminalPanel.SplitAmount(2.6f, 6));
        Assert.Equal(1, TerminalPanel.SplitAmount(0, 6));
        Assert.Equal(1, TerminalPanel.SplitAmount(-4, 6));
        Assert.Equal(6, TerminalPanel.SplitAmount(7.4f, 6));
        Assert.Equal(6, TerminalPanel.SplitAmount(1e12f, 6));
        Assert.Equal(1, TerminalPanel.SplitAmount(float.NaN, 6));
        Assert.Equal(0, TerminalPanel.SplitAmount(3, 0));
    }

    [Fact]
    public void ATypedAmountMovesOnlyWhenEnterEndsTheEdit()
    {
        Assert.True(TerminalPanel.TypedAndEntered(submitted: true, enter: true, mouseDown: false));
        // a click elsewhere (Cancel, a quick pick, the window) ends the edit too: it keeps the number, it moves nothing
        Assert.False(TerminalPanel.TypedAndEntered(submitted: true, enter: false, mouseDown: true));
        Assert.False(TerminalPanel.TypedAndEntered(submitted: true, enter: true, mouseDown: true));
        // Tab, or the controller's A, ends it without Enter
        Assert.False(TerminalPanel.TypedAndEntered(submitted: true, enter: false, mouseDown: false));
        Assert.False(TerminalPanel.TypedAndEntered(submitted: false, enter: true, mouseDown: false));
    }

    [Fact]
    public void ControllerSearchOffersContinuationsInsideLocalizedNames()
    {
        TerminalPanel.NamedStock[] rows = [new("Blue Amber", 1, 2), new("Café Amethyst", 2, 3)];
        Assert.Equal(new[] { "b", "e" }, TerminalPanel.SearchLetters(rows, "am"));
        Assert.Contains("é", TerminalPanel.SearchLetters(rows, "caf"));
        Assert.Contains(" ", TerminalPanel.SearchLetters(rows, "blue"));
        Assert.Empty(TerminalPanel.SearchLetters(rows, "unknown"));
    }

    [Fact]
    public void BackpackDropTargetsAcceptOnlyAnEmptySlotOrMatchingPlainStack()
    {
        var slot = SlotId.Of(new(701), 1);
        BackpackRow empty = new(slot, default, 0, default, 0);
        var stack = empty with { Item = new(7), Count = 3 };
        Assert.True(TerminalPanel.Accepts(empty, 7));
        Assert.True(TerminalPanel.Accepts(stack, 7));
        Assert.True(TerminalPanel.Accepts(stack, 7, stackLimit: 5));
        Assert.False(TerminalPanel.Accepts(stack, 7, stackLimit: 3));
        Assert.False(TerminalPanel.Accepts(stack, 8));
        Assert.False(TerminalPanel.Accepts(stack with { ItemEntity = new(900), Stamp = 100 }, 7));
    }

    [Fact]
    public void MouseDropCanEnterTheTargetOnTheReleaseFrameAndIsDeliveredOnce()
    {
        var drag = new TerminalInventoryDrag();
        var carried = new BackpackRow(SlotId.Of(new(701), 1), new(7), 13, default, 0);
        var source = new TerminalInventoryDrag.Source(42, WholeStack: true, Stock: null, carried);
        var storage = new TerminalInventoryDrag.Area(0, 0, 120, 100);

        drag.Update(new Vector2(35, 180), held: true, 42, threshold: 6);
        drag.Begin(source, new(20, 160, 72, 212));
        drag.Update(new Vector2(35, 125), held: true, 42, threshold: 6);
        Assert.Equal(source, drag.Dragging);
        Assert.False(drag.IsOver(storage));

        drag.Update(new Vector2(35, 78), held: false, 42, threshold: 6);
        Assert.True(drag.Released);
        Assert.Equal(source, drag.Dragging);
        Assert.True(drag.TryDrop(storage));
        Assert.False(drag.TryDrop(storage));
        Assert.Null(drag.Dragging);
    }

    [Fact]
    public void MouseDragPreservesItsWitnessAcrossASkippedMotionFrame()
    {
        var drag = new TerminalInventoryDrag();
        var stored = new TerminalPanel.NamedStock("Amber", 7, 4);
        var source = new TerminalInventoryDrag.Source(4, WholeStack: false, stored, Backpack: null);
        drag.Update(new Vector2(12, 12), held: true, 4, threshold: 6);
        drag.Begin(source, new(0, 0, 70, 70));

        drag.Update(new Vector2(12, 135), held: false, 4, threshold: 6);
        Assert.Equal(source, drag.Dragging);
        Assert.True(drag.TryDrop(new(0, 123, 80, 155)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShiftClickQuickMovesOnlyOnReleaseOverThePressedSlot(bool fromBackpack)
    {
        var drag = new TerminalInventoryDrag();
        var slot = new TerminalInventoryDrag.Area(20, 160, 72, 212);
        var bag = new BackpackRow(SlotId.Of(new(701), 1), new(7), 13, default, 0);
        var source = fromBackpack
            ? new TerminalInventoryDrag.Source(42, false, null, bag)
            : new TerminalInventoryDrag.Source(42, false, new("Amber", 7, 200), null);
        var other = fromBackpack
            ? source with { Backpack = bag with { Slot = SlotId.Of(new(701), 2) } }
            : source with { Stock = new("Flintstone", 8, 100) };
        drag.Update(new(35, 180), true, 42, 6);
        drag.Begin(source, slot, GestureModifier.Shift);
        Assert.Equal(GestureModifier.None, drag.TakeClick(source, slot));

        drag.Update(new(37, 181), false, 42, 6);
        Assert.Null(drag.Dragging);
        Assert.False(drag.TryDrop(slot));
        Assert.Equal(GestureModifier.None, drag.TakeClick(other, slot));
        Assert.Equal(GestureModifier.None, drag.TakeClick(source, new(20, 160, 36, 212)));
        Assert.Equal(GestureModifier.Shift, drag.TakeClick(source, slot));
        Assert.Equal(GestureModifier.None, drag.TakeClick(source, slot));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShiftDragPinsWholeStackAndUsesOnlyTheDropTarget(bool fromBackpack)
    {
        var drag = new TerminalInventoryDrag();
        var slot = new TerminalInventoryDrag.Area(20, 160, 72, 212);
        var target = new TerminalInventoryDrag.Area(20, 60, 72, 112);
        var source = fromBackpack
            ? new TerminalInventoryDrag.Source(42, false, null,
                new(SlotId.Of(new(701), 1), new(7), 13, default, 0))
            : new TerminalInventoryDrag.Source(42, false, new("Amber", 7, 200), null);
        drag.Update(new(35, 180), true, 42, 6);
        drag.Begin(source, slot, GestureModifier.Shift);

        // The pointer can arrive at the target on the release frame.
        drag.Update(new(35, 95), false, 42, 6);
        // (0.8.2: and Half, which within the backpack moves half the stack)
        Assert.Equal(source with { WholeStack = true, Half = true }, drag.Dragging);
        Assert.False(drag.AwaitingModifiedClick);
        Assert.Equal(GestureModifier.None, drag.TakeClick(source, slot));
        Assert.True(drag.TryDrop(target));
        Assert.False(drag.TryDrop(target));
    }

    [Fact]
    public void ShiftGestureThatCrossesTheThresholdCannotBecomeAClickAgain()
    {
        var drag = new TerminalInventoryDrag();
        var slot = new TerminalInventoryDrag.Area(20, 160, 72, 212);
        var source = new TerminalInventoryDrag.Source(42, false, new("Amber", 7, 200), null);
        drag.Update(new(35, 180), true, 42, 6);
        drag.Begin(source, slot, GestureModifier.Shift);
        drag.Update(new(35, 168), true, 42, 6);
        drag.Update(new(35, 180), false, 42, 6);
        Assert.Equal(GestureModifier.None, drag.TakeClick(source, slot));
        drag.FinishFrame();
        Assert.Equal(GestureModifier.None, drag.TakeClick(source, slot));
        Assert.Null(drag.Dragging);
    }

    [Fact]
    public void ShiftClickDiscardsThePressWhenReadingChanges()
    {
        var drag = new TerminalInventoryDrag();
        var slot = new TerminalInventoryDrag.Area(20, 160, 72, 212);
        var source = new TerminalInventoryDrag.Source(42, false, new("Amber", 7, 200), null);
        drag.Update(new(35, 180), true, 42, 6);
        drag.Begin(source, slot, GestureModifier.Shift);
        drag.Update(new(35, 180), false, 43, 6);
        Assert.Equal(GestureModifier.None, drag.TakeClick(source, slot));
        Assert.Equal(GestureModifier.None, drag.TakeClick(source with { Reading = 43 }, slot));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CtrlClickRequestsASplitOnlyOnReleaseOverTheSource(bool fromBackpack)
    {
        var drag = new TerminalInventoryDrag();
        var slot = new TerminalInventoryDrag.Area(20, 160, 72, 212);
        var source = SplitSource(fromBackpack);
        drag.Update(new(35, 180), true, 42, 6);
        drag.Begin(source, slot, GestureModifier.Ctrl);
        Assert.Equal(GestureModifier.None, drag.TakeClick(source, slot));

        drag.Update(new(37, 181), false, 42, 6);
        Assert.Null(drag.Dragging);
        Assert.False(drag.TryDrop(slot));
        Assert.Equal(GestureModifier.Ctrl, drag.TakeClick(source, slot));
        Assert.Equal(GestureModifier.None, drag.TakeClick(source, slot));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CtrlDragCarriesSplitIntentUntilAValidRelease(bool fromBackpack)
    {
        var drag = new TerminalInventoryDrag();
        var slot = new TerminalInventoryDrag.Area(20, 160, 72, 212);
        var target = new TerminalInventoryDrag.Area(20, 60, 72, 112);
        var source = SplitSource(fromBackpack);
        drag.Update(new(35, 180), true, 42, 6);
        drag.Begin(source, slot, GestureModifier.Ctrl);
        drag.Update(new(35, 130), true, 42, 6);
        Assert.Equal("Split", drag.Dragging!.Value.AmountLabel);
        Assert.False(drag.TryDrop(target));

        drag.Update(new(35, 95), false, 42, 6);
        Assert.Equal(source with { Split = true }, drag.Dragging);
        Assert.Equal(GestureModifier.None, drag.TakeClick(source, slot));
        Assert.False(drag.TryDrop(slot));
        Assert.True(drag.TryDrop(target));
        Assert.False(drag.TryDrop(target));
    }

    private static TerminalInventoryDrag.Source SplitSource(bool fromBackpack) => fromBackpack
        ? new(42, false, null, new(SlotId.Of(new(701), 1), new(7), 13, default, 0))
        : new(42, false, new("Amber", 7, 200), null);

    [Fact]
    public void MouseClickAndMissedDropDoNotLeakIntoNextFrame()
    {
        var stored = new TerminalPanel.NamedStock("Amber", 7, 4);
        var source = new TerminalInventoryDrag.Source(4, false, stored, null);
        var target = new TerminalInventoryDrag.Area(0, 0, 30, 30);
        var drag = new TerminalInventoryDrag();
        drag.Update(new Vector2(12, 12), held: true, 4, threshold: 6);
        drag.Begin(source, target);
        drag.Update(new Vector2(13, 12), held: false, 4, threshold: 6);
        Assert.False(drag.TryDrop(target));

        drag.Update(new Vector2(12, 12), held: true, 4, threshold: 6);
        drag.Begin(source, target);
        drag.Update(new Vector2(12, 50), held: false, 4, threshold: 6);
        Assert.False(drag.TryDrop(target));
        drag.FinishFrame();
        drag.Update(new Vector2(12, 22), held: false, 4, threshold: 6);
        Assert.False(drag.TryDrop(target));
    }

    [Fact]
    public void MouseDragCancelsWhenFocusLossClearsThePointer()
    {
        var drag = new TerminalInventoryDrag();
        drag.Update(new Vector2(13, 14), held: true, 12, threshold: 6);
        drag.Begin(new(12, false, new TerminalPanel.NamedStock("Amber", 7, 4), null), new(0, 0, 64, 64));
        drag.Update(new Vector2(52, 45), held: true, 12, threshold: 6);
        Assert.NotNull(drag.Dragging);

        drag.Update(null, held: false, 12, threshold: 6);
        Assert.Null(drag.Dragging);
        drag.Update(new Vector2(52, 45), held: false, 12, threshold: 6);
        Assert.False(drag.TryDrop(new(45, 40, 90, 80)));
    }

    [Theory]
    [InlineData(15u)]
    [InlineData(null)]
    public void MouseDragCancelsWhenTheReadingChangesOrTransfersBecomeUnavailable(uint? reading)
    {
        var drag = new TerminalInventoryDrag();
        drag.Update(new Vector2(13, 14), held: true, 12, threshold: 6);
        drag.Begin(new(12, false, new TerminalPanel.NamedStock("Amber", 7, 4), null), new(0, 0, 64, 64));
        drag.Update(new Vector2(29, 45), held: true, 12, threshold: 6);
        Assert.NotNull(drag.Dragging);

        drag.Update(new Vector2(30, 50), held: false, reading, threshold: 6);
        Assert.Null(drag.Dragging);
        Assert.False(drag.TryDrop(new(15, 20, 80, 80)));
    }

    [Fact]
    public void IconKeepsTheOriginalGrabPointAcrossPanesAndStaysOnScreen()
    {
        var drag = new TerminalInventoryDrag();
        TerminalInventoryDrag.Area viewport = new(8, 8, 600, 400);
        drag.Update(new(148, 43), true, 9, 4);
        drag.Begin(new(9, false, new TerminalPanel.NamedStock("Amber", 7, 200), null), new(100, 40, 156, 96));
        Assert.Null(drag.PreviewBounds(viewport));
        drag.Update(new(270, 204), true, 9, 4);
        Assert.Equal(new TerminalInventoryDrag.Area(222, 201, 278, 257), drag.PreviewBounds(viewport));
        drag.Update(new(0, 398), true, 9, 4);
        Assert.Equal(new TerminalInventoryDrag.Area(8, 344, 64, 400), drag.PreviewBounds(viewport));
        drag.Update(new(120, 201), false, 9, 4);
        Assert.Null(drag.PreviewBounds(viewport));
        Assert.True(drag.TryDrop(new(110, 198, 150, 220)));
    }

    // A stored item's tile as the page draws it at one unit a pixel: 270 by 120 (larger text makes it taller), its icon in a
    // 58 well 9 + 3 in from the left, centred down: (112, 71) to (170, 129).
    private static readonly TerminalInventoryDrag.Area TallTile = new(100, 40, 370, 160);
    private static TerminalInventoryDrag.Area TallWell => TerminalPanel.StockWell(100, 40, 120, 9, 3, 58);

    [Fact]
    public void AStoredItemsIconWellIsAtMost58AndCentredDownTheTilesLeft()
    {
        Assert.Equal(new TerminalInventoryDrag.Area(112, 71, 170, 129), TallWell);
        // a short tile: the well shrinks to fit its padding
        Assert.Equal(new TerminalInventoryDrag.Area(112, 49, 154, 91), TerminalPanel.StockWell(100, 40, 60, 9, 3, 58));
    }

    [Fact]
    public void IconGrabbedByATilesNameIsHeldNearItsCornerAndStaysOnScreen()
    {
        var drag = new TerminalInventoryDrag();
        TerminalInventoryDrag.Area viewport = new(8, 8, 900, 500);
        // the review's case: a press on the name of a tall tile, inside the tile's height from its left but not on its icon
        drag.Update(new(200, 95), true, 9, 4);
        drag.Begin(new(9, false, new TerminalPanel.NamedStock("Amber", 7, 200), null), TallTile, icon: TallWell);
        drag.Update(new(400, 300), true, 9, 4);
        // the 58 icon, the cursor a quarter of it in from its top-left corner (not 100, 55 into a 120 square)
        var held = drag.PreviewBounds(viewport)!.Value;
        Assert.Equal(new TerminalInventoryDrag.Area(385.5f, 285.5f, 443.5f, 343.5f), held);
        Assert.True(held.Contains(new(400, 300)));
        // kept on screen at the edges
        drag.Update(new(899, 499), true, 9, 4);
        Assert.Equal(new TerminalInventoryDrag.Area(842, 442, 900, 500), drag.PreviewBounds(viewport));
        drag.Update(new(0, 0), true, 9, 4);
        Assert.Equal(new TerminalInventoryDrag.Area(8, 8, 66, 66), drag.PreviewBounds(viewport));
    }

    [Fact]
    public void IconGrabbedOnATallTilesWellIsHeldWhereItWasPressed()
    {
        var drag = new TerminalInventoryDrag();
        TerminalInventoryDrag.Area viewport = new(8, 8, 900, 500);
        drag.Update(new(141, 100), true, 9, 4);
        drag.Begin(new(9, false, new TerminalPanel.NamedStock("Amber", 7, 200), null), TallTile, icon: TallWell);
        drag.Update(new(400, 300), true, 9, 4);
        Assert.Equal(new TerminalInventoryDrag.Area(371, 271, 429, 329), drag.PreviewBounds(viewport));
    }

    [Fact]
    public void AnIconGrabScalesWithAHeldIconTheScreenMakesSmaller()
    {
        var drag = new TerminalInventoryDrag();
        // pressed at the well's middle; the screen is only 40 high, so the held icon is 40, still held at its middle
        drag.Update(new(141, 100), true, 9, 4);
        drag.Begin(new(9, false, new TerminalPanel.NamedStock("Amber", 7, 200), null), TallTile, icon: TallWell);
        drag.Update(new(50, 20), true, 9, 4);
        Assert.Equal(new TerminalInventoryDrag.Area(30, 0, 70, 40), drag.PreviewBounds(new(0, 0, 200, 40)));
    }

    [Theory]
    [InlineData(141, 100, 29, 29)]       // on the icon: where it was pressed
    [InlineData(112, 71, 0, 0)]          // the icon's corner
    [InlineData(169, 128, 57, 57)]       // the icon's last pixel
    [InlineData(200, 95, 14.5f, 14.5f)]  // the review's case: the name, within the tile's height from its left: a quarter in
    [InlineData(105, 45, 14.5f, 14.5f)]  // the tile's margin above and left of the well: a quarter in
    [InlineData(140, 140, 14.5f, 14.5f)] // below the well
    [InlineData(360, 150, 14.5f, 14.5f)] // the tile's far end
    public void TheHeldIconKeepsAGrabOnItAndHoldsAnyOtherNearItsCorner(float x, float y, float dx, float dy)
    {
        Assert.Equal(new System.Numerics.Vector2(dx, dy), TerminalInventoryDrag.GrabOffset(new(x, y), TallWell));
        // a slot is all icon: every press keeps its place
        TerminalInventoryDrag.Area slot = new(100, 40, 156, 96);
        Assert.Equal(new System.Numerics.Vector2(48, 3), TerminalInventoryDrag.GrabOffset(new(148, 43), slot));
    }

    [Fact]
    public void HeldIconUsesTheGrabbedItemAndOnlyClaimsAKnownQuantity()
    {
        var bag = new BackpackRow(SlotId.Of(new(701), 2), new(71), 37, default, 0);
        var carried = new TerminalInventoryDrag.Source(9, true, null, bag);
        var aggregate = new TerminalInventoryDrag.Source(9, true, new("Flintstone", 8, 1400), null);
        Assert.Equal(new ItemId(71), carried.Item);
        Assert.Equal("37", carried.AmountLabel);
        Assert.Equal(new ItemId(8), aggregate.Item);
        Assert.Equal("Stack", aggregate.AmountLabel);
        Assert.Equal("1", (carried with { WholeStack = false }).AmountLabel);
        Assert.Equal("1", (aggregate with { WholeStack = false }).AmountLabel);
    }
}
