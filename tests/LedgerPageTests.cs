using System.Text.Json;
using Kiln;
using Xunit;

namespace KilnStorageTerminal.Tests;

public sealed class LedgerPageTests
{
    private static readonly ItemId Page = new(901);
    private static readonly ItemId Wood = new(55);
    private const int Stack = 99;

    private static InventorySlot Slot(int index, ItemId item, int count, uint page = 300) =>
        new(SlotId.Of(new(page), index), count > 0 ? item : default, count, default, 0, null,
            InventoryCategory.Generic, 0, false, false, false, 0);

    private static InventorySlot[] Ledger(params (ItemId Item, int Count)[] slots) =>
        slots.Select((s, i) => Slot(i, s.Item, s.Count)).ToArray();

    private static LedgerPages.Custody Custody(int held, int paid, bool blocked = false) =>
        LedgerPages.Read(blocked ? Ledger((Wood, 3), (Page, held)) : Ledger((Page, held)), Page, Stack, paid);

    [Fact]
    public void CustodyCountsHeldSpareAndTheSlotThatTakesNewPages()
    {
        var empty = LedgerPages.Read(Ledger((default, 0)), Page, Stack, 0);
        Assert.Equal((0, 0, Stack, 0, false), (empty.Held, empty.Spare, empty.Room, empty.Stored, empty.Blocked));

        var paid = LedgerPages.Read(Ledger((Page, 5)), Page, Stack, 3);
        Assert.Equal((5, 2, Stack - 5), (paid.Held, paid.Spare, paid.Room));

        // Bindings paid for pages that are no longer there: no spare, never negative.
        Assert.Equal(0, LedgerPages.Read(Ledger((Page, 1)), Page, Stack, 4).Spare);

        // An item kept from versions before 0.4 occupies the page slot. Pages elsewhere still count.
        var legacy = LedgerPages.Read(Ledger((Wood, 3), (Page, 2)), Page, Stack, 0);
        Assert.True(legacy.Blocked);
        Assert.Equal((2, 0, 1), (legacy.Held, legacy.Room, legacy.Stored));

        var gear = Slot(0, Page, 1) with { IsGear = true, ItemEntity = new(77) };
        Assert.False(LedgerPages.IsPage(gear, Page));
    }

    [Fact]
    public void BindingSpendsSparePagesFirstThenCarriedOnesInShownOrder()
    {
        var plan = LedgerPages.PlanBind(5, carried: 10, Custody(held: 3, paid: 1));
        Assert.Equal(new LedgerPages.BindPlan(5, 2, 3, 0, 0), plan);

        // Fewer pages than chests: bind as many as pages allow and report the rest.
        plan = LedgerPages.PlanBind(6, carried: 2, Custody(held: 1, paid: 0));
        Assert.Equal(new LedgerPages.BindPlan(3, 1, 2, 3, 0), plan);

        plan = LedgerPages.PlanBind(4, carried: 0, Custody(held: 0, paid: 0));
        Assert.Equal(new LedgerPages.BindPlan(0, 0, 0, 4, 0), plan);
    }

    [Fact]
    public void ABlockedOrFullPageSlotTakesNoPagesFromTheBackpack()
    {
        var blocked = LedgerPages.PlanBind(2, carried: 5, Custody(held: 0, paid: 0, blocked: true));
        Assert.Equal(new LedgerPages.BindPlan(0, 0, 0, 0, 2), blocked);

        var full = LedgerPages.Read(Ledger((Page, Stack - 1)), Page, Stack, Stack - 1);
        Assert.Equal(new LedgerPages.BindPlan(1, 0, 1, 0, 2), LedgerPages.PlanBind(3, carried: 5, full));

        // Spare pages in a blocked ledger still pay.
        var spare = LedgerPages.PlanBind(2, carried: 5, Custody(held: 1, paid: 0, blocked: true));
        Assert.Equal(new LedgerPages.BindPlan(1, 1, 0, 0, 1), spare);
    }

    [Fact]
    public void ABindThatBindsNothingSaysWhereThePageIs()
    {
        // The page reached the ledger, or a spare was there, but the chests changed: it waits as a spare.
        var carried = LedgerPages.PlanBind(1, carried: 3, Custody(held: 0, paid: 0));
        Assert.Equal(StockStatus.OpenOrdinaryChest, LedgerPages.NothingBound(carried, moved: 1, refused: null));
        var spare = LedgerPages.PlanBind(1, carried: 0, Custody(held: 1, paid: 0));
        Assert.Equal(StockStatus.OpenOrdinaryChest, LedgerPages.NothingBound(spare, moved: 0, refused: null));
        // The game refused the move: the player still has the page, so "craft pages" would be wrong.
        Assert.Equal(StockStatus.MoveRefused, LedgerPages.NothingBound(carried, moved: 0, refused: StockStatus.MoveRefused));
        Assert.Equal(StockStatus.Unavailable, LedgerPages.NothingBound(carried, moved: 0, refused: StockStatus.Unavailable));
        // Nothing was refused: the pages left the backpack, or the page slot had no room.
        Assert.Equal(StockStatus.NoPages, LedgerPages.NothingBound(carried, moved: 0, refused: null));
        var blocked = LedgerPages.PlanBind(1, carried: 3, Custody(held: 0, paid: 0, blocked: true));
        Assert.Equal(StockStatus.PageSlot, LedgerPages.NothingBound(blocked, moved: 0, refused: null));
    }

    [Fact]
    public void UnbindingReturnsOnlyPaidPagesThatAreThereAndRefusesWithoutRoom()
    {
        Assert.Equal(PageRefund.Returned, LedgerPages.PlanUnbind(true, Custody(1, 1), backpackRoom: true));
        Assert.Equal(PageRefund.NoRoom, LedgerPages.PlanUnbind(true, Custody(1, 1), backpackRoom: false));
        // A 0.5.0 binding was free: it never mints a page, with or without room, with or without spare pages.
        Assert.Equal(PageRefund.Free, LedgerPages.PlanUnbind(false, Custody(3, 1), backpackRoom: true));
        Assert.Equal(PageRefund.Free, LedgerPages.PlanUnbind(false, Custody(0, 0), backpackRoom: false));
        // Paid, but the page already left the ledger (e.g. the server stopped between the move and the write).
        Assert.Equal(PageRefund.Missing, LedgerPages.PlanUnbind(true, Custody(0, 2), backpackRoom: true));
    }

    [Fact]
    public void BackpackRoomAndCarriedPagesIgnoreGearEquippedAndOtherStacks()
    {
        InventorySlot[] bag = [Slot(0, Page, Stack), Slot(1, Wood, 7), Slot(2, Page, 4)];
        Assert.Equal(Stack + 4, LedgerPages.Carried(bag, Page));
        Assert.True(LedgerPages.HasRoom(bag, Page, Stack));
        Assert.False(LedgerPages.HasRoom([Slot(0, Page, Stack), Slot(1, Wood, 7)], Page, Stack));
        Assert.True(LedgerPages.HasRoom([Slot(0, Wood, 7), Slot(1, default, 0)], Page, Stack));
        Assert.False(LedgerPages.HasRoom([Slot(1, default, 0) with { IsEquipped = true }], Page, Stack));
    }

    // The shape 0.5.0 saved (no Paid field).
    private sealed record OldChestBinding(Guid Id, Guid Template, string Name);
    private sealed record OldLedgerBindings(long? SpawnTime, List<OldChestBinding> Chests, WorldPosition? Position = null);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BindingsSavedBy050ReadAsFreeAndPaidOnesRoundTrip(bool fields)
    {
        var options = new JsonSerializerOptions { IncludeFields = fields };
        var id = Guid.NewGuid();
        var json = JsonSerializer.Serialize(new OldLedgerBindings(2100, [new(id, Guid.NewGuid(), "Ores")], new(1, 2, 3)), options);
        var read = JsonSerializer.Deserialize<LedgerCirculation.LedgerBindings>(json, options)!;
        var link = Assert.Single(read.Chests);
        Assert.Equal((id, "Ores", false), (link.Id, link.Name, link.Paid));
        Assert.Equal(0, LedgerPages.PaidCount(read));

        read.Chests.Add(new(Guid.NewGuid(), Guid.NewGuid(), "Wood", Paid: true));
        var again = JsonSerializer.Deserialize<LedgerCirculation.LedgerBindings>(JsonSerializer.Serialize(read, options), options)!;
        Assert.Equal([false, true], again.Chests.Select(chest => chest.Paid).ToArray());
        Assert.Equal(1, LedgerPages.PaidCount(again));
    }

    [Fact]
    public void PageOutcomesAndPaidFlagsSurviveTheWire()
    {
        BindingRow[] rows = [new(Guid.NewGuid(), "Ores", true, Paid: true), new(Guid.NewGuid(), "Old", false)];
        var sent = StockSnapshot.FromStock(5, new Dictionary<ItemId, long> { [Wood] = 3 }, StockSnapshot.MaxBytes,
            rows, true, StockStatus.Unbound) with
        {
            Bound = 3, Skipped = 2, Refund = PageRefund.Kept, Pages = new(70000, 4, 1)
        };
        var writer = new NetWriter();
        sent.Encode(writer);
        while (writer.Length % 4 != 0) writer.Byte(0);
        var reader = new NetReader(writer.WrittenSpan);
        var got = StockSnapshot.Decode(ref reader);
        Assert.Equal(rows, got.Bindings);
        Assert.Equal((3, 2, PageRefund.Kept), (got.Bound, got.Skipped, got.Refund));
        Assert.Equal(new PageCounts(ushort.MaxValue, 4, 1), got.Pages);

        writer.Clear();
        (StockSnapshot.Notice(6, StockStatus.PageRoom) with { Refund = PageRefund.NoRoom }).Encode(writer);
        Assert.Throws<NetFormatException>(() => { var r = new NetReader(writer.WrittenSpan); StockSnapshot.Decode(ref r); });
    }

    [Fact]
    public void TakeBackIsAPlainLedgerRequest()
    {
        var request = new LedgerRequest(9, LedgerAction.TakeBack, new(1024), Visit: Guid.NewGuid());
        var writer = new NetWriter();
        request.Encode(writer);
        var reader = new NetReader(writer.WrittenSpan);
        Assert.Equal(request, LedgerRequest.Decode(ref reader));
        writer.Clear();
        (request with { Binding = Guid.NewGuid() }).Encode(writer);
        Assert.Throws<NetFormatException>(() => { var r = new NetReader(writer.WrittenSpan); LedgerRequest.Decode(ref r); });
    }
}
