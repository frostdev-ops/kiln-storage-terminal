using Kiln;
using Kiln.TestKit;
using Xunit;

namespace KilnStorageTerminal.Tests;

public sealed class ModTests
{
    [Fact]
    public void ModLoadsAndUnloadsOnTheServer()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        Assert.True(kiln.HasLog("Flamebound Ledger loaded.", mod.Id), kiln.DumpLogs());
    }

    [Fact]
    public void WithoutCheckedMovesTransfersAreUnavailable()
    {
        using var kiln = new KilnHarness();
        kiln.Step();
        var source = new InventorySlot(SlotId.Of(new(8), 0), new(7), 5, default, 0, null, InventoryCategory.Generic,
            0, false, false, false, 0);
        var (available, result) = kiln.Run(() => (CheckedTransfers.Available,
            CheckedTransfers.Move(new(10), source, new(11), 2).Result));
        // The kit has Items.MoveChecked but models no moves, so CheckedMovesAvailable answers false.
        Assert.False(available);
        Assert.Equal(ItemsStatus.Unavailable, result.Status);
        Assert.Equal(0, result.Done);
        Assert.Contains("not available on this host", result.Message);
    }

    [Fact]
    public void PlayerWithoutInventoryAccessGetsNoStock()
    {
        using var kiln = new KilnHarness();
        var visitor = kiln.Players.Join("Visitor", rights: PlayerPermissions.None);
        kiln.Step();
        var result = kiln.Run(() => new LedgerCirculation().Handle(visitor.Entity,
            new(4, LedgerAction.Read, new(1024)), StockSnapshot.MaxBytes));
        Assert.Equal(StockStatus.AccessDenied, result.Status);
        Assert.Empty(result.Rows);
        Assert.Empty(result.Bindings);
    }

    [Fact]
    public void VisitsBelongToTheOpeningPlayerAndRejectReplay()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        var owner = kiln.Players.Join("Owner", rights: PlayerPermissions.AccessInventories | PlayerPermissions.EditBase);
        var other = kiln.Players.Join("Other", rights: PlayerPermissions.AccessInventories | PlayerPermissions.EditBase);
        kiln.Spawned.AddTemplate(LedgerCirculation.LedgerTemplate, TemplateKind.Prop);
        kiln.Step();
        kiln.As(mod, () =>
        {
            var spawned = Spawn.TryEntity(LedgerCirculation.LedgerTemplate, new(1, 3, 5));
            Assert.True(spawned.Ok, spawned.Reason);
            var ledger = spawned.Entity;
            var book = new LedgerCirculation();
            var token = Assert.IsType<LedgerOpened>(book.Observe(owner.Entity, ledger)).Visit;
            var scan = new LedgerRequest(2, LedgerAction.ScanNearby, ledger, Visit: token);
            StockStatus Send(EntityId player, LedgerRequest message) => book.Handle(player, message, StockSnapshot.MaxBytes).Status;

            Assert.Equal(StockStatus.OpenLedger, Send(other.Entity, scan));
            Assert.Equal(StockStatus.OpenLedger, Send(owner.Entity, scan with { Visit = Guid.NewGuid() }));
            Assert.Equal(StockStatus.Unavailable, Send(owner.Entity, scan));
            Assert.Equal(StockStatus.Busy, Send(owner.Entity, scan));
            Assert.Equal(StockStatus.Busy, Send(owner.Entity, scan with { Number = 1 }));
            var next = Assert.IsType<LedgerOpened>(book.Observe(owner.Entity, ledger)).Visit;
            Assert.NotEqual(token, next);
            Assert.Equal(StockStatus.OpenLedger, Send(owner.Entity, scan with { Number = 3 }));
            book.Forget(owner.Entity);
            Assert.Equal(StockStatus.OpenLedger, Send(owner.Entity, scan with { Visit = next }));
        });
    }

    [Fact]
    public void MatchingPlacementSurvivesReloadAndRejectsNearbyOrReplacedProps()
    {
        WorldPosition position = new(10, 20, 30);
        var restored = new EntityInfo(new(1024), Guid.NewGuid(), "Chest", position, 0, false, 0, null, default);
        Assert.True(LedgerCirculation.SamePlacement(2100, position, restored));
        Assert.True(LedgerCirculation.SamePlacement(2100, position, restored with { SpawnTime = 2100 }));
        Assert.False(LedgerCirculation.SamePlacement(2100, position, restored with { SpawnTime = 2200 }));
        Assert.False(LedgerCirculation.SamePlacement(null, position, restored with { Position = new(10.25, 20, 30) }));
    }

    [Fact]
    public void StockCountsOnlyNonemptyOrdinarySlotsAndKeepsWideTotals()
    {
        var counts = new Dictionary<ItemId, long>();
        var stack = new InventorySlot(default, new(7), int.MaxValue, default, 0, null, InventoryCategory.Generic,
            0, false, false, false, 0);
        LedgerCirculation.AddStacks(counts, [stack, stack with { Item = default }, stack with { Count = -3 },
            stack with { Count = 0 }, stack with { Category = InventoryCategory.Virtual }]);
        LedgerCirculation.AddStacks(counts, [stack with { Count = 12 }]);
        Assert.Equal((long)int.MaxValue + 12, counts.Single().Value);
        Assert.Equal(stack.Item, counts.Single().Key);
    }

    [Fact]
    public void OversizedSnapshotReportsTheLimitWithoutReturningPartialStock()
    {
        var stock = new Dictionary<ItemId, long> { [new(1)] = 9, [new(2)] = 3 };
        BindingRow[] bindings = [new(Guid.NewGuid(), "Tools", true)];
        // 0.10.0 (channel 11): 46 bytes of header, 26 for the binding (its nickname + empty base name too) and 21 a row
        // (its flags and look) leave room for one row in 96
        var small = StockSnapshot.FromStock(8, stock, 96, bindings, true, StockStatus.Ready);
        Assert.Equal(StockStatus.TooLarge, small.Status);
        Assert.Empty(small.Rows);
        Assert.Equal(bindings, small.Bindings);

        stock[new(2)] = 0;
        var fits = StockSnapshot.FromStock(8, stock, 96, bindings, true, StockStatus.Ready);
        Assert.Equal(StockStatus.Ready, fits.Status);
        Assert.Equal(new StockRow(new(1), 9), Assert.Single(fits.Rows));
    }

    [Fact]
    public void MinimumChannelBudgetKeepsAllNamedChestsActionable()
    {
        var name = string.Concat(Enumerable.Repeat("🔥灰", 10));
        // The default limit of 32 at Kiln's smallest message limit (1 KiB). Larger limits need a larger message limit.
        var bindings = Enumerable.Range(0, LedgerRules.DefaultBindings)
            .Select(i => new BindingRow(Guid.NewGuid(), name, i % 2 == 0, Missing: i % 4 == 1)).ToArray();
        var stock = new Dictionary<ItemId, long> { [new(1)] = 19 };
        var result = StockSnapshot.FromStock(3, stock, 1024, bindings, true, StockStatus.Ready);
        var writer = new NetWriter();
        result.Encode(writer);
        Assert.InRange(writer.Length, 1, 1024);
        var reader = new NetReader(writer.WrittenSpan);
        var received = StockSnapshot.Decode(ref reader);
        Assert.True(received.CanBind);
        Assert.Equal(StockStatus.Ready, received.Status);
        Assert.Equal(19, Assert.Single(received.Rows).Count);
        Assert.Equal(bindings.Select(link => (link.Id, link.Present, link.Missing)),
            received.Bindings.Select(link => (link.Id, link.Present, link.Missing)));
        Assert.All(received.Bindings, link =>
        {
            Assert.EndsWith("…", link.Name);
            Assert.DoesNotContain("�", link.Name);
        });
        Assert.All(bindings, link => Assert.Equal(name, link.Name));
    }

    [Fact]
    public void TruncatedOrUnpaddedGarbageRepliesAreRejected()
    {
        // a whole header (0.10.0 channel 11: cross-base metadata + empty links/targets + chest view's empty binding) that promises a row it does not carry
        var writer = new NetWriter().UInt32(3).Byte((byte)StockStatus.Ready).Bool(false)
            .Byte(0).Byte(0).Int32(0).Byte(0).Byte(0).Byte(0).Byte(0).UInt16(0).UInt16(0).UInt16(0)
            .Byte((byte)LedgerRules.DefaultBindings).Byte((byte)LedgerRules.DefaultChestReach)
            .Byte((byte)LedgerRules.DefaultBaseLinks).String("").Byte(0).Byte(0)
            .Guid(Guid.Empty).UInt16(1);
        Assert.Equal(StockSnapshot.HeaderBytes, writer.Length);
        Assert.Throws<NetFormatException>(() => { var r = new NetReader(writer.WrittenSpan); StockSnapshot.Decode(ref r); });
        // the same header without the row decodes, padded to a word as the game's transport sends it
        writer.Clear();
        writer.UInt32(3).Byte((byte)StockStatus.Ready).Bool(false).Byte(0).Byte(0).Int32(0).Byte(0).Byte(0).Byte(0).Byte(0)
            .UInt16(0).UInt16(0).UInt16(0).Byte((byte)LedgerRules.DefaultBindings).Byte((byte)LedgerRules.DefaultChestReach)
            .Byte((byte)LedgerRules.DefaultBaseLinks).String("").Byte(0).Byte(0)
            .Guid(Guid.Empty).UInt16(0).Byte(0).Byte(0);
        var whole = new NetReader(writer.WrittenSpan);
        Assert.Equal(StockStatus.Ready, StockSnapshot.Decode(ref whole).Status);
        // a 0.8.2 / channel 10 reply (no cross-base metadata) is cut short for 0.10.0
        writer.Clear();
        writer.UInt32(3).Byte((byte)StockStatus.Ready).Bool(false).Byte(0).Byte(0).Int32(0).Byte(0).Byte(0).Byte(0).Byte(0)
            .UInt16(0).UInt16(0).UInt16(0).Byte((byte)LedgerRules.DefaultBindings).Byte((byte)LedgerRules.DefaultChestReach)
            .Guid(Guid.Empty).UInt16(0);
        Assert.Throws<NetFormatException>(() => { var r = new NetReader(writer.WrittenSpan); StockSnapshot.Decode(ref r); });
        writer.Clear();
        StockSnapshot.Notice(3, StockStatus.Busy).Encode(writer);
        writer.Byte(0).Byte(0).Byte(1);
        Assert.Throws<NetFormatException>(() => { var r = new NetReader(writer.WrittenSpan); StockSnapshot.Decode(ref r); });
    }

    [Fact]
    public void RelayChainOnlyExtendsChestReachFromConnectedRelays()
    {
        WorldPosition At(double x) => new(x, 0, 0);
        WorldPosition[] relays = [At(0), At(12), At(24), At(24), At(37)];
        var reach = new LedgerReach(At(0), relays);
        Assert.Equal(2, reach.RelayCount);
        Assert.True(reach.Covers(At(-6)));
        Assert.False(reach.Covers(At(-6.01)));
        Assert.True(reach.Covers(At(30)));
        Assert.False(reach.Covers(At(30.01)));

        var broken = new LedgerReach(At(0), [At(24), At(37)]);
        Assert.Equal(0, broken.RelayCount);
        Assert.False(broken.Covers(At(26)));
    }

    [Fact]
    public void NearbyAndTransferRepliesPreserveDistancesAndMovedCounts()
    {
        NearbyRow[] candidates = [new(new(1025), "Étain", 145)];
        var nearby = StockSnapshot.Notice(8, StockStatus.Nearby) with { Candidates = candidates, Relays = 2 };
        var moved = StockSnapshot.Notice(9, StockStatus.Moved) with { Moved = 17, Relays = 2 };

        static StockSnapshot RoundTrip(StockSnapshot snapshot)
        {
            var writer = new NetWriter();
            snapshot.Encode(writer);
            while (writer.Length % 4 != 0) writer.Byte(0);
            var reader = new NetReader(writer.WrittenSpan);
            return StockSnapshot.Decode(ref reader);
        }

        Assert.Equal(candidates, RoundTrip(nearby).Candidates);
        Assert.Equal(2, RoundTrip(nearby).Relays);
        Assert.Equal(17, RoundTrip(moved).Moved);
    }

    [Fact]
    public void RequestsCannotSubstituteEntitiesOrBindings()
    {
        var request = new LedgerRequest(3, LedgerAction.Read, new(1024), Visit: Guid.NewGuid());
        // 0.8.1: a reading may name a bound chest (whose stacks the reply carries); a scan or a bind still may not, and only a
        // rename carries a nickname
        foreach (var bad in new[] { request with { Visit = default }, request with { Chest = new(1025) },
            request with { Action = LedgerAction.BindNearby }, request with { Action = LedgerAction.Unbind },
            request with { Action = (LedgerAction)255 }, request with { Action = LedgerAction.ScanNearby, Binding = Guid.NewGuid() },
            request with { Action = LedgerAction.Rename }, request with { Nickname = "Ores" },
            request with { Binding = Guid.NewGuid(), Nickname = "Ores" } })
        {
            var writer = new NetWriter();
            bad.Encode(writer);
            Assert.Throws<NetFormatException>(() => { var reader = new NetReader(writer.WrittenSpan); LedgerRequest.Decode(ref reader); });
        }
    }

    [Fact]
    public void SearchMatchesDisplayedNameOrHexId()
    {
        TerminalPanel.NamedStock[] stock = [new("Wood Logs", 3, 8), new("Stone", 0xABCD, 13)];
        Assert.Equal(stock[0], Assert.Single(TerminalPanel.Search(stock, " LOGs ")));
        Assert.Equal(stock[1], Assert.Single(TerminalPanel.Search(stock, "abcd")));
        Assert.Empty(TerminalPanel.Search(stock, "iron"));
    }
}
