using System.Text;
using System.Text.Json;
using Kiln;
using Kiln.TestKit;
using Xunit;

namespace KilnStorageTerminal.Tests;

// 0.8.1: a picked bound chest's stacks on the Chests tab (a reading can carry one chest's view, a take names one chest
// slot), and a nickname per bound chest kept in the ledger.
public sealed class ChestViewTests
{
    private static readonly ItemId Wood = new(55), Stone = new(56), Shape = new(3261257614), Hammer = new(693164685);
    private static readonly EntityId Ledger = new(1234);

    // A chest's slots: eight to an inventory page, as the game's chests hold them.
    private static SlotId At(int index) => SlotId.Of(new(900u + (uint)index / 8), index % 8);

    private static InventorySlot Slot(int index, ItemId item, int count, InventoryCategory category = InventoryCategory.Generic) =>
        new(At(index), count > 0 ? item : default, count, default, 0, null, category, 0, false, false, false, 0);

    private static StockSnapshot RoundTrip(StockSnapshot sent)
    {
        var writer = new NetWriter();
        sent.Encode(writer);
        while (writer.Length % 4 != 0) writer.Byte(0);
        var reader = new NetReader(writer.WrittenSpan);
        var got = StockSnapshot.Decode(ref reader);
        Assert.True(reader.End);
        return got;
    }

    private static T Wire<T>(T message) where T : INetMessage<T>
    {
        var writer = new NetWriter();
        message.Encode(writer);
        while (writer.Length % 4 != 0) writer.Byte(0);
        var reader = new NetReader(writer.WrittenSpan);
        return T.Decode(ref reader);
    }

    private static void Rejected<T>(T message) where T : INetMessage<T>
    {
        var writer = new NetWriter();
        message.Encode(writer);
        Assert.Throws<NetFormatException>(() => { var reader = new NetReader(writer.WrittenSpan); T.Decode(ref reader); });
    }

    private static ChestView View(Guid binding, ushort slots, params ChestSlotRow[] rows) => new(binding, slots, rows);

    private static ChestSlotRow Row(ushort position, ItemId item, int count, ItemId shown = default) =>
        new(position, At(position), item, count, shown);

    // ---- requests ----

    [Fact]
    public void RenameAndChestReadingsSurviveTheWire()
    {
        var visit = Guid.NewGuid();
        var chest = Guid.NewGuid();
        var rename = new LedgerRequest(7, LedgerAction.Rename, Ledger, Binding: chest, Visit: visit, Nickname: "Ore — 2 ✦");
        Assert.Equal(rename, Wire(rename));
        // an empty nickname shows the chest's own name again
        Assert.Equal(rename with { Nickname = "" }, Wire(rename with { Nickname = "" }));
        var read = new LedgerRequest(8, LedgerAction.Read, Ledger, Binding: chest, Visit: visit);
        Assert.Equal(read, Wire(read));
        Assert.Equal(read with { Binding = default }, Wire(read with { Binding = default }));

        Rejected(rename with { Binding = default });
        Rejected(rename with { Nickname = "Ores\nTwo" });
        Rejected(rename with { Nickname = new string('x', LedgerNames.MaxNicknameBytes + 1) });
        Rejected(rename with { Nickname = new string('é', LedgerNames.MaxNicknameBytes / 2 + 1) });
        Rejected(rename with { Chest = new(1025) });
        foreach (var action in new[] { LedgerAction.Read, LedgerAction.TakeChest, LedgerAction.Unbind, LedgerAction.QuickStack })
            Rejected(new LedgerRequest(9, action, Ledger, Binding: chest, Visit: visit, Nickname: "Ores"));
        Rejected(new LedgerRequest(9, LedgerAction.BindAllNearby, Ledger, Binding: chest, Visit: visit));
    }

    [Fact]
    public void NicknamesAreTrimmedAndBoundedAndHoldNoControlCharacters()
    {
        Assert.Equal("Ores", LedgerNames.Nickname("  Ores \t"));
        Assert.Equal("", LedgerNames.Nickname("   "));
        Assert.Equal("", LedgerNames.Nickname(null));
        Assert.Equal(new string('x', 48), LedgerNames.Nickname(new string('x', 48)));
        Assert.Null(LedgerNames.Nickname(new string('x', 49)));
        Assert.Equal(new string('灰', 16), LedgerNames.Nickname(new string('灰', 16)));
        Assert.Null(LedgerNames.Nickname(new string('灰', 17)));
        Assert.Null(LedgerNames.Nickname("Ores\u0007"));
        Assert.Null(LedgerNames.Nickname("Ore\u0000s"));
    }

    [Fact]
    public void ATakeFromAChestNamesItsChestAndSlotAndNothingElse()
    {
        var visit = Guid.NewGuid();
        var take = new LedgerItemRequest(4, LedgerItemAction.TakeFromChest, Ledger, Wood, 1, SeenCount: 40, Visit: visit,
            Binding: Guid.NewGuid(), ChestSlot: At(3));
        Assert.True(take.Valid);
        Assert.Equal(take, Wire(take));
        var stack = take with { Quantity = 0 };
        Assert.True(stack.Valid);
        Assert.Equal(stack, Wire(stack));
        Assert.True((take with { Quantity = 40 }).Valid);

        foreach (var bad in new[]
        {
            take with { Binding = default }, take with { ChestSlot = default }, take with { BackpackSlot = SlotId.Of(new(100), 0) },
            take with { ItemEntity = new(9080), Stamp = 17 }, take with { SeenCount = 0 }, take with { Quantity = 41 },
            take with { Quantity = -1 }, take with { Item = default }, take with { Visit = default }
        })
        {
            Assert.False(bad.Valid);
            Rejected(bad);
        }
        // the other moves name no chest or chest slot
        var withdraw = new LedgerItemRequest(5, LedgerItemAction.Withdraw, Ledger, Wood, 1, Visit: visit);
        Assert.True(withdraw.Valid);
        Assert.False((withdraw with { Binding = Guid.NewGuid() }).Valid);
        Assert.False((withdraw with { ChestSlot = At(1) }).Valid);
        var deposit = new LedgerItemRequest(6, LedgerItemAction.Deposit, Ledger, Wood, 2, SlotId.Of(new(100), 0), SeenCount: 2,
            Visit: visit);
        Assert.True(deposit.Valid);
        Assert.False((deposit with { Binding = Guid.NewGuid(), ChestSlot = At(1) }).Valid);
        Rejected(deposit with { Binding = Guid.NewGuid() });
    }

    // ---- the chest's view ----

    [Fact]
    public void AChestsViewHasItsOrdinarySlotsInOrderAndItsStacksAsTheyShow()
    {
        var binding = Guid.NewGuid();
        InventorySlot[] slots =
        [
            Slot(0, Wood, 12), Slot(1, default, 0), Slot(2, Shape, 1), Slot(3, Stone, 5, InventoryCategory.Virtual),
            Slot(4, Stone, 0), Slot(5, Stone, 99)
        ];
        var view = ChestView.Of(binding, slots, item => item == Shape ? Hammer : item);
        Assert.Equal(binding, view.Binding);
        // the virtual slot is not one of the chest's slots: five positions
        Assert.Equal(5, view.Slots);
        Assert.False(view.TooLarge);
        Assert.Equal(new[] { (0, Wood, 12, default(ItemId)), (2, Shape, 1, Hammer), (4, Stone, 99, default(ItemId)) },
            view.Rows.Select(row => ((int)row.Position, row.Item, row.Count, row.Shown)));
        Assert.Equal(slots[5].Slot, view.Rows[2].Slot);
        Assert.Equal(Hammer, view.Rows[1].Face);
        Assert.Equal(Wood, view.Rows[0].Face);

        var many = Enumerable.Range(0, ChestView.MaxSlots + 20).Select(i => Slot(i, Wood, 1)).ToArray();
        var capped = ChestView.Of(binding, many);
        Assert.Equal(ChestView.MaxSlots, capped.Slots);
        Assert.Equal(ChestView.MaxSlots, capped.Rows.Length);
    }

    [Fact]
    public void AReadingCarriesOneChestsViewAndTheBindingsNicknames()
    {
        var chest = Guid.NewGuid();
        BindingRow[] bindings =
        [
            new(chest, "Large Chest", true, Paid: true, Nickname: "Ores"),
            new(Guid.NewGuid(), "Large Chest", false, Paid: true),
            new(Guid.NewGuid(), "Small Chest", false, Missing: true, Nickname: "Old food")
        ];
        var view = View(chest, 40, Row(0, Wood, 12), Row(3, Shape, 1, Hammer), Row(39, Stone, 99));
        foreach (var status in new[] { StockStatus.Ready, StockStatus.Moved, StockStatus.NoMove, StockStatus.Renamed })
        {
            var got = RoundTrip(StockSnapshot.FromStock(5, new Dictionary<ItemId, long> { [Wood] = 12, [Stone] = 99 },
                StockSnapshot.MaxBytes, bindings, true, status, chest: view));
            Assert.Equal(status, got.Status);
            Assert.Equal(bindings, got.Bindings);
            Assert.Equal(2, got.Rows.Length);
            var back = Assert.IsType<ChestView>(got.Chest);
            Assert.Equal((chest, (ushort)40, false), (back.Binding, back.Slots, back.TooLarge));
            Assert.Equal(view.Rows, back.Rows);
        }
        Assert.Null(RoundTrip(StockSnapshot.FromStock(5, new Dictionary<ItemId, long>(), StockSnapshot.MaxBytes, bindings, true,
            StockStatus.Ready)).Chest);
        Assert.True(StockSnapshot.HasRows(StockStatus.Renamed));
        Assert.Equal(("Ores", true), (bindings[0].Shown, bindings[0].Nicknamed));
        Assert.Equal(("Large Chest", false), (bindings[1].Shown, bindings[1].Nicknamed));
        // an empty chest's view: its slots, no stacks
        var empty = RoundTrip(StockSnapshot.FromStock(6, new Dictionary<ItemId, long>(), StockSnapshot.MaxBytes, bindings, true,
            StockStatus.Ready, chest: View(chest, 8)));
        Assert.Equal((ushort)8, empty.Chest!.Slots);
        Assert.Empty(empty.Chest.Rows);
    }

    [Fact]
    public void ABadChestViewOrNicknameIsRejected()
    {
        var chest = Guid.NewGuid();
        BindingRow[] bindings = [new(chest, "Large Chest", true)];
        StockSnapshot With(ChestView view, StockStatus status = StockStatus.Ready) =>
            new StockSnapshot(3, status, [], bindings, true) { Chest = view };
        Assert.NotNull(RoundTrip(With(View(chest, 4, Row(0, Wood, 1), Row(3, Stone, 2)))).Chest);

        foreach (var bad in new[]
        {
            View(chest, 4, Row(4, Wood, 1)),                                // past the chest's slots
            View(chest, 4, Row(2, Wood, 1), Row(1, Stone, 1)),              // out of order
            View(chest, 4, Row(2, Wood, 1), Row(2, Stone, 1)),              // one slot twice
            View(chest, 4, Row(0, Wood, 1) with { Slot = default }),        // no slot to take from
            View(chest, 4, Row(0, default, 1)),                             // no item
            View(chest, 4, Row(0, Wood, 0)),                                // no count
            View(chest, 4, Row(0, Wood, -3)),
            View(chest, 4, Row(0, Wood, 1, Wood)),                          // shown as itself, sent twice
            View(chest, 1, Row(0, Wood, 1), Row(1, Stone, 1)),              // more stacks than slots
            View(chest, ChestView.MaxSlots + 1),                            // more slots than a view has
            View(chest, 4, Row(0, Wood, 1)) with { TooLarge = true },       // too large, yet stacks came
        })
            Assert.Throws<NetFormatException>(() => RoundTrip(With(bad)));
        // only a reading with the ledger's contents (or one too large for them) carries a chest's stacks
        Assert.Throws<NetFormatException>(() => RoundTrip(With(View(chest, 4), StockStatus.Busy)));
        Assert.Throws<NetFormatException>(() => RoundTrip(With(View(chest, 4), StockStatus.Nearby)));
        Assert.NotNull(RoundTrip(With(View(chest, 4), StockStatus.TooLarge)).Chest);

        // a nickname the ledger would not keep
        foreach (var nickname in new[] { " Ores", "Ores ", "Or\tes", new string('x', LedgerNames.MaxNicknameBytes + 1) })
            Assert.Throws<NetFormatException>(() => RoundTrip(new StockSnapshot(3, StockStatus.Ready, [],
                [new(chest, "Large Chest", true, Nickname: nickname)], true)));
    }

    // ---- the message size ----

    [Fact]
    public void AtTheSmallestMessageLimitEveryNicknamedBindingStaysActionableAndTheViewGivesWay()
    {
        var name = string.Concat(Enumerable.Repeat("🔥灰", 10));
        var nickname = "Kitchen — " + string.Concat(Enumerable.Repeat("灰", 12));
        Assert.Equal(nickname, LedgerNames.Nickname(nickname));
        var bindings = Enumerable.Range(0, LedgerRules.DefaultBindings)
            .Select(i => new BindingRow(Guid.NewGuid(), name, i % 2 == 0, Paid: true, Missing: i % 4 == 1, Nickname: nickname)).ToArray();
        var view = View(bindings[0].Id, 40, Enumerable.Range(0, 30).Select(i => Row((ushort)i, Wood, i + 1)).ToArray());
        var result = StockSnapshot.FromStock(3, new Dictionary<ItemId, long> { [Wood] = 19 }, 1024, bindings, true,
            StockStatus.Ready, chest: view);
        var writer = new NetWriter();
        result.Encode(writer);
        Assert.InRange(writer.Length, 1, 1024);
        var got = RoundTrip(result);
        Assert.Equal(StockStatus.Ready, got.Status);
        Assert.Equal(19, Assert.Single(got.Rows).Count);
        Assert.Equal(bindings.Select(link => (link.Id, link.Present, link.Missing, link.Paid)),
            got.Bindings.Select(link => (link.Id, link.Present, link.Missing, link.Paid)));
        Assert.All(got.Bindings, link =>
        {
            Assert.True(link.Nicknamed);
            Assert.DoesNotContain("�", link.Nickname + link.Name);
        });
        // the chest's stacks did not fit: the view says so, with its slots, and carries none
        var back = Assert.IsType<ChestView>(got.Chest);
        Assert.Equal((bindings[0].Id, (ushort)40, true), (back.Binding, back.Slots, back.TooLarge));
        Assert.Empty(back.Rows);
    }

    [Fact]
    public void MoreNicknamedBindingsThanNamesHaveRoomForStillFitOrAreRefusedWhole()
    {
        // 40 bindings at 1 KiB leave each 3 bytes of names: the nickname keeps "…", the chest's own name gives way
        var bindings = Enumerable.Range(0, 40)
            .Select(i => new BindingRow(Guid.NewGuid(), "Large Chest", true, Nickname: "Ores and metal bars")).ToArray();
        var result = StockSnapshot.FromStock(3, new Dictionary<ItemId, long>(), 1024, bindings, true, StockStatus.Ready);
        var writer = new NetWriter();
        result.Encode(writer);
        Assert.InRange(writer.Length, 1, 1024);
        var got = RoundTrip(result);
        Assert.Equal(StockStatus.Ready, got.Status);
        Assert.Equal(bindings.Select(link => link.Id), got.Bindings.Select(link => link.Id));
        Assert.All(got.Bindings, link => Assert.Equal(("…", ""), (link.Nickname, link.Name)));
        // too many for even that: refused whole, never cut
        var crowd = Enumerable.Range(0, 50).Select(i => bindings[0] with { Id = Guid.NewGuid() }).ToArray();
        var refused = StockSnapshot.FromStock(3, new Dictionary<ItemId, long>(), 1024, crowd, true, StockStatus.Ready);
        Assert.Equal(StockStatus.TooLarge, refused.Status);
        Assert.Empty(refused.Bindings);
    }

    [Theory]
    [InlineData("Large Chest", "Ores", 40)]
    [InlineData("Large Chest", "Ores and metal bars from the eastern mines", 30)]
    [InlineData("A chest the game names at great length, for sure", "Ores", 20)]
    [InlineData("A chest the game names at great length, for sure", "Ores and metal bars from the eastern mines", 24)]
    [InlineData("Large Chest", "灰灰灰灰灰灰灰灰灰灰灰灰灰灰灰灰", 9)]
    [InlineData("Large Chest", "Ores", 6)]
    [InlineData("Large Chest", "Ores", 5)]
    [InlineData("Large Chest", "Ores", 3)]
    public void TwoNamesShareOneBudgetAndTheNicknameKeepsAtLeastHalf(string own, string nickname, int bytes)
    {
        var fit = StockSnapshot.FitNames(new BindingRow(Guid.NewGuid(), own, true, Nickname: nickname), bytes);
        int nickBytes = Encoding.UTF8.GetByteCount(fit.Nickname), ownBytes = Encoding.UTF8.GetByteCount(fit.Name);
        Assert.InRange(nickBytes + ownBytes, 3, bytes);
        Assert.True(fit.Nicknamed);
        Assert.Equal(fit.Nickname, LedgerNames.Nickname(fit.Nickname));
        if (Encoding.UTF8.GetByteCount(own) + Encoding.UTF8.GetByteCount(nickname) <= bytes)
            Assert.Equal((nickname, own), (fit.Nickname, fit.Name));
        else Assert.True(nickBytes >= Math.Min(Encoding.UTF8.GetByteCount(nickname), Math.Max(3, bytes / 2) - 3));
        // a short own name is kept whole while the nickname is cut
        if (own == "Large Chest" && bytes >= 22) Assert.Equal("Large Chest", fit.Name);
        // without a nickname the whole budget is the name's
        var plain = StockSnapshot.FitNames(new BindingRow(Guid.NewGuid(), own, true), bytes);
        Assert.InRange(Encoding.UTF8.GetByteCount(plain.Name), 1, bytes);
        Assert.False(plain.Nicknamed);
    }

    [Fact]
    public void TheStockComesBeforeAChestsStacksButAChestsStacksComeWhenTheStockCannot()
    {
        var chest = Guid.NewGuid();
        BindingRow[] bindings = [new(chest, "Large Chest", true)];
        var view = View(chest, 40, Enumerable.Range(0, 20).Select(i => Row((ushort)i, Wood, 5)).ToArray());
        var stock = Enumerable.Range(1, 20).ToDictionary(i => new ItemId((uint)i), i => (long)i);
        // 20 stock rows fit 600 bytes, and so do 20 stacks, but not both: the stock stays
        var sent = StockSnapshot.FromStock(4, stock, 600, bindings, true, StockStatus.Ready, chest: view);
        Assert.Equal(StockStatus.Ready, sent.Status);
        Assert.Equal(20, sent.Rows.Length);
        Assert.True(sent.Chest!.TooLarge);
        Assert.Empty(sent.Chest.Rows);
        var writer = new NetWriter();
        sent.Encode(writer);
        Assert.InRange(writer.Length, 1, 600);

        // a stock too large for any reading of this host: the chest's stacks still come, the stock says it is too large
        var huge = Enumerable.Range(1, 200).ToDictionary(i => new ItemId((uint)i), i => (long)i);
        var oversized = RoundTrip(StockSnapshot.FromStock(4, huge, 600, bindings, true, StockStatus.Ready, chest: view));
        Assert.Equal(StockStatus.TooLarge, oversized.Status);
        Assert.Empty(oversized.Rows);
        Assert.Equal(view.Rows, oversized.Chest!.Rows);
    }

    [Fact]
    public void AFullListOfNicknamedBindingsTheLargestStockAndTheLargestChestFitTheChannel()
    {
        var name = new string('x', StockSnapshot.MaxNameBytes);
        var nickname = new string('y', LedgerNames.MaxNicknameBytes);
        var bindings = Enumerable.Range(0, StockSnapshot.MaxBindings)
            .Select(i => new BindingRow(Guid.NewGuid(), name, true, Paid: true, Nickname: nickname)).ToArray();
        var stock = Enumerable.Range(1, StockSnapshot.MaxRows).ToDictionary(i => new ItemId((uint)i), i => (long)i);
        var view = View(bindings[5].Id, ChestView.MaxSlots,
            Enumerable.Range(0, ChestView.MaxSlots).Select(i => Row((ushort)i, Wood, 1, Hammer)).ToArray());
        var sent = StockSnapshot.FromStock(2, stock, StockSnapshot.MaxBytes, bindings, true, StockStatus.Ready, chest: view);
        Assert.Equal(StockStatus.Ready, sent.Status);
        var writer = new NetWriter();
        sent.Encode(writer);
        Assert.InRange(writer.Length, 1, StockSnapshot.MaxBytes);
        Assert.True(StockSnapshot.MaxBytes <= 256 * 1024, "Kiln's default message limit is 256 KiB.");
        var got = RoundTrip(sent);
        Assert.Equal(bindings, got.Bindings);
        Assert.Equal(StockSnapshot.MaxRows, got.Rows.Length);
        Assert.Equal(ChestView.MaxSlots, got.Chest!.Rows.Length);
    }

    // ---- saved bindings ----

    // The shape 0.8.0 saved (no Nickname field).
    private sealed record ChestBinding080(Guid Id, Guid Template, string Name, bool Paid = false);
    private sealed record LedgerBindings080(long? SpawnTime, List<ChestBinding080> Chests, WorldPosition? Position = null);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BindingsSavedBy080ReadWithoutNicknamesAndNicknamesRoundTrip(bool fields)
    {
        var options = new JsonSerializerOptions { IncludeFields = fields };
        var id = Guid.NewGuid();
        var json = JsonSerializer.Serialize(new LedgerBindings080(2100, [new(id, Guid.NewGuid(), "Ores", true)], new(1, 2, 3)), options);
        var read = JsonSerializer.Deserialize<LedgerCirculation.LedgerBindings>(json, options)!;
        var link = Assert.Single(read.Chests);
        Assert.Equal((id, "Ores", true, (string?)null), (link.Id, link.Name, link.Paid, link.Nickname));

        read.Chests[0] = link with { Nickname = "Kitchen" };
        var again = JsonSerializer.Deserialize<LedgerCirculation.LedgerBindings>(JsonSerializer.Serialize(read, options), options)!;
        Assert.Equal("Kitchen", Assert.Single(again.Chests).Nickname);
    }

    [Fact]
    public void ALedgerKeepsValidNicknamesAndRefusesBadOnes()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        kiln.Spawned.AddTemplate(LedgerCirculation.LedgerTemplate, TemplateKind.Prop);
        kiln.Step();
        kiln.As(mod, () =>
        {
            var placed = Spawn.TryEntity(LedgerCirculation.LedgerTemplate, new(4, 2, 4));
            Assert.True(placed.Ok, placed.Reason);
            var ledger = Spawn.Inspect(placed.Entity)!;
            var template = Guid.NewGuid();
            LedgerCirculation.LedgerBindings Bindings(params string?[] nicknames) =>
                new(ledger.SpawnTime, nicknames.Select((nick, i) =>
                    new LedgerCirculation.ChestBinding(Guid.NewGuid(), template, $"Chest {i}", true, nick)).ToList(), ledger.Position);

            // a 0.8.0 save: no nicknames
            EntityData.Set(placed.Entity, LedgerCirculation.BindingsKey,
                new LedgerBindings080(ledger.SpawnTime, [new(Guid.NewGuid(), template, "Ores", true)], ledger.Position));
            var old = LedgerCirculation.ReadBindings(ledger);
            Assert.Null(Assert.Single(old!.Chests).Nickname);

            EntityData.Set(placed.Entity, LedgerCirculation.BindingsKey, Bindings(null, "Kitchen", "灰 ✦ 2"));
            Assert.Equal(new[] { null, "Kitchen", "灰 ✦ 2" }, LedgerCirculation.ReadBindings(ledger)!.Chests.Select(c => c.Nickname));

            foreach (var bad in new[] { "", " Kitchen", "Kitchen\n", new string('x', LedgerNames.MaxNicknameBytes + 1) })
            {
                EntityData.Set(placed.Entity, LedgerCirculation.BindingsKey, Bindings("Kitchen", bad));
                Assert.Throws<InvalidDataException>(() => LedgerCirculation.ReadBindings(ledger));
            }
        });
    }

    // ---- the host's checks ----

    [Fact]
    public void ARenameOrATakeFromAChestNeedsTheReadersOwnVisitInOrder()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        var owner = kiln.Players.Join("Owner", rights: PlayerPermissions.AccessInventories | PlayerPermissions.EditBase);
        var other = kiln.Players.Join("Other", rights: PlayerPermissions.AccessInventories | PlayerPermissions.EditBase);
        kiln.Spawned.AddTemplate(LedgerCirculation.LedgerTemplate, TemplateKind.Prop);
        kiln.Step();
        kiln.As(mod, () =>
        {
            var placed = Spawn.TryEntity(LedgerCirculation.LedgerTemplate, new(1, 3, 5));
            Assert.True(placed.Ok, placed.Reason);
            var book = new LedgerCirculation();
            var visit = Assert.IsType<LedgerOpened>(book.Observe(owner.Entity, placed.Entity)).Visit;
            var chest = Guid.NewGuid();
            var rename = new LedgerRequest(2, LedgerAction.Rename, placed.Entity, Binding: chest, Visit: visit, Nickname: "Ores");
            StockStatus Rename(EntityId who, LedgerRequest request) => book.Rename(who, request, StockSnapshot.MaxBytes).Status;

            Assert.Equal(StockStatus.AccessDenied, Rename(EntityId.None, rename));
            // (a nickname is trimmed: only a control character inside it is refused)
            Assert.Equal(StockStatus.AccessDenied, Rename(owner.Entity, rename with { Nickname = "Or\nes" }));
            Assert.Equal(StockStatus.AccessDenied, Rename(owner.Entity, rename with { Binding = default }));
            Assert.Equal(StockStatus.AccessDenied, Rename(owner.Entity, rename with { Action = LedgerAction.Unbind }));
            Assert.Equal(StockStatus.OpenLedger, Rename(other.Entity, rename));
            Assert.Equal(StockStatus.OpenLedger, Rename(owner.Entity, rename with { Visit = Guid.NewGuid() }));
            // TestKit supplies no base service: a valid rename reaches the reader's checks and goes no further
            var reply = book.Rename(owner.Entity, rename, StockSnapshot.MaxBytes);
            Assert.Equal(StockStatus.Unavailable, reply.Status);
            Assert.Empty(reply.Bindings);
            // a replayed number, and one too soon after the last change
            Assert.Equal(StockStatus.Busy, Rename(owner.Entity, rename));
            Assert.Equal(StockStatus.Busy, Rename(owner.Entity, rename with { Number = 3 }));

            // a take on a ledger of its own (the rename above holds this one's change window)
            var shelf = new LedgerCirculation();
            var reading = Assert.IsType<LedgerOpened>(shelf.Observe(owner.Entity, placed.Entity)).Visit;
            var take = new LedgerItemRequest(10, LedgerItemAction.TakeFromChest, placed.Entity, Wood, 1, SeenCount: 3, Visit: reading,
                Binding: chest, ChestSlot: At(0));
            StockStatus Take(EntityId who, LedgerItemRequest request)
            {
                var task = shelf.TransferItem(who, request, StockSnapshot.MaxBytes);
                Assert.True(task.IsCompleted);
                return task.Result.Status;
            }
            Assert.Equal(StockStatus.AccessDenied, Take(owner.Entity, take with { ChestSlot = default }));
            Assert.Equal(StockStatus.OpenLedger, Take(other.Entity, take));
            Assert.Equal(StockStatus.OpenLedger, Take(owner.Entity, take with { Visit = Guid.NewGuid() }));
            Assert.Equal(StockStatus.Unavailable, Take(owner.Entity, take));
            Assert.Equal(StockStatus.Busy, Take(owner.Entity, take));
            Assert.Equal(StockStatus.Busy, Take(owner.Entity, take with { Number = 11 }));
        });
    }

    // ---- the screen's rules ----

    [Fact]
    public void ChestSearchMatchesTheChestsOwnNameOrItsNickname()
    {
        BindingRow[] chests =
        [
            new(Guid.NewGuid(), "Large Chest", true, Nickname: "Ores"),
            new(Guid.NewGuid(), "Large Chest", true, Nickname: "Kitchen"),
            new(Guid.NewGuid(), "Small Chest", false),
            default
        ];
        Assert.Equal(new[] { "Ores" }, TerminalPanel.ChestRows(chests, " ORE ").Select(row => row.Shown));
        Assert.Equal(new[] { "Ores", "Kitchen" }, TerminalPanel.ChestRows(chests, "large").Select(row => row.Shown));
        Assert.Equal(new[] { "Ores", "Kitchen", "Small Chest" }, TerminalPanel.ChestRows(chests, "chest").Select(row => row.Shown));
        Assert.Empty(TerminalPanel.ChestRows(chests, "Forge"));
        Assert.Same(chests, TerminalPanel.ChestRows(chests, ""));
        // a nickname leads the row, the chest's own name follows in its second line
        Assert.Equal("Large Chest · Bound before Ledger Pages", TerminalPanel.ChestSubtitle(chests[0]));
        Assert.Equal("Bound before Ledger Pages", TerminalPanel.ChestSubtitle(chests[2]));
        Assert.Equal("One Ledger Page", TerminalPanel.ChestSubtitle(chests[2] with { Paid = true }));
        Assert.Equal("Picked up or destroyed", TerminalPanel.ChestSubtitle(chests[0] with { Name = "", Missing = true, Present = false }));
    }

    [Fact]
    public void AChestIsReadOncePerPickAfterTheHostsLimitAndThePickSettle()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        const long now = 100_000;
        long settled = now - TerminalPanel.ChestReadSettleMs, read = now - TerminalPanel.ChestReadGapMs;
        Assert.True(TerminalPanel.ChestReadDue(a, Guid.Empty, Guid.Empty, idle: true, now, read, settled));
        Assert.True(TerminalPanel.ChestReadDue(a, b, b, idle: true, now, read, settled));
        // nothing picked, its stacks already shown, or already asked for this pick: no reading (never a loop)
        Assert.False(TerminalPanel.ChestReadDue(Guid.Empty, Guid.Empty, Guid.Empty, idle: true, now, read, settled));
        Assert.False(TerminalPanel.ChestReadDue(a, a, Guid.Empty, idle: true, now, read, settled));
        Assert.False(TerminalPanel.ChestReadDue(a, Guid.Empty, a, idle: true, now, read, settled));
        // busy, too soon after the last reading for the host (350 ms), or the pick still moving
        Assert.False(TerminalPanel.ChestReadDue(a, Guid.Empty, Guid.Empty, idle: false, now, read, settled));
        Assert.False(TerminalPanel.ChestReadDue(a, Guid.Empty, Guid.Empty, idle: true, now, now - 349, settled));
        Assert.False(TerminalPanel.ChestReadDue(a, Guid.Empty, Guid.Empty, idle: true, now, read + 1, settled));
        Assert.False(TerminalPanel.ChestReadDue(a, Guid.Empty, Guid.Empty, idle: true, now, read, settled + 1));
        Assert.True(TerminalPanel.ChestReadGapMs > 350);
    }

    // The panel's events, as ChestViewState sees them: Choose (a row picked) and TabChanged each drop the stacks shown, and so
    // does the list making way for Find chests (its Back returns to the same pick without another event).
    [Theory]
    [InlineData("network or range row", 2)]  // Choose(network / range), then Choose(A)
    [InlineData("Items tab", 2)]             // TabChanged to Items, then TabChanged back to Chests
    [InlineData("Find chests", 1)]           // the nearby list opens; Back shows A again
    public void AChestReturnedToIsReadAgainAndItsOldStacksAreNotOfferedMeanwhile(string away, int events)
    {
        Assert.NotEmpty(away);
        var a = Guid.NewGuid();
        var state = new ChestViewState();
        long now = 100_000;
        // A is picked, read once the pick settles, and its stacks arrive with reading 7
        state.PickChanged(now);
        now += TerminalPanel.ChestReadSettleMs;
        Assert.True(state.Due(a, idle: true, now));
        state.Sent(a, now);
        var old = TerminalPanel.ChestContents.Of(View(a, 4, Row(0, Wood, 12)), 7, _ => "Wood");
        state.Accept(old);
        Assert.Same(old, state.For(a));
        Assert.False(state.Due(a, idle: true, now + 60_000));

        // away and back to A with no reading accepted in between (another player may change A meanwhile)
        for (int i = 0; i < events; i++)
        {
            now += 1_000;
            state.PickChanged(now);
        }

        // A's old stacks are neither shown nor offered for takes, and a fresh reading of A is due once the pick settles
        Assert.Null(state.For(a));
        Assert.Equal(Guid.Empty, state.Asked);
        Assert.False(state.Due(a, idle: true, now + TerminalPanel.ChestReadSettleMs - 1));
        now += TerminalPanel.ChestReadSettleMs;
        Assert.True(state.Due(a, idle: true, now));
        state.Sent(a, now);
        // still nothing to take while that reading is on its way, and it is asked for once
        Assert.Null(state.For(a));
        Assert.Equal(a, state.Asked);
        Assert.False(state.Due(a, idle: true, now + 60_000));
        var fresh = TerminalPanel.ChestContents.Of(View(a, 4, Row(0, Wood, 3)), 8, _ => "Wood");
        state.Accept(fresh);
        Assert.Same(fresh, state.For(a));
        Assert.False(state.Due(a, idle: true, now + 60_000));
    }

    [Fact]
    public void AReadingWithoutTheChestsStacksIsNotRepeatedUntilThePickChanges()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        var state = new ChestViewState();
        long now = 100_000;
        state.PickChanged(now);
        now += TerminalPanel.ChestReadGapMs;
        state.Sent(a, now);
        state.Accept(null);
        // the reply carried no stacks for A (out of reach by the time the host read it): no reading loop
        Assert.Null(state.For(a));
        Assert.False(state.Due(a, idle: true, now + 60_000));
        // a pick or tab change asks once more
        now += 60_000;
        state.PickChanged(now);
        Assert.True(state.Due(a, idle: true, now + TerminalPanel.ChestReadSettleMs));

        // a reading of B that lands after the pick moved on to A shows nothing for A, and A is read in its turn
        state.Sent(b, now);
        state.PickChanged(now + 100);
        state.Accept(TerminalPanel.ChestContents.Of(View(b, 4, Row(0, Wood, 1)), 9, _ => "Wood"));
        Assert.Null(state.For(a));
        Assert.True(state.Due(a, idle: true, now + 100 + TerminalPanel.ChestReadGapMs));
    }

    [Fact]
    public void AChestsCellsSitAtTheirSlotsWithNamesMadeOnce()
    {
        var chest = Guid.NewGuid();
        var view = View(chest, 6, Row(1, Wood, 1200), Row(4, Shape, 1, Hammer));
        var names = new List<ItemId>();
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            var shown = TerminalPanel.ChestContents.Of(view, 17, item =>
            {
                names.Add(item);
                return item == Hammer ? "Construction Hammer" : "Wood Logs";
            });
            Assert.Equal((chest, 17u, 6, 2, false), (shown.Binding, shown.Reading, shown.Slots, shown.Filled, shown.TooLarge));
            Assert.Equal(6, shown.Cells.Length);
            Assert.Equal(new[] { false, true, false, false, true, false }, shown.Cells.Select(cell => cell is not null));
            Assert.Equal("Wood Logs · 1,200", shown.Cells[1]!.Tip);
            Assert.Equal(("Construction Hammer", Shape), (shown.Cells[4]!.Name, shown.Cells[4]!.Row.Item));
            // names come from the shown item, once per stack
            Assert.Equal(new[] { Wood, Hammer }, names);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
        var tooLarge = TerminalPanel.ChestContents.Of(view with { Rows = [], TooLarge = true }, 18, _ => "x");
        Assert.True(tooLarge.TooLarge);
        Assert.Equal(6, tooLarge.Slots);
        Assert.Empty(tooLarge.Cells);
    }

    [Fact]
    public void AChestsHintsSayHowToTakeOneOrAStack()
    {
        var keys = TerminalPanel.HintsFor(TerminalPanel.PageMode.Chest, pad: false, steps: false);
        Assert.Contains(keys, hint => hint.Action == UiHintAction.Confirm && hint.Label == "Take one");
        Assert.Contains(keys, hint => hint.Action == UiHintAction.Alt && hint.Label == "Take stack" && hint.Key == "Shift");
        var pad = TerminalPanel.HintsFor(TerminalPanel.PageMode.Chest, pad: true, steps: false);
        Assert.Contains(pad, hint => hint.Action == UiHintAction.Alt && hint.Label == "Take stack" && string.IsNullOrEmpty(hint.Key));
        Assert.Equal(UiHintAction.Back, pad[^1].Action);
        Assert.Equal(new[] { UiHintAction.Alt, UiHintAction.Back },
            TerminalPanel.HintsFor(TerminalPanel.PageMode.Chest, pad: true, steps: false, compact: true).Select(hint => hint.Action));
    }
}
