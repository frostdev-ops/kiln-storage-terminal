using Kiln;
using Kiln.TestKit;
using Xunit;

namespace KilnStorageTerminal.Tests;

// LedgerRules is process-wide: these tests change it, so they run alone, after the parallel ones.
[CollectionDefinition(nameof(LedgerRulesTests), DisableParallelization = true)]
public sealed class LedgerRulesCollection;

// 0.6.0: the host's binding limit and chest reach, unbind all, missing chests, and tools shown as the game shows them.
[Collection(nameof(LedgerRulesTests))]
public sealed class LedgerRulesTests : IDisposable
{
    public void Dispose() => LedgerRules.Settings = new();

    private static StockSnapshot RoundTrip(StockSnapshot snapshot)
    {
        var writer = new NetWriter();
        snapshot.Encode(writer);
        while (writer.Length % 4 != 0) writer.Byte(0);
        var reader = new NetReader(writer.WrittenSpan);
        return StockSnapshot.Decode(ref reader);
    }

    [Fact]
    public void RulesDefaultToThePreviousLimitsAndClampTheirFile()
    {
        Assert.Equal((32, 6), (LedgerRules.MaxBindings, LedgerRules.ChestReach));
        LedgerRules.Settings = new() { MaxBindings = 500, ChestReach = 40 };
        Assert.Equal((LedgerRules.MaxBindingsCap, LedgerRules.MaxChestReach), (LedgerRules.MaxBindings, LedgerRules.ChestReach));
        LedgerRules.Settings = new() { MaxBindings = 0, ChestReach = 0 };
        Assert.Equal((1, LedgerRules.MinChestReach), (LedgerRules.MaxBindings, LedgerRules.ChestReach));
    }

    [Fact]
    public void TheModRegistersItsServerRulesWithTheirRanges()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        var file = Assert.Single(Config.All, c => c.ModId == mod.Id && c.Kind == ConfigKind.Server);
        var bindings = Assert.Single(file.Entries, e => e.Path == "maxBindings");
        var reach = Assert.Single(file.Entries, e => e.Path == "chestReach");
        Assert.Equal((1d, (double)LedgerRules.MaxBindingsCap), (bindings.Min, bindings.Max));
        Assert.Equal(((double)LedgerRules.MinChestReach, (double)LedgerRules.MaxChestReach), (reach.Min, reach.Max));
        Assert.Equal(32, LedgerRules.MaxBindings);
    }

    [Fact]
    public void ReachFollowsTheHostsChestReach()
    {
        WorldPosition At(double x) => new(x, 0, 0);
        LedgerRules.Settings = new() { ChestReach = 16 };
        var wide = new LedgerReach(At(0), [At(12)]);
        Assert.Equal(16, wide.ChestRadius);
        Assert.True(wide.Covers(At(28)));
        Assert.False(wide.Covers(At(28.01)));
        var narrow = new LedgerReach(At(0), [], chestRadius: 2);
        Assert.True(narrow.Covers(At(-2)));
        Assert.False(narrow.Covers(At(3)));
    }

    [Fact]
    public void ReadingsCarryTheHostsRulesAndRejectImpossibleOnes()
    {
        LedgerRules.Settings = new() { MaxBindings = 100, ChestReach = 11 };
        var sent = StockSnapshot.Notice(4, StockStatus.Busy);
        Assert.Equal((100, 11), (sent.Limit, sent.Reach));
        LedgerRules.Settings = new();
        var got = RoundTrip(sent);
        Assert.Equal((100, 11), (got.Limit, got.Reach));

        foreach (var bad in new[] { sent with { Limit = 0 }, sent with { Limit = LedgerRules.MaxBindingsCap + 1 },
            sent with { Reach = LedgerRules.MinChestReach - 1 }, sent with { Reach = LedgerRules.MaxChestReach + 1 } })
            Assert.Throws<NetFormatException>(() => RoundTrip(bad));
    }

    [Fact]
    public void AFullListOfTheMostBindingsFitsTheDefaultMessageLimit()
    {
        var name = new string('x', StockSnapshot.MaxNameBytes);
        var bindings = Enumerable.Range(0, StockSnapshot.MaxBindings)
            .Select(i => new BindingRow(Guid.NewGuid(), name, i % 3 == 0, Paid: true, Missing: i % 3 == 1)).ToArray();
        var stock = Enumerable.Range(1, StockSnapshot.MaxRows).ToDictionary(i => new ItemId((uint)i), i => (long)i);
        var sent = StockSnapshot.FromStock(2, stock, StockSnapshot.MaxBytes, bindings, true, StockStatus.Ready);
        Assert.Equal(StockStatus.Ready, sent.Status);
        var writer = new NetWriter();
        sent.Encode(writer);
        Assert.InRange(writer.Length, 1, StockSnapshot.MaxBytes);
        Assert.True(StockSnapshot.MaxBytes <= 256 * 1024, "Kiln's default message limit is 256 KiB.");
        var got = RoundTrip(sent);
        Assert.Equal(bindings, got.Bindings);
        Assert.Equal(StockSnapshot.MaxRows, got.Rows.Length);
    }

    [Fact]
    public void MissingChestsSurviveTheWireAndCannotAlsoBeInReach()
    {
        BindingRow[] rows = [new(Guid.NewGuid(), "Gone", false, Paid: true, Missing: true),
            new(Guid.NewGuid(), "Far", false), new(Guid.NewGuid(), "Here", true)];
        var got = RoundTrip(StockSnapshot.FromStock(5, new Dictionary<ItemId, long>(), StockSnapshot.MaxBytes, rows, true,
            StockStatus.Ready));
        Assert.Equal(rows, got.Bindings);
        Assert.Throws<NetFormatException>(() => RoundTrip(StockSnapshot.Notice(6, StockStatus.Ready) with
        {
            Bindings = [new(Guid.NewGuid(), "Both", true, Missing: true)]
        }));
    }

    [Fact]
    public void ToolsShowAsTheGameShowsThemInAnInventory()
    {
        const uint blueprint = 0x8;
        Assert.Equal(LedgerItemFaces.Hammer, LedgerItemFaces.ToolOf("Blueprint_Terrain_05m", blueprint));
        Assert.Equal(LedgerItemFaces.Hammer, LedgerItemFaces.ToolOf("Building_Wall_4m", blueprint | 0x80));
        Assert.Equal(LedgerItemFaces.DecayTool, LedgerItemFaces.ToolOf("Building_Decay_Shape_Big", 0x80));
        Assert.Equal(LedgerItemFaces.OvergrowthTool, LedgerItemFaces.ToolOf("Building_Overgrowth_Shape_Small", blueprint));
        Assert.Null(LedgerItemFaces.ToolOf("Tool_Quickbuilder_Hammer", blueprint));
        Assert.Null(LedgerItemFaces.ToolOf("Tool_Quickbuilder_Hammer_Improved", blueprint));
        Assert.Null(LedgerItemFaces.ToolOf("Tool_Building_Decay", blueprint));
        Assert.Null(LedgerItemFaces.ToolOf("Material_T1_Wood_Logs", 0));
    }

    [Fact]
    public void ShownItemsTravelBesideTheRealItem()
    {
        ItemId shape = new(3261257614), hammer = new(693164685), logs = new(7);
        var stock = new Dictionary<ItemId, long> { [shape] = 1, [logs] = 40 };
        var sent = StockSnapshot.FromStock(3, stock, StockSnapshot.MaxBytes, [new(Guid.NewGuid(), "Tools", true)], true,
            StockStatus.Ready, item => item == shape ? hammer : item);
        var rows = RoundTrip(sent).Rows.ToDictionary(row => row.Item);
        Assert.Equal((hammer, hammer), (rows[shape].Shown, rows[shape].Face));
        Assert.Equal((default(ItemId), logs), (rows[logs].Shown, rows[logs].Face));
        Assert.Throws<NetFormatException>(() => RoundTrip(sent with { Rows = [new(logs, 3, logs)] }));

        var slot = new InventorySlot(SlotId.Of(new(8), 2), shape, 1, default, 0, null, InventoryCategory.Generic,
            0, false, false, false, 0);
        var bag = new BackpackSnapshot(3, true, [BackpackRow.Of(slot, item => item == shape ? hammer : item),
            BackpackRow.Of(slot with { Slot = SlotId.Of(new(8), 3), Item = logs, Count = 9 }, item => item)]);
        var writer = new NetWriter();
        bag.Encode(writer);
        var reader = new NetReader(writer.WrittenSpan);
        var back = BackpackSnapshot.Decode(ref reader);
        Assert.Equal(bag.Rows, back.Rows);
        Assert.Equal((shape, hammer), (back.Rows[0].Item, back.Rows[0].Face));
        Assert.Equal(logs, back.Rows[1].Face);
        var named = new TerminalPanel.NamedStock("Construction Hammer", shape.Value, 1, hammer.Value);
        Assert.Equal(hammer, named.Icon);
        Assert.Equal(logs, new TerminalPanel.NamedStock("Wood Logs", logs.Value, 40).Icon);
    }

    [Fact]
    public void UnbindAllIsAPlainLedgerRequestAndItsReplyCarriesTheContents()
    {
        var request = new LedgerRequest(9, LedgerAction.UnbindAll, new(1024), Visit: Guid.NewGuid());
        var writer = new NetWriter();
        request.Encode(writer);
        var reader = new NetReader(writer.WrittenSpan);
        Assert.Equal(request, LedgerRequest.Decode(ref reader));
        foreach (var bad in new[] { request with { Binding = Guid.NewGuid() }, request with { Chest = new(1025) } })
        {
            writer.Clear();
            bad.Encode(writer);
            Assert.Throws<NetFormatException>(() => { var r = new NetReader(writer.WrittenSpan); LedgerRequest.Decode(ref r); });
        }

        var reply = StockSnapshot.FromStock(9, new Dictionary<ItemId, long> { [new(7)] = 5 }, StockSnapshot.MaxBytes, [], true,
            StockStatus.UnboundAll) with { Bound = 128, Moved = 120, Skipped = 8 };
        var got = RoundTrip(reply);
        Assert.Equal((StockStatus.UnboundAll, 128, 120, 8), (got.Status, got.Bound, got.Moved, got.Skipped));
        Assert.Equal(5, Assert.Single(got.Rows).Count);
    }

    [Fact]
    public void BackpackRoomCountsEveryPageItCanTake()
    {
        ItemId page = new(77);
        InventorySlot Slot(int index, ItemId item, int count, bool equipped = false) =>
            new(SlotId.Of(new(8), (byte)index), item, count, default, 0, null, InventoryCategory.Generic, 0, false, equipped, false, 0);
        InventorySlot[] bag = [Slot(0, default, 0), Slot(1, page, 18), Slot(2, new(5), 3), Slot(3, default, 0, equipped: true)];
        Assert.Equal(20 + 2, LedgerPages.Room(bag, page, 20));
        Assert.Equal(0, LedgerPages.Room([Slot(0, new(5), 1)], page, 20));
    }
}
