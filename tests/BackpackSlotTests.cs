using Kiln;
using Xunit;

namespace KilnStorageTerminal.Tests;

// 0.8.1: the backpack as the game has it. A slot the game left an old item id in at count 0 (a stack moved out, equipped or
// used up) is empty, as Kiln's InventorySlot.IsEmpty and the game count it; every backpack slot keeps its place (eight to a
// row, as the game's inventory screen), an equipped one too, shown but never moved; single pieces (gear, tools, cans) have
// no count plate.
public sealed class BackpackSlotTests
{
    private static readonly ItemId Gauntlets = new(0x51), Ring = new(0x52), Spell = new(0x53), Leaves = new(0x54);
    private static readonly EntityId Ledger = new(1234);

    private static SlotId At(int index) => SlotId.Of(new(700u + (uint)index / 8), index % 8);

    private static InventorySlot Empty(int index) =>
        new(At(index), default, 0, default, 0, null, InventoryCategory.Generic, 0, false, false, false, 0);

    private static InventorySlot Stack(int index, ItemId item, int count) => Empty(index) with { Item = item, Count = count };

    // a piece with its own item entity and stamp, as Items.Read lists gear
    private static InventorySlot Piece(int index, ItemId item, uint entity, bool equipped = false) =>
        Stack(index, item, 1) with
        {
            ItemEntity = new(entity), IsGear = true, IsEquipped = equipped,
            Ref = new(new(new(entity), 0x0123456700000000UL | entity), item)
        };

    // what the game leaves in a slot a stack left: the old item id at count 0 (Kiln reads no stamp for it)
    private static InventorySlot Ghost(int index, ItemId item, uint entity = 0) =>
        Stack(index, item, 0) with { ItemEntity = new(entity) };

    private static InventorySlot[] Backpack()
    {
        // the owner's report: row 1 is a lantern-like stack, a ring, leaves, then three ghosts of gear now worn; the last row
        // holds two eternal spells chosen as ammunition (equipped in their slots) beside one that is not
        var slots = Enumerable.Range(0, 56).Select(Empty).ToArray();
        slots[1] = Piece(1, Ring, 9001);
        slots[2] = Stack(2, Leaves, 1);
        slots[3] = Ghost(3, Gauntlets);
        slots[4] = Ghost(4, Ring, 9002);
        slots[5] = Ghost(5, Gauntlets);
        slots[53] = Piece(53, Spell, 9101, equipped: true);
        slots[54] = Piece(54, Spell, 9102, equipped: true);
        slots[55] = Piece(55, Spell, 9103);
        return slots;
    }

    private static BackpackSnapshot Send(BackpackRow[] rows, int limit = 1024)
    {
        var assembler = new BackpackAssembler();
        BackpackSnapshot? whole = null;
        foreach (var part in new BackpackSnapshot(7, true, rows).Split(limit))
        {
            var w = new NetWriter();
            part.Encode(w);
            while (w.Length % 4 != 0) w.Byte(0);
            Assert.InRange(w.Length, 1, limit);
            var r = new NetReader(w.WrittenSpan);
            whole = assembler.Accept(BackpackSnapshot.Decode(ref r)) ?? whole;
        }
        return Assert.IsType<BackpackSnapshot>(whole);
    }

    [Fact]
    public void AGhostSlotIsAnEmptyRowAndTheBackpackReachesAJoinedPlayer()
    {
        var slots = Backpack();
        Assert.All(new[] { 3, 4, 5 }, i => Assert.True(slots[i].IsEmpty));
        var rows = slots.Select(slot => BackpackRow.Of(slot)).ToArray();
        // what the host sends a joined player (a dedicated server): every slot, in order, ghosts as empty slots
        var got = Send(rows);
        Assert.Equal(rows, got.Rows);
        Assert.Equal(56, got.Rows.Length);
        Assert.Equal(slots.Select(slot => slot.Slot), got.Rows.Select(row => row.Slot));
        Assert.All(new[] { 3, 4, 5 }, i => Assert.Equal(new BackpackRow(At(i), default, 0, default, 0), got.Rows[i]));
        Assert.Equal(5, got.Rows.Count(row => !row.Item.IsNone));
        Assert.Equal(new BackpackRow(At(1), Ring, 1, new(9001), 0x0123456700000000UL | 9001, default, SlotFlags.Single), got.Rows[1]);
        Assert.Equal(SlotFlags.None, got.Rows[2].Flags);
        Assert.Equal(SlotFlags.Single | SlotFlags.Equipped, got.Rows[53].Flags);
        Assert.True(got.Rows[54].Equipped);
        Assert.False(got.Rows[55].Equipped);
    }

    [Fact]
    public void ARowWithAnItemAndNoCountStillCannotBeDecoded()
    {
        // 0.5.0 to 0.8.0 sent a ghost as its old item at count 0: a joined player's client refused the backpack message
        // (Kiln logs "cannot decode BackpackSnapshot") and never had a backpack for the reading
        var old = new BackpackRow(At(3), Gauntlets, 0, default, 0);
        var w = new NetWriter();
        new BackpackSnapshot(7, true, [old]).Encode(w);
        Assert.Throws<NetFormatException>(() => { var r = new NetReader(w.WrittenSpan); BackpackSnapshot.Decode(ref r); });
        // flags the format does not know are refused too
        w.Clear();
        new BackpackSnapshot(7, true, [new BackpackRow(At(1), Ring, 1, default, 0, default, (SlotFlags)8)]).Encode(w);
        Assert.Throws<NetFormatException>(() => { var r = new NetReader(w.WrittenSpan); BackpackSnapshot.Decode(ref r); });
    }

    [Fact]
    public void AFullBackpackOfFlaggedPiecesStillFitsKilnsSmallestMessageLimit()
    {
        var rows = Enumerable.Range(0, BackpackSnapshot.MaxRows).Select(i =>
            BackpackRow.Of(Piece(i, Ring, 20_000u + (uint)i, equipped: i % 2 == 0))).ToArray();
        Assert.Equal(rows, Send(rows).Rows);
        Assert.InRange(new BackpackSnapshot(7, true, rows).Split(1024).Length, 2, BackpackSnapshot.MaxParts);
    }

    [Fact]
    public void AGhostIsNoDepositAndAnEmptyTargetAndAnEquippedItemIsNeither()
    {
        var slots = Backpack();
        // the host: a ghost is no source to deposit, and an empty slot to withdraw into (Kiln witnesses it as empty)
        var deposit = new LedgerItemRequest(1, LedgerItemAction.Deposit, Ledger, Gauntlets, 1, slots[3].Slot, SeenCount: 1,
            Visit: Guid.NewGuid());
        Assert.False(LedgerCirculation.DepositWitness(deposit, slots[3], 0));
        var withdraw = new LedgerItemRequest(2, LedgerItemAction.Withdraw, Ledger, Leaves, 1, slots[3].Slot, Visit: Guid.NewGuid());
        Assert.True(LedgerCirculation.WithdrawTarget(withdraw, slots[3], 0));
        Assert.True(LedgerCirculation.WithdrawTarget(withdraw with { Item = Gauntlets }, slots[4], 0));
        Assert.Equal(40, LedgerCirculation.Room(slots[3], Leaves, 40));
        // an equipped piece: never moved, never a target
        var worn = slots[53];
        var takeWorn = new LedgerItemRequest(3, LedgerItemAction.Deposit, Ledger, Spell, 1, worn.Slot, worn.ItemEntity,
            worn.Ref.Entity.Serial, 1, Guid.NewGuid());
        Assert.True(takeWorn.Valid);
        Assert.False(LedgerCirculation.DepositWitness(takeWorn, worn, 0));
        Assert.True(LedgerCirculation.DepositWitness(takeWorn with { BackpackSlot = slots[55].Slot, ItemEntity = slots[55].ItemEntity,
            Stamp = slots[55].Ref.Entity.Serial }, slots[55], 0));
        Assert.False(LedgerCirculation.WithdrawTarget(withdraw with { Item = Spell, SeenCount = 1 }, worn, 0));
        Assert.False(LedgerCirculation.WithdrawTarget(withdraw with { Item = Leaves, SeenCount = 1 },
            Stack(9, Leaves, 1) with { IsEquipped = true }, 0));

        // the reader's view: the ghost is an empty slot (a withdrawal target), the equipped piece is locked
        var ghost = BackpackRow.Of(slots[3]);
        Assert.True(TerminalPanel.Accepts(ghost, Leaves.Value));
        Assert.False(TerminalPanel.CanDeposit(ghost));
        var locked = BackpackRow.Of(worn);
        Assert.False(TerminalPanel.CanDeposit(locked));
        Assert.False(TerminalPanel.Accepts(locked, Spell.Value));
        Assert.True(TerminalPanel.CanDeposit(BackpackRow.Of(slots[55])));
        Assert.False(TerminalPanel.Accepts(BackpackRow.Of(Stack(9, Leaves, 3) with { IsEquipped = true }), Leaves.Value));
        Assert.True(TerminalPanel.Accepts(BackpackRow.Of(Stack(9, Leaves, 3)), Leaves.Value));
    }

    [Fact]
    public void StockAndAChestsViewLeaveGhostsOutAndMarkSinglePieces()
    {
        InventorySlot[] chest =
        [
            Piece(0, Ring, 9201), Ghost(1, Gauntlets, 9202), Stack(2, Leaves, 12), Ghost(3, Leaves), Piece(4, Ring, 9203),
            Empty(5), Stack(6, Leaves, 1), Empty(7)
        ];
        var counts = new Dictionary<ItemId, long>();
        var singles = new HashSet<ItemId>();
        LedgerCirculation.AddStacks(counts, chest, singles);
        Assert.Equal(new Dictionary<ItemId, long> { [Ring] = 2, [Leaves] = 13 }, counts);
        Assert.Equal(new HashSet<ItemId> { Ring }, singles);

        var view = ChestView.Of(Guid.NewGuid(), chest);
        Assert.Equal(8, view.Slots);
        Assert.Equal(new ushort[] { 0, 2, 4, 6 }, view.Rows.Select(row => row.Position));
        Assert.Equal(new[] { SlotFlags.Single, SlotFlags.None, SlotFlags.Single, SlotFlags.None }, view.Rows.Select(row => row.Flags));

        var sent = StockSnapshot.FromStock(4, counts, StockSnapshot.MaxBytes, [new(view.Binding, "Chest", true)], true,
            StockStatus.Ready, chest: view, singles: singles);
        var w = new NetWriter();
        sent.Encode(w);
        var r = new NetReader(w.WrittenSpan);
        var got = StockSnapshot.Decode(ref r);
        Assert.Equal(sent.Rows, got.Rows);
        Assert.True(got.Rows.Single(row => row.Item == Ring).Single);
        Assert.False(got.Rows.Single(row => row.Item == Leaves).Single);
        Assert.Equal(view.Rows, got.Chest!.Rows);

        // a stock row or a chest's stack never says equipped
        w.Clear();
        (sent with { Rows = [new(Ring, 2, default, SlotFlags.Equipped)] }).Encode(w);
        Assert.Throws<NetFormatException>(() => { var bad = new NetReader(w.WrittenSpan); StockSnapshot.Decode(ref bad); });
        w.Clear();
        (sent with { Chest = view with { Rows = [view.Rows[0] with { Flags = SlotFlags.Single | SlotFlags.Equipped }] } }).Encode(w);
        Assert.Throws<NetFormatException>(() => { var bad = new NetReader(w.WrittenSpan); StockSnapshot.Decode(ref bad); });
    }

    // flags as their bits: 1 a single piece, 2 equipped
    [Theory]
    [InlineData(1, 1, false)]   // a ring, a tool, a can
    [InlineData(1, 3, false)]   // an eternal spell chosen as ammunition
    [InlineData(1, 0, true)]    // a stack of one keeps its "1"
    [InlineData(40, 0, true)]
    [InlineData(3, 1, true)]    // three rings in the bound chests
    [InlineData(0, 0, false)]
    public void SinglePiecesHaveNoCountPlate(long count, byte flags, bool plate) =>
        Assert.Equal(plate, SlotFlagsOf.ShowsCount(count, (SlotFlags)flags));

    [Fact]
    public void AHeldSinglePieceHasNoCountAndAStackKeepsIts()
    {
        var ring = BackpackRow.Of(Piece(1, Ring, 9001));
        Assert.Null(new TerminalInventoryDrag.Source(7, true, null, ring).AmountLabel);
        Assert.Null(new TerminalInventoryDrag.Source(7, false, null, ring).AmountLabel);
        Assert.Equal("Split", new TerminalInventoryDrag.Source(7, false, null, ring, Split: true).AmountLabel);
        var rings = new TerminalPanel.NamedStock("Ring", Ring.Value, 3, Single: true);
        Assert.Null(new TerminalInventoryDrag.Source(7, true, rings, null).AmountLabel);
        var leaves = BackpackRow.Of(Stack(2, Leaves, 1));
        Assert.Equal("1", new TerminalInventoryDrag.Source(7, true, null, leaves).AmountLabel);
        Assert.Equal("Stack", new TerminalInventoryDrag.Source(7, true, new("Leaves", Leaves.Value, 13), null).AmountLabel);
    }

    [Theory]
    [InlineData(880, 58)]  // a wide book: eight slots of at most 58 units, the rest of the row left free
    [InlineData(400, 44)]  // a narrow one: eight smaller slots
    public void TheBackpackAndAChestKeepTheGamesEightColumns(float width, float cell)
    {
        var grid = TerminalPanel.Grid.Pages(width, 58, 6);
        Assert.Equal(TerminalPanel.PageSlots, grid.Columns);
        Assert.Equal(cell, grid.CellW);
        Assert.Equal(cell, grid.CellH);
        Assert.True(8 * grid.CellW + 7 * 6 <= width);
        // 56 slots are the game's seven rows, page n its row n
        Assert.Equal(7, grid.Rows(56));
        Assert.Equal(1, grid.Rows(8));
    }
}
