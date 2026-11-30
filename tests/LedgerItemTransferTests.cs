using Kiln;
using Xunit;

namespace KilnStorageTerminal.Tests;

public sealed class LedgerItemTransferTests
{
    private static readonly ItemId Wood = new(55);
    private static readonly EntityId Ledger = new(1234);

    private static InventorySlot Slot(uint page, int index, int count) =>
        new(SlotId.Of(new(page), index), count > 0 ? Wood : default, count, default, 0, null,
            InventoryCategory.Generic, 0, false, false, false, 0);

    private static LedgerCirculation.ChestPage Chest(uint number, params int[] counts) =>
        new(new(new Guid((int)number, 0, 0, new byte[8]), Guid.Empty, "Chest"), new(number),
            counts.Select((n, i) => Slot(number * 8, i, n)).ToArray());

    [Fact]
    public void DepositsFillPartialsAcrossChestsBeforeUsingEmptySlots()
    {
        var request = new LedgerItemRequest(3, LedgerItemAction.Deposit, Ledger, Wood, 18, SlotId.Of(new(100), 0),
            SeenCount: 18, Visit: Guid.NewGuid());
        var route = LedgerCirculation.Route(request, [Chest(7, 0), Chest(6, 95, 0, 0), Chest(5, 90, 0)], 100);
        var first = LedgerCirculation.NextDeposit(route, 0, 18);
        var second = LedgerCirculation.NextDeposit(route, 1, 8);
        var third = LedgerCirculation.NextDeposit(route, 2, 3);
        Assert.Equal(10, first.Room);
        Assert.Equal(5, second.Room);
        Assert.True(third.Slot.IsEmpty);
        Assert.Equal(new EntityId(5), third.Chest.Owner); // contains wood, tightest remaining space
    }

    [Fact]
    public void QuickDepositUsesOnlyEmptySlotsInBindingOrder()
    {
        var request = new LedgerItemRequest(3, LedgerItemAction.DepositToEmpty, Ledger, Wood, 18, SlotId.Of(new(100), 0),
            SeenCount: 18, Visit: Guid.NewGuid());
        var first = Chest(7, 99, 0, 0);
        var second = Chest(5, 0, 50);
        var route = LedgerCirculation.Route(request, [first, second], 100);
        Assert.Equal(new[] { first.Slots[1].Slot, first.Slots[2].Slot, second.Slots[0].Slot },
            route.Select(candidate => candidate.Slot.Slot).ToArray());
        Assert.Empty(LedgerCirculation.Route(request, [Chest(7, 99)], 100));

        var wire = new NetWriter();
        request.Encode(wire);
        var reader = new NetReader(wire.WrittenSpan);
        Assert.Equal(request, LedgerItemRequest.Decode(ref reader));
        Assert.False((request with { Quantity = 19 }).Valid);
        Assert.False((request with { BackpackSlot = default }).Valid);
    }

    [Fact]
    public void BestFitAdaptsToTheAmountStillInHand()
    {
        var request = new LedgerItemRequest(1, LedgerItemAction.Deposit, Ledger, Wood, 9);
        var route = LedgerCirculation.Route(request, [Chest(1, 93), Chest(2, 96), Chest(3, 98)], 100);
        Assert.Equal(7, LedgerCirculation.NextDeposit(route, 0, 9).Room);
        Assert.Equal(2, LedgerCirculation.NextDeposit(route, 1, 2).Room);
    }

    [Fact]
    public void AnExactGearSelectionCarriesItsFullStampThroughTheWire()
    {
        var source = Slot(111, 7, 1) with { IsGear = true, ItemEntity = new(9080),
            Ref = new(new(new(9080), 0x0123456700000042), Wood) };
        var request = new LedgerItemRequest(uint.MaxValue, LedgerItemAction.Deposit, Ledger, Wood, 1,
            source.Slot, source.ItemEntity, source.Ref.Entity.Serial, source.Count, Guid.NewGuid());
        var w = new NetWriter();
        request.Encode(w);
        while (w.Length % 4 != 0) w.Byte(0);
        var r = new NetReader(w.WrittenSpan);
        Assert.Equal(request, LedgerItemRequest.Decode(ref r));
        Assert.True(r.End);
        Assert.True(LedgerCirculation.DepositWitness(request, source, 0));
        Assert.False(LedgerCirculation.DepositWitness(request, source with { Ref = new(new(source.ItemEntity, 1234), Wood) }, 0));
        Assert.False((request with { Stamp = 0 }).Valid);
    }

    [Fact]
    public void AChangedStackOrDropTargetIsRejectedBetweenHops()
    {
        var source = Slot(111, 2, 9);
        var req = new LedgerItemRequest(1, LedgerItemAction.Deposit, Ledger, Wood, 8, source.Slot, SeenCount: 9);
        Assert.True(LedgerCirculation.DepositWitness(req, source with { Count = 6 }, 3));
        Assert.False(LedgerCirculation.DepositWitness(req, source, 3));
        var withdraw = req with { Action = LedgerItemAction.Withdraw, SeenCount = 0 };
        Assert.True(LedgerCirculation.WithdrawTarget(withdraw, Slot(111, 2, 0), 0));
        Assert.False(LedgerCirculation.WithdrawTarget(withdraw, Slot(111, 2, 2), 0));
        Assert.True(LedgerCirculation.WithdrawTarget(withdraw, Slot(111, 2, 2), 2));
        Assert.False(LedgerCirculation.WithdrawTarget(withdraw, Slot(111, 2, 2) with { Item = new(222) }, 2));
    }

    [Fact]
    public void AFullBackpackFitsTheMinimumChannelBudgetAndArrivesInOriginalOrder()
    {
        var initial = Enumerable.Range(0, BackpackSnapshot.MaxRows).Select(i =>
            new BackpackRow(SlotId.Of(new((uint)(100 + i/8)), i % 8), Wood, 1, new((uint)(2000+i)), (ulong)(16+i))).ToArray();
        var parts = new BackpackSnapshot(9, true, initial).Split(1024);
        Assert.InRange(parts.Length, 2, BackpackSnapshot.MaxParts);
        var assembler = new BackpackAssembler();
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            var w = new NetWriter();
            parts[i].Encode(w);
            while (w.Length % 4 != 0) w.Byte(0);
            Assert.InRange(w.Length, 1, 1024);
            var r = new NetReader(w.WrittenSpan);
            var part = BackpackSnapshot.Decode(ref r);
            var ready = assembler.Accept(part);
            if (i > 0) Assert.Null(ready);
            else Assert.Equal(initial, ready!.Rows);
            Assert.Null(assembler.Accept(part));
        }
    }

    [Fact]
    public void OldPartsCannotCompleteANewerReply()
    {
        var bag = new BackpackSnapshot(400, true, Enumerable.Range(0, 90).Select(i =>
            new BackpackRow(SlotId.Of(new((uint)(110+i/8)), i%8), Wood, 50, default, 0)).ToArray());
        var parts = bag.Split(1024);
        var assembler = new BackpackAssembler();
        Assert.Null(assembler.Accept(parts[0]));
        Assert.False(assembler.Accept(BackpackSnapshot.Empty(401))!.Readable);
        foreach (var old in parts) Assert.Null(assembler.Accept(old));
    }
}
