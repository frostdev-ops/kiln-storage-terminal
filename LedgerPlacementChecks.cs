#if LEDGER_LAB
using Kiln;
using Kiln.Testing;

namespace KilnStorageTerminal;

// Only compiled with -p:LedgerLab=true. Use a disposable dedicated world.
public sealed class LedgerPlacementChecks
{
    private static readonly Guid Altar = new("5bcf6d3e-6067-4e25-a0f9-dab49aed4ae3");
    private static readonly Guid Ordinary = new("65baa890-022a-454b-9cb7-b92cb8c06cd4");
    private static readonly ItemId Wood = new(722268629);
    private const string FixtureKey = "lab.fixture";
    private sealed record Fixture(Guid Template, WorldPosition At);

    [KilnTest(TimeoutSeconds = 60)]
    public async Task PlaceBindAndSave(TestContext test)
    {
        try
        {
            var template = GetTemplate();
            Assert.True(Content.Items.Get(LedgerCirculation.LedgerItem) is { } item && item.Id != 0, "Ledger item missing");
            Assert.True(Content.Recipes.Get(LedgerCirculation.LedgerItem + ".recipe") is not null, "Ledger recipe missing");
            Assert.True(Content.Items.Get(LedgerPages.Item) is { } page && page.Id != 0, "Ledger Page item missing");
            Assert.True(Content.Recipes.Get(LedgerPages.Item + ".recipe") is not null, "Ledger Page recipe missing");
            var at = await FindBase(test);
            if (WorldData.TryGet<Fixture>(FixtureKey, out _)) Assert.Skip("This world already has a finished ledger fixture.");
            var ledger = PlaceOnce(template, Offset(at, 3));
            var first = PlaceOnce(Ordinary, Offset(at, 5));
            var second = PlaceOnce(Ordinary, Offset(at, 7));
            var unbound = PlaceOnce(Ordinary, Offset(at, 9));
            await test.Until(() => new[] { ledger, first, second, unbound }.All(id => !id.IsNone &&
                Items.Read(id) is { Initialized: true }), TimeSpan.FromSeconds(10), "placed containers to initialize");
            Assert.True(EntityData.IsPersistent(ledger), "The placed ledger must be saveable");
            var prop = Spawn.Inspect(ledger)!;
            Assert.True(LedgerCirculation.IsLedger(prop), $"Unexpected ledger template {prop.TemplateName}");
            Assert.True((await Items.Give(first, Wood, 17)).Succeeded);
            Assert.True((await Items.Give(second, Wood, 29)).Succeeded);
            Assert.True((await Items.Give(unbound, Wood, 53)).Succeeded);
            Assert.True((await Items.Give(ledger, Wood, 3)).Succeeded);
            Assert.True(LedgerCirculation.Bind(prop, Spawn.Inspect(first)!) == StockStatus.Bound);
            Assert.True(LedgerCirculation.Bind(prop, Spawn.Inspect(first)!) == StockStatus.AlreadyBound);
            Assert.True(LedgerCirculation.Bind(prop, Spawn.Inspect(second)!) == StockStatus.Bound);
            CheckStock(ledger, 46);
            WorldData.Set(FixtureKey, new Fixture(template, prop.Position));
            var saved = await Saves.Request();
            Assert.True(saved.Success, saved.Error);
        }
        catch (KilnUnavailableException e) { throw new InvalidOperationException(e.Message, e); }
    }

    [KilnTest(TimeoutSeconds = 60)]
    public async Task StockAndBindingsSurviveRestart(TestContext test)
    {
        try
        {
            if (!WorldData.TryGet<Fixture>(FixtureKey, out var fixture)) Assert.Skip("Run PlaceBindAndSave and restart the lab first.");
            var saved = fixture!;
            EntityId ledger = default;
            await test.Until(() =>
            {
                ledger = Spawn.Find(saved.Template, saved.At, 0.5, 2).SingleOrDefault();
                return !ledger.IsNone && LedgerCirculation.ReadBindings(Spawn.Inspect(ledger)!) is { Chests.Count: 2 };
            }, TimeSpan.FromSeconds(15), "the saved ledger with two bindings");
            CheckStock(ledger, 46);
        }
        catch (KilnUnavailableException e) { throw new InvalidOperationException(e.Message, e); }
    }

    [KilnTest(TimeoutSeconds = 30)]
    public async Task LedgerUsesTheNativeChestInteraction(TestContext test)
    {
        try
        {
            if (!WorldData.TryGet<Fixture>(FixtureKey, out var fixture)) Assert.Skip("Run PlaceBindAndSave first.");
            var location = fixture!.At;
            var ledger = Spawn.Find(fixture.Template, location, 0.5, 2).Single();
            var ordinary = Spawn.Find(Ordinary, new WorldPosition(location.X + 2, location.Y, location.Z), 0.5, 2).Single();
            var guestAt = new WorldPosition(location.X + 1, location.Y, location.Z - 1);
            var guest = await Spawn.Entity("1_Player", guestAt, options: new() { Flags = SpawnFlags.Transient });
            Assert.True(!guest.IsNone, "The test character could not be spawned");
            try
            {
                await test.Ticks(40);
                var baseline = await NativeInteraction(test, guest, ordinary);
                var actual = await NativeInteraction(test, guest, ledger);
                Assert.True(actual == baseline, $"Ledger acceptance {actual} differs from the ordinary chest baseline {baseline}.");
                if (!baseline) Assert.Skip("The native chest interaction requires a real connected player on this lab.");
            }
            finally
            {
                if (!Spawn.Destroy(guest)) test.Log.Warn("The fixture character had already gone.");
            }
        }
        catch (KilnUnavailableException e) { throw new InvalidOperationException(e.Message, e); }
    }

    [KilnTest(TimeoutSeconds = 30)]
    public async Task LedgerHidesNativeEmptyCaption(TestContext test)
    {
        if (!WorldData.TryGet<Fixture>(FixtureKey, out var fixture)) Assert.Skip("Run PlaceBindAndSave first.");
        var placed = fixture!;
        var ledger = EntityId.None;
        await test.Until(() =>
        {
            ledger = Spawn.Find(placed.Template, placed.At, 0.5, 2).SingleOrDefault();
            return !ledger.IsNone && Items.Read(ledger) is { Initialized: true };
        }, TimeSpan.FromSeconds(10), "the saved ledger with its inventory");

        var template = Content.Templates.Get(LedgerCirculation.LedgerTemplate)!;
        var chest = Content.Templates.Get(Ordinary)!;
        var flagsType = GameTypes.Find("keen::ecs::InventoryFlags")!;
        var preview = 1L << (int)flagsType.EnumValues.Single(f => f.Name == "ShowContentPreview").Value;
        var flagsField = GameTypes.Find("keen::ecs::InventorySetup")!.Resolved.Field("inventoryFlags")!.Value;
        var chestFlags = chest.Get("InventorySetup.inventoryFlags").Integer;
        var expected = chestFlags & ~preview;
        Assert.True((chestFlags & preview) != 0 && template.Get("InventorySetup.inventoryFlags").Integer == expected,
            "Only the ledger clone should omit the ordinary chest's content preview.");
        var setup = World.ReadBytes(ledger, "InventorySetup");
        Assert.True(setup is not null && flagsField.Offset < setup.Length && setup[flagsField.Offset] == expected,
            "The previously placed ledger must inherit the new preview setting.");
        Assert.True(template.Get("InteractionOfferRuntime.defaultVerbId").Integer == 1662597084,
            "The ledger must keep its native Read prompt.");
    }

    [KilnTest(TimeoutSeconds = 45)]
    public async Task AuthorizedPlayerCanBindAndMoveThroughRelays(TestContext test)
    {
        if (!WorldData.TryGet<Fixture>(FixtureKey, out var fixture)) Assert.Skip("Run PlaceBindAndSave first.");
        var player = Players.All.FirstOrDefault(p => p.InGame && p.Name == "Ledger Attuner" &&
            p.PermissionsKnown && p.Can(PlayerPermissions.AccessInventories | PlayerPermissions.EditBase));
        if (player is null) Assert.Skip("Requires a connected lab player named Ledger Attuner with inventory and edit rights.");
        var at = fixture!.At;
        var ledger = Spawn.Find(fixture.Template, at, 0.5, 2).Single();
        Assert.True(Content.Templates.Get(LedgerCirculation.LedgerTemplate)?.Get("ModelResource.model").Guid ==
            new Guid("616ff370-4fd9-5bbe-82e5-9d4cb493ba78"), "The placed ledger template must reference the custom model.");
        Assert.True(Content.Items.Get(LedgerCirculation.LedgerItem)?.GetRef("equipment.placedEntity") == fixture.Template,
            "The craftable ledger must still place the same saved template.");
        var relayTemplate = Content.Templates.Get(LedgerReach.RelayTemplate)?.Guid ?? throw new InvalidOperationException("Flame Relay did not register.");
        Assert.True(Content.Items.Get("kiln-storage-terminal.flame-relay") is { } relayItem && relayItem.Id != 0);
        Assert.True(Content.Recipes.Get("kiln-storage-terminal.flame-relay.recipe") is not null);
        foreach (var look in LedgerReach.RelayLooks)
        {
            var name = look.Template[..^".prop".Length];
            Assert.True(Content.Templates.Get(look.Template) is not null && Content.Items.Get(name) is { Id: not 0 } &&
                Content.Recipes.Get(name + ".recipe") is not null, $"The relay look {name} did not register.");
        }
        WorldPosition At(int x) => new(at.X + x, at.Y, at.Z);
        var directChest = Spawn.Find(Ordinary, At(6), 0.5, 2).Single();
        var magic = Content.Items.Get("Prop_Storage_24_T1_Box_Magic")!.GetRef("equipment.placedEntity");
        var distant = PlaceOnce(magic, At(-21));
        var outer = PlaceOnce(relayTemplate, At(-17));
        Assert.True(!distant.IsNone && !outer.IsNone, "Could not place the chest and the outlying relay in the test base.");
        await test.Until(() => Items.Read(distant) is { Initialized: true }, TimeSpan.FromSeconds(10), "the distant chest");
        int Count(EntityId owner) => Items.Read(owner)!.Slots
            .Where(slot => slot.Category == InventoryCategory.Generic && slot.Item == Wood).Sum(slot => slot.Count);
        if (Count(distant) == 0)
            Assert.True((await Items.Give(distant, Wood, 13)).Succeeded);

        var policy = new LedgerCirculation();
        LedgerOpened? opening = null;
        using var observer = Events.On<InteractionResultEvent>(e =>
        {
            if (e.Guest == player!.Entity && e.Accepted)
                opening = policy.Observe(e.Guest, e.Host) ?? opening;
        });
        Assert.True(await NativeInteraction(test, player!.Entity, ledger), "The game must accept reading the ledger.");
        Assert.True(opening is not null, "An accepted ledger interaction must create a visit.");
        uint seq = 0;
        Guid visit = opening!.Visit;
        LedgerRequest Request(LedgerAction action, EntityId chest = default, Guid binding = default) =>
            new(++seq, action, ledger, chest, binding, visit);
        StockSnapshot Send(LedgerAction action, EntityId chest = default, Guid binding = default) =>
            policy.Handle(player.Entity, Request(action, chest, binding), StockSnapshot.MaxBytes);
        Task Delay() => test.Delay(TimeSpan.FromMilliseconds(400));
        long WoodIn(StockSnapshot snapshot) => snapshot.Rows.Single(row => row.Item == Wood).Count;

        Assert.True(WoodIn(Send(LedgerAction.Read)) == 46);
        var direct = Send(LedgerAction.ScanNearby);
        Assert.True(direct.Status == StockStatus.Nearby, $"Scan gave {direct.Status}.");
        Assert.True(direct.Relays == 0 && direct.Candidates.Any(chest => chest.Entity == directChest) &&
            !direct.Candidates.Any(chest => chest.Entity == distant));
        await Delay();
        Assert.True(Send(LedgerAction.BindNearby, distant).Status == StockStatus.OpenOrdinaryChest);
        var inner = PlaceOnce(relayTemplate, At(-7));
        Assert.True(!inner.IsNone, "The joining Flame Relay could not be placed.");
        await Delay();
        var extended = Send(LedgerAction.ScanNearby);
        Assert.True(extended.Status == StockStatus.Nearby && extended.Relays == 2 &&
            extended.Candidates.Any(chest => chest.Entity == distant),
            $"Relay scan gave {extended.Status} with {extended.Relays} connected relays and {extended.Candidates.Length} candidate chests.");
        await Delay();
        var range = policy.ReadRange(player.Entity, new(1, ledger, visit));
        Assert.True(range.Status == StockStatus.Ready && range.Centers.Length == 3, "Survey needs the ledger and two relays.");
        var surveyed = await LedgerTerrainSurvey.Sample(range, () => test.Ticks());
        Assert.True(surveyed.GroundHeights.Any(h => h != LedgerRangeSnapshot.NoGround), "Expected terrain under the survey rings.");

        var pageItem = LedgerCirculation.PageItem()!;
        Assert.True((await Items.Give(player.Entity, pageItem.Id, 2)).Succeeded);
        var bound = await policy.ChangeBindings(player.Entity, Request(LedgerAction.BindAllNearby), StockSnapshot.MaxBytes);
        Assert.True(bound.Bound == 2 && bound.Pages.Carried == 0, $"Bind all paid {bound.Bound} pages.");
        Assert.True(bound.Bindings.Length == 4 && WoodIn(bound) == 112);
        // Scan sorts by distance, so the distant chest is the last entry.
        var link = bound.Bindings[^1].Id;
        var directLink = bound.Bindings[^2].Id;
        var placedLedger = Spawn.Inspect(ledger)!;
        var home = Bases.Of(ledger)!;
        var innerAt = Spawn.Inspect(inner)!.Position;
        var outerAt = Spawn.Inspect(outer)!.Position;
        var chestAt = Spawn.Inspect(distant)!.Position;
        var edges = RelayFlame.Links(placedLedger, home.Id, LedgerReach.Read(placedLedger.Position, home));
        Assert.True(edges.Contains(new RelayEdge(chestAt, outerAt)) && edges.Contains(new RelayEdge(outerAt, innerAt)) &&
            edges.Contains(new RelayEdge(innerAt, placedLedger.Position)),
            "World particles must follow the bound magic chest through both relays into the ledger.");
        LedgerParticlePulse? delivered = null;
        new RelayFlame().Tick((recipient, pulse) =>
        {
            if (recipient == player.Entity) delivered = pulse;
        });
        Assert.True(delivered is not null && delivered.Flights.Any(f =>
            f.Origin.DistanceTo(RelayFlame.Raised(innerAt, RelayFlame.CrystalHeight)) < .001) &&
            delivered.Glows.Any(at => at.DistanceTo(RelayFlame.Raised(outerAt, RelayFlame.CrystalHeight)) < .001),
            "The nearby reader must receive the local particle pulse with crystal origins.");

        Assert.True((await Items.Give(player.Entity, Wood, 4)).Succeeded);
        var supplied = Count(player.Entity);
        await Delay();
        var stacked = await policy.Transfer(player.Entity, Request(LedgerAction.QuickStack, binding: link), StockSnapshot.MaxBytes);
        Assert.True(stacked.Status == StockStatus.Moved && Count(distant) == 13 + supplied && Count(player.Entity) == 0,
            $"Quick stack returned {stacked.Status}, moved {stacked.Moved}.");
        Assert.True(WoodIn(stacked) == 112 + supplied);
        await Delay();
        var taken = await policy.Transfer(player.Entity, Request(LedgerAction.TakeChest, binding: link), StockSnapshot.MaxBytes);
        Assert.True(taken.Status == StockStatus.Moved && Count(distant) == 0 && Count(player.Entity) == 13 + supplied,
            $"Take all returned {taken.Status}, moved {taken.Moved}.");
        Assert.True(WoodIn(taken) == 99);

        if (CheckedTransfers.Available)
        {
            var flint = new ItemId(Content.Items.Get("Material_T1_Stone_Flint")!.Id);
            Assert.True((await Items.Give(distant, flint, 7)).Succeeded);
            Assert.True((await Items.Give(player.Entity, flint, 5)).Succeeded);
            var current = Send(LedgerAction.Read);
            var bag = policy.Backpack(player.Entity, visit, current, StockSnapshot.MaxBytes);
            var source = bag.SelectMany(part => part.Rows).First(r => r.Item == flint && r.Count >= 5);
            Assert.True(bag.All(part => part.TransfersAvailable));
            LedgerItemRequest Deposit(uint n) => new(n, LedgerItemAction.Deposit, ledger, flint,
                3, source.Slot, source.ItemEntity, source.Stamp, source.Count, visit);
            await Delay();
            var deposited = await policy.TransferItem(player.Entity, Deposit(++seq), StockSnapshot.MaxBytes);
            int FlintInChest() => Items.Read(distant)!.Slots.Where(s => s.Item == flint).Sum(s => s.Count);
            Assert.True(deposited.Moved == 3 && FlintInChest() == 10,
                $"Deposit must choose the existing stack in the bound magic chest. {deposited.Status}, moved {deposited.Moved}");
            await Delay();
            var stale = await policy.TransferItem(player.Entity, Deposit(++seq), StockSnapshot.MaxBytes);
            Assert.True(stale.Moved == 0 && FlintInChest() == 10, "A changed source slot must be rejected.");
            await Delay();
            var withdraw = new LedgerItemRequest(++seq, LedgerItemAction.Withdraw, ledger, flint, 2, source.Slot,
                SeenCount: source.Count - 3, Visit: visit);
            var moved = await policy.TransferItem(player.Entity, withdraw, StockSnapshot.MaxBytes);
            Assert.True(moved.Moved == 2 && FlintInChest() == 8 &&
                Items.Read(player.Entity)!.Slots.Single(s => s.Slot == source.Slot).Count == source.Count - 1,
                $"Drop onto the selected backpack slot must move exactly two. {moved.Status}, moved {moved.Moved}");
            await Delay();
            int stackSize = Items.Get(flint)!.MaxStack;
            var excessive = await policy.TransferItem(player.Entity, new(++seq, LedgerItemAction.Withdraw, ledger, flint,
                stackSize, source.Slot, SeenCount: source.Count - 1, Visit: visit), StockSnapshot.MaxBytes);
            Assert.True(excessive.Status == StockStatus.BackpackRoom && excessive.Moved == 0 && FlintInChest() == 8,
                $"A split that exceeds the chosen slot’s capacity must move nothing. {excessive.Status}, moved {excessive.Moved}.");

            var firstBound = Spawn.Find(Ordinary, At(2), .5, 2).Single();
            var emptyChestSlot = Items.Read(firstBound)!.Slots.First(s => s.IsEmpty);
            var carried = policy.Backpack(player.Entity, visit, moved, StockSnapshot.MaxBytes)
                .SelectMany(part => part.Rows).Single(row => row.Slot == source.Slot);
            await Delay();
            var quickDeposit = await policy.TransferItem(player.Entity, new(++seq, LedgerItemAction.DepositToEmpty,
                ledger, flint, carried.Count, carried.Slot, carried.ItemEntity, carried.Stamp, carried.Count, visit),
                StockSnapshot.MaxBytes);
            Assert.True(quickDeposit.Moved == carried.Count && FlintInChest() == 8 &&
                Items.Read(firstBound)!.Slots.Single(s => s.Slot == emptyChestSlot.Slot).Count == carried.Count,
                $"Quick deposit must fill the first empty bound slot and leave the matching partial alone. {quickDeposit.Status}.");

            var emptyBagSlot = policy.Backpack(player.Entity, visit, quickDeposit, StockSnapshot.MaxBytes)
                .SelectMany(part => part.Rows).First(slot => slot.Item.IsNone);
            await Delay();
            var quickWithdraw = await policy.TransferItem(player.Entity,
                new(++seq, LedgerItemAction.Withdraw, ledger, flint, 0, emptyBagSlot.Slot, Visit: visit), StockSnapshot.MaxBytes);
            Assert.True(quickWithdraw.Moved == Math.Min(carried.Count, 8) &&
                Items.Read(player.Entity)!.Slots.Single(s => s.Slot == emptyBagSlot.Slot).Count == quickWithdraw.Moved,
                $"Quick withdrawal must move one physical stack to the first empty backpack slot. {quickWithdraw.Status}.");

            await Delay();
            var split = await policy.TransferItem(player.Entity,
                new(++seq, LedgerItemAction.Withdraw, ledger, flint, 2, Visit: visit), StockSnapshot.MaxBytes);
            Assert.True(split.Moved == 2, $"Split must move the entered quantity. {split.Status}, moved {split.Moved}.");
            test.Log.Info("Checked auto-deposit, stale drag, quick moves in both directions and exact split passed.");
        }

        Assert.True(Spawn.Destroy(inner), "The joining Flame Relay could not be removed.");
        await Delay();
        var disconnected = Send(LedgerAction.Read);
        Assert.True(disconnected.Relays == 0 && disconnected.Bindings.Length == 4 && !disconnected.Bindings[^1].Present &&
            disconnected.Bindings[^2].Present,
            "A broken relay path must leave the binding visible and out of reach.");
        var brokenEdges = RelayFlame.Links(placedLedger, home.Id, LedgerReach.Read(placedLedger.Position, home));
        Assert.True(!brokenEdges.Any(e => e.From == outerAt || e.From == chestAt || e.To == innerAt),
            "Disconnected chests and relays must stop contributing particle routes.");
        inner = PlaceOnce(relayTemplate, At(-7));
        Assert.True(!inner.IsNone);
        await Delay();
        var reconnected = Send(LedgerAction.Read);
        Assert.True(reconnected.Relays == 2 && reconnected.Bindings[^1] == (disconnected.Bindings[^1] with { Present = true }),
            "Reconnecting the relay path must restore the existing binding.");
        var unbound = await policy.ChangeBindings(player.Entity, Request(LedgerAction.Unbind, binding: link), StockSnapshot.MaxBytes);
        Assert.True(unbound.Status == StockStatus.Unbound && unbound.Refund == PageRefund.Returned);
        await Delay();
        unbound = await policy.ChangeBindings(player.Entity, Request(LedgerAction.Unbind, binding: directLink), StockSnapshot.MaxBytes);
        Assert.True(unbound.Status == StockStatus.Unbound && unbound.Refund == PageRefund.Returned && unbound.Pages.Carried == 2);
        Assert.True(Spawn.Destroy(inner));
        Assert.True(Spawn.Destroy(outer));
        Assert.True(Spawn.Destroy(distant));
    }

    [KilnTest(TimeoutSeconds = 30)]
    public async Task CheckedHostPreservesSlotWitness(TestContext test)
    {
        Assert.True(CheckedTransfers.Available, "This test host must run Kiln 0.2.0-dev.31.30 or newer.");
        var at = await FindBase(test);
        EntityId a = default, b = default;
        try
        {
            a = PlaceOnce(Ordinary, Offset(at, -3));
            b = PlaceOnce(Ordinary, Offset(at, -5));
            await test.Until(() => Items.Read(a) is { Initialized: true } && Items.Read(b) is { Initialized: true },
                TimeSpan.FromSeconds(5), "the two test inventories");
            Assert.True((await Items.Give(a, Wood, 13)).Succeeded);
            var source = Items.Read(a)!.Slots.First(s => s.Item == Wood);
            var destination = Items.Read(b)!.Slots.First(s => s.IsEmpty);
            var first = CheckedTransfers.Move(a, source, b, 3, destination);
            var replay = CheckedTransfers.Move(a, source, b, 3, destination);
            var results = await Task.WhenAll(first, replay);
            Assert.True(results.Sum(r => r.Done) == 3, $"Expected exactly one accepted move, got {results[0]} and {results[1]}.");
            Assert.True(Items.Read(a)!.Slots.Single(s => s.Slot == source.Slot).Count == source.Count - 3);
            Assert.True(Items.Read(b)!.Slots.Single(s => s.Slot == destination.Slot).Count == 3);
        }
        finally
        {
            if (!a.IsNone) Spawn.Destroy(a);
            if (!b.IsNone) Spawn.Destroy(b);
        }
    }

    private const string PagesKey = "lab.pages";
    private sealed record PageFixture(Guid Template, WorldPosition At, Guid Paid, Guid Free);

    // Real game inventories on both sides: a stand-in character (the player template) pays and is paid back,
    // and the pages live in the placed ledger's own slot.
    [KilnTest(TimeoutSeconds = 120)]
    public async Task PagesMoveIntoTheLedgerAndBack(TestContext test)
    {
        try
        {
            if (WorldData.TryGet<PageFixture>(PagesKey, out _)) Assert.Skip("This world already has a finished page fixture.");
            var page = LedgerCirculation.PageItem();
            Assert.True(page is not null, "The Ledger Page item is not in the item registry.");
            test.Log.Info($"pages: item {page!.Id} '{page.Name}' max stack {page.MaxStack}, base Material_T4_Paper max stack {Items.Lookup("Material_T4_Paper")?.MaxStack}");
            var template = GetTemplate();
            var at = await FindBase(test);
            WorldPosition Row(int x) => new(at.X + x, at.Y, at.Z - 4);
            var ledger = PlaceOnce(template, Row(3));
            var chests = new[] { PlaceOnce(Ordinary, Row(5)), PlaceOnce(Ordinary, Row(7)), PlaceOnce(Ordinary, Row(-1)) };
            var free = PlaceOnce(Ordinary, Row(1));
            await test.Until(() => chests.Append(ledger).Append(free).All(id => !id.IsNone && Items.Read(id) is { Initialized: true }),
                TimeSpan.FromSeconds(10), "the page fixture's containers");
            var setup = Items.Read(ledger)!;
            test.Log.Info($"pages: ledger inventory flags 0x{setup.SetupFlags:x2} generic {setup.GenericSlots} available {setup.AvailableSlots} slots {setup.Slots.Count}: " +
                string.Join(", ", setup.Slots.Select(slot => $"{slot.Slot.Index}:{slot.Category}:{slot.Item.Value}x{slot.Count}")));
            Assert.True((setup.SetupFlags & 0x08) != 0,
                "The ledger must keep IndestructibleWhileNotEmpty, so the game refuses to pick it up while it holds pages.");
            var ledgerInfo = Spawn.Inspect(ledger)!;
            // A binding made like 0.5.0 (no page) and an item kept from before 0.4 in the ledger's slot.
            Assert.True(LedgerCirculation.Bind(ledgerInfo, Spawn.Inspect(free)!) == StockStatus.Bound);
            Assert.True((await Items.Give(ledger, Wood, 3)).Succeeded);

            var guest = await Spawn.Entity("1_Player", Row(2), options: new() { Flags = SpawnFlags.Transient });
            Assert.True(!guest.IsNone, "The stand-in character could not be spawned");
            try
            {
                await test.Until(() => new LedgerCirculation.PagePayer(guest, page).Backpack() is { Length: > 0 },
                    TimeSpan.FromSeconds(10), "the stand-in's backpack");
                var payer = new LedgerCirculation.PagePayer(guest, page);
                int Carried() => LedgerPages.Carried(payer.Backpack()!, page.Id);
                LedgerPages.Custody Custody() => LedgerCirculation.ReadCustody(ledger, page,
                    LedgerCirculation.ReadBindings(Spawn.Inspect(ledger)!))!.Value;
                int Paid() => LedgerPages.PaidCount(LedgerCirculation.ReadBindings(Spawn.Inspect(ledger)!));
                EntityInfo[] Chests() => chests.Select(id => Spawn.Inspect(id)!).ToArray();
                Assert.True((await Items.Give(guest, page.Id, 2)).Succeeded);
                Assert.True(Carried() == 2, $"The stand-in carries {Carried()} pages.");

                // The legacy wood blocks the page slot: nothing moves until it is taken back.
                var blocked = await LedgerCirculation.LabBind(guest, page, Spawn.Inspect(ledger)!, Chests());
                Assert.True(blocked.Status == StockStatus.PageSlot && Carried() == 2 && Custody().Held == 0,
                    $"A blocked page slot gave {blocked.Status}, {Carried()} carried, {Custody().Held} held.");
                var back = await LedgerCirculation.LabTakeBack(guest, page, Spawn.Inspect(ledger)!);
                Assert.True(back.Status == StockStatus.Moved && back.Moved == 3 && Custody().Stored == 0 &&
                    payer.Backpack()!.Where(s => s.Item == Wood).Sum(s => s.Count) == 3, $"Take back gave {back.Status}, moved {back.Moved}.");

                // Two pages for three chests: the first two in the given order are bound, the third is skipped.
                var bound = await LedgerCirculation.LabBind(guest, page, Spawn.Inspect(ledger)!, Chests());
                Assert.True(bound.Status == StockStatus.Ready && bound.Bound == 2 && bound.Skipped == 1,
                    $"Bind gave {bound.Status}, bound {bound.Bound}, skipped {bound.Skipped}.");
                Assert.True(Carried() == 0 && Custody().Held == 2 && Paid() == 2, $"After binding: {Carried()} carried, {Custody().Held} held, {Paid()} paid.");
                // ReadBindings hands out the live saved list: keep a copy of what it held now.
                var links = LedgerCirculation.ReadBindings(Spawn.Inspect(ledger)!)!.Chests.ToList();
                var marks = chests.Select(id => EntityData.TryGet<LedgerCirculation.ChestMark>(id, LedgerCirculation.ChestKey, out var m) ? m.Id : Guid.Empty).ToArray();
                Assert.True(links.Count == 3 && links[1].Id == marks[0] && links[2].Id == marks[1] && marks[2] == Guid.Empty &&
                    !links[0].Paid && links[1].Paid && links[2].Paid, "The bound chests must follow the given order.");
                var none = await LedgerCirculation.LabBind(guest, page, Spawn.Inspect(ledger)!, Chests());
                Assert.True(none.Status == StockStatus.NoPages && none.Skipped == 1 && Custody().Held == 2, $"Without pages: {none.Status}.");

                // The 0.5.0 binding unbinds for free and never mints a page.
                var freed = await LedgerCirculation.LabUnbind(guest, page, Spawn.Inspect(ledger)!, links[0].Id);
                Assert.True(freed.Refund == PageRefund.Free && Carried() == 0 && Custody().Held == 2, $"Free unbind gave {freed.Refund}.");

                // A full backpack refuses the unbind and changes nothing.
                int filled = 0;
                while (filled < 64 && (await Items.Give(guest, Wood, 100000)).Done > 0) filled++;
                Assert.True(!LedgerPages.HasRoom(payer.Backpack()!, page.Id, page.MaxStack), "The stand-in's backpack did not fill.");
                var refused = await LedgerCirculation.LabUnbind(guest, page, Spawn.Inspect(ledger)!, links[1].Id);
                Assert.True(refused.Status == StockStatus.PageRoom && Paid() == 2 && Custody().Held == 2 && Carried() == 0,
                    $"A full backpack gave {refused.Status}, {Paid()} paid, {Custody().Held} held.");
                var woodSlot = payer.Backpack()!.First(s => s.Item == Wood);
                Assert.True((await Items.TakeSlot(guest, woodSlot)).Succeeded);

                var returned = await LedgerCirculation.LabUnbind(guest, page, Spawn.Inspect(ledger)!, links[1].Id);
                Assert.True(returned.Refund == PageRefund.Returned && Carried() == 1 && Custody().Held == 1 && Paid() == 1,
                    $"Unbind gave {returned.Refund}: {Carried()} carried, {Custody().Held} held, {Paid()} paid.");
                var replay = await LedgerCirculation.LabUnbind(guest, page, Spawn.Inspect(ledger)!, links[1].Id);
                Assert.True(replay.Status == StockStatus.Ready && Carried() == 1 && Custody().Held == 1, "A repeated unbind must not return another page.");

                // An interruption between a page's move and its binding leaves a spare page: it pays for the next
                // binding, or Take back returns it. Nothing else may come out of the ledger.
                Assert.True((await Items.Give(ledger, page.Id, 1)).Succeeded);
                Assert.True(Custody().Spare == 1);
                Assert.True((await Items.TakeSlot(guest, payer.Backpack()!.First(s => LedgerPages.IsPage(s, page.Id)))).Succeeded);
                var spent = await LedgerCirculation.LabBind(guest, page, Spawn.Inspect(ledger)!, Chests());
                Assert.True(spent.Bound == 1 && Custody().Held == 2 && Paid() == 2 && Carried() == 0, $"A spare page bound {spent.Bound}.");
                Assert.True((await Items.Give(ledger, page.Id, 1)).Succeeded);
                var spareBack = await LedgerCirculation.LabTakeBack(guest, page, Spawn.Inspect(ledger)!);
                Assert.True(spareBack.Moved == 1 && Carried() == 1 && Custody().Held == 2 && Custody().Spare == 0,
                    $"Take back moved {spareBack.Moved}; {Custody().Held} held.");
                var nothing = await LedgerCirculation.LabTakeBack(guest, page, Spawn.Inspect(ledger)!);
                Assert.True(nothing.Status == StockStatus.NoMove && Custody().Held == 2, "Paid pages must stay in the ledger.");

                links = LedgerCirculation.ReadBindings(Spawn.Inspect(ledger)!)!.Chests.ToList();
                WorldData.Set(PagesKey, new PageFixture(template, Spawn.Inspect(ledger)!.Position, links.First(l => l.Paid).Id, Guid.Empty));
                var saved = await Saves.Request();
                Assert.True(saved.Success, saved.Error);
                test.Log.Info($"pages: saved with {Custody().Held} pages held for {Paid()} paid bindings.");
            }
            finally
            {
                if (!Spawn.Destroy(guest)) test.Log.Warn("The stand-in character had already gone.");
            }
        }
        catch (KilnUnavailableException e) { throw new InvalidOperationException(e.Message, e); }
    }

    [KilnTest(TimeoutSeconds = 60)]
    public async Task PagesAndPaidBindingsSurviveRestart(TestContext test)
    {
        try
        {
            if (!WorldData.TryGet<PageFixture>(PagesKey, out var fixture)) Assert.Skip("Run PagesMoveIntoTheLedgerAndBack and restart the lab first.");
            var saved = fixture!;
            var page = LedgerCirculation.PageItem()!;
            EntityId ledger = default;
            await test.Until(() =>
            {
                ledger = Spawn.Find(saved.Template, saved.At, 0.5, 2).SingleOrDefault();
                return !ledger.IsNone && Items.Read(ledger) is { Initialized: true };
            }, TimeSpan.FromSeconds(15), "the saved page ledger");
            var bindings = LedgerCirculation.ReadBindings(Spawn.Inspect(ledger)!);
            var custody = LedgerCirculation.ReadCustody(ledger, page, bindings)!.Value;
            Assert.True(bindings is { Chests.Count: 2 } && bindings.Chests.All(link => link.Paid) &&
                bindings.Chests.Any(link => link.Id == saved.Paid) && custody.Held == 2 && custody.Spare == 0,
                $"After restart: {bindings?.Chests.Count} bindings, {LedgerPages.PaidCount(bindings)} paid, {custody.Held} pages held.");
        }
        catch (KilnUnavailableException e) { throw new InvalidOperationException(e.Message, e); }
    }

    // The upgrade from 0.5.0: run PlaceBindAndSave with the 0.5.0 lab build, then this with this build. Its bindings were
    // saved without a Paid field: they read as free, unbinding one returns no page, and the wood that fixture put in the
    // ledger's own slot comes back with Take back. The binding is put back (free) so a later pass finds the fixture.
    [KilnTest(TimeoutSeconds = 90)]
    public async Task BindingsFromBeforePagesStayFree(TestContext test)
    {
        try
        {
            if (!WorldData.TryGet<Fixture>(FixtureKey, out var fixture)) Assert.Skip("Run PlaceBindAndSave and restart the lab first.");
            var saved = fixture!;
            var page = LedgerCirculation.PageItem();
            Assert.True(page is not null, "The Ledger Page item is not in the item registry.");
            EntityId ledger = default;
            await test.Until(() =>
            {
                ledger = Spawn.Find(saved.Template, saved.At, 0.5, 2).SingleOrDefault();
                return !ledger.IsNone && Items.Read(ledger) is { Initialized: true } &&
                    LedgerCirculation.ReadBindings(Spawn.Inspect(ledger)!) is { Chests.Count: 2 };
            }, TimeSpan.FromSeconds(15), "the saved ledger with two bindings");
            LedgerCirculation.LedgerBindings Bindings() => LedgerCirculation.ReadBindings(Spawn.Inspect(ledger)!)!;
            LedgerPages.Custody Custody() => LedgerCirculation.ReadCustody(ledger, page!, Bindings())!.Value;
            var links = Bindings().Chests.ToList();
            Assert.True(links.All(link => !link.Paid) && LedgerPages.PaidCount(Bindings()) == 0,
                "Bindings saved before Ledger Pages must read as free.");
            var before = Custody();
            test.Log.Info($"upgrade: {links.Count} free bindings, ledger holds {before.Held} pages and {before.Stored} other stacks");
            Assert.True(before.Held == 0 && before.Spare == 0, $"The ledger holds {before.Held} pages before any were made.");

            var chest = EntityData.Entities.FirstOrDefault(entity =>
                EntityData.TryGet<LedgerCirculation.ChestMark>(entity, LedgerCirculation.ChestKey, out var mark) && mark.Id == links[0].Id);
            Assert.True(!chest.IsNone, "The first bound chest is missing.");
            var guest = await Spawn.Entity("1_Player", new WorldPosition(saved.At.X - 1, saved.At.Y, saved.At.Z - 1),
                options: new() { Flags = SpawnFlags.Transient });
            Assert.True(!guest.IsNone, "The stand-in character could not be spawned");
            try
            {
                var payer = new LedgerCirculation.PagePayer(guest, page!);
                await test.Until(() => payer.Backpack() is { Length: > 0 }, TimeSpan.FromSeconds(10), "the stand-in's backpack");
                int Carried() => LedgerPages.Carried(payer.Backpack()!, page!.Id);

                var freed = await LedgerCirculation.LabUnbind(guest, page!, Spawn.Inspect(ledger)!, links[0].Id);
                Assert.True(freed.Status == StockStatus.Unbound && freed.Refund == PageRefund.Free && Carried() == 0 &&
                    Custody().Held == 0 && Bindings().Chests.Count == 1,
                    $"Unbinding a 0.5.0 binding gave {freed.Status}/{freed.Refund}, {Carried()} carried, {Custody().Held} held.");
                Assert.True(LedgerCirculation.Bind(Spawn.Inspect(ledger)!, Spawn.Inspect(chest)!) == StockStatus.Bound &&
                    Bindings().Chests.Count == 2 && Bindings().Chests.All(link => !link.Paid), "The fixture binding could not be restored.");

                if (before.Stored > 0)
                {
                    long WoodCarried() => payer.Backpack()!.Where(slot => slot.Item == Wood).Sum(slot => (long)slot.Count);
                    var back = await LedgerCirculation.LabTakeBack(guest, page!, Spawn.Inspect(ledger)!);
                    Assert.True(back.Status == StockStatus.Moved && back.Moved > 0 && Custody().Stored == 0 && WoodCarried() == back.Moved &&
                        Carried() == 0, $"Take back of the old ledger items gave {back.Status}, moved {back.Moved}, {Custody().Stored} left.");
                }
            }
            finally
            {
                if (!Spawn.Destroy(guest)) test.Log.Warn("The stand-in character had already gone.");
            }
        }
        catch (KilnUnavailableException e) { throw new InvalidOperationException(e.Message, e); }
    }

    // 0.6.0: a picked-up chest reads as missing (one beyond reach does not), the host's chest reach applies, unbind all
    // waits for backpack room and then returns every paid page, and tools show as the game shows them. A fresh fixture
    // each run, removed at the end.
    [KilnTest(TimeoutSeconds = 120)]
    public async Task UnbindAllReturnsPagesAndMissingChestsReadMissing(TestContext test)
    {
        var placed = new List<EntityId>();
        EntityId guest = default;
        var rules = LedgerRules.Settings;
        try
        {
            ItemId Id(string name) => Items.Lookup(name) is { } info && info.Name == name ? info.Id : default;
            var hammer = Id(LedgerItemFaces.Hammer);
            Assert.True(!hammer.IsNone && LedgerItemFaces.Shown(Id("Blueprint_Terrain_05m")) == hammer,
                $"Blueprint_Terrain_05m shows as {LedgerItemFaces.Shown(Id("Blueprint_Terrain_05m"))}, not the hammer {hammer}.");
            Assert.True(LedgerItemFaces.Shown(Id("Building_Decay_Shape_Big")) == Id(LedgerItemFaces.DecayTool),
                "Building_Decay_Shape_Big must show as the Decay Tool.");
            Assert.True(LedgerItemFaces.Shown(hammer) == hammer && LedgerItemFaces.Shown(Wood) == Wood, "Tools and wood show as themselves.");
            test.Log.Info($"faces: flags of Blueprint_Terrain_05m 0x{Items.Get(Id("Blueprint_Terrain_05m"))!.Flags:x}, " +
                $"Building_Decay_Shape_Big 0x{Items.Get(Id("Building_Decay_Shape_Big"))!.Flags:x}, hammer 0x{Items.Get(hammer)!.Flags:x}");

            var page = LedgerCirculation.PageItem();
            Assert.True(page is not null, "The Ledger Page item is not in the item registry.");
            var at = await FindBase(test);
            WorldPosition Row(int x) => new(at.X + x, at.Y, at.Z - 8);
            var ledger = Build.PlaceProp(GetTemplate(), Row(0), options: InBase);
            var near = Build.PlaceProp(Ordinary, Row(2), options: InBase);
            var far = Build.PlaceProp(Ordinary, Row(-4), options: InBase);
            var gone = Build.PlaceProp(Ordinary, Row(-2), options: InBase);
            placed.AddRange([ledger, near, far, gone]);
            await test.Until(() => placed.All(id => !id.IsNone && Items.Read(id) is { Initialized: true }), TimeSpan.FromSeconds(10),
                "the unbind-all fixture's containers");
            guest = await Spawn.Entity("1_Player", Row(1), options: new() { Flags = SpawnFlags.Transient });
            Assert.True(!guest.IsNone, "The stand-in character could not be spawned");
            var payer = new LedgerCirculation.PagePayer(guest, page!);
            await test.Until(() => payer.Backpack() is { Length: > 0 }, TimeSpan.FromSeconds(10), "the stand-in's backpack");
            int Carried() => LedgerPages.Carried(payer.Backpack()!, page!.Id);
            LedgerCirculation.LedgerBindings? Bindings() => LedgerCirculation.ReadBindings(Spawn.Inspect(ledger)!);
            int Held() => LedgerCirculation.ReadCustody(ledger, page!, Bindings())!.Value.Held;
            Assert.True((await Items.Give(guest, page!.Id, 3)).Succeeded);
            var bound = await LedgerCirculation.LabBind(guest, page, Spawn.Inspect(ledger)!,
                new[] { near, far, gone }.Select(id => Spawn.Inspect(id)!));
            Assert.True(bound.Bound == 3 && Carried() == 0 && Held() == 3, $"Bind gave {bound.Status}, bound {bound.Bound}.");

            // The chest at 4 m is beyond a 3 m reach (but there); the picked-up one is missing.
            Assert.True(Spawn.Destroy(gone), "The chest to pick up could not be removed.");
            await test.Until(() => Spawn.Inspect(gone) is null, TimeSpan.FromSeconds(5), "the removed chest to go");
            LedgerRules.Settings = new() { ChestReach = 3 };
            var home = Bases.Of(ledger)!;
            var reading = LedgerCirculation.Snapshot(1, StockSnapshot.MaxBytes, home.Id, Bindings(), true,
                reach: LedgerReach.Read(Spawn.Inspect(ledger)!.Position, home));
            var rows = Bindings()!.Chests.Select(link => reading.Bindings.Single(row => row.Id == link.Id)).ToArray();
            test.Log.Info("missing: " + string.Join(", ", rows.Select(row => $"present {row.Present} missing {row.Missing}")));
            Assert.True(reading.Reach == 3 && rows[0] is { Present: true, Missing: false } && rows[1] is { Present: false, Missing: false } &&
                rows[2] is { Present: false, Missing: true }, "Expected: near in reach, far out of reach, the removed chest missing.");
            LedgerRules.Settings = rules;

            // No room for three pages: refused, nothing changes. Then all three return.
            int filled = 0;
            while (filled < 64 && (await Items.Give(guest, Wood, 100000)).Done > 0) filled++;
            var refused = await LedgerCirculation.LabUnbindAll(guest, page, Spawn.Inspect(ledger)!);
            Assert.True(refused.Status == StockStatus.PageRoom && refused.Skipped == 3 && Bindings()!.Chests.Count == 3 && Held() == 3,
                $"A full backpack gave {refused.Status}, needs {refused.Skipped}, {Bindings()!.Chests.Count} bindings, {Held()} held.");
            foreach (var wood in payer.Backpack()!.Where(slot => slot.Item == Wood).Take(2).ToArray())
                Assert.True((await Items.TakeSlot(guest, wood)).Succeeded);
            var all = await LedgerCirculation.LabUnbindAll(guest, page, Spawn.Inspect(ledger)!);
            Assert.True(all.Status == StockStatus.UnboundAll && all.Bound == 3 && all.Moved == 3 && all.Skipped == 0 &&
                Carried() == 3 && Held() == 0 && Bindings() is { Chests.Count: 0 },
                $"Unbind all gave {all.Status}: {all.Bound} chests, {all.Moved} returned, {all.Skipped} kept; {Carried()} carried, {Held()} held.");
            var again = await LedgerCirculation.LabUnbindAll(guest, page, Spawn.Inspect(ledger)!);
            Assert.True(again.Status == StockStatus.UnboundAll && again.Bound == 0 && Carried() == 3, "A repeated unbind all returns nothing.");
        }
        catch (KilnUnavailableException e) { throw new InvalidOperationException(e.Message, e); }
        finally
        {
            LedgerRules.Settings = rules;
            if (!guest.IsNone) Spawn.Destroy(guest);
            foreach (var id in placed)
                if (!id.IsNone && Spawn.Inspect(id) is not null) Spawn.Destroy(id);
        }
    }

    private static async Task<bool> NativeInteraction(TestContext test, EntityId guest, EntityId chest)
    {
        const string component = "InteractionOfferRuntime";
        const int offerId = 0x28;
        const int active = 0x2d;
        var result = (InteractionResultEvent?)null;
        using var observer = Events.On<InteractionResultEvent>(e =>
        {
            if (e.Host == chest && e.Guest == guest) result = e;
        });
        var offer = World.ReadBytes(chest, component);
        Assert.True(offer is { Length: 56 }, "Container is missing its native chest interaction");
        if (offer![active] == 0)
        {
            // In an empty dedicated world no connected client activates nearby offers.
            Assert.True(World.WriteRaw(chest, component, active, (byte)1));
            await test.Ticks();
            offer = World.ReadBytes(chest, component)!;
        }
        Gameplay.Inject.Interact(guest, chest, BitConverter.ToUInt32(offer, offerId));
        await test.Until(() => result is not null, TimeSpan.FromSeconds(5), "the native interaction result");
        return result!.Accepted;
    }

    private static EntityId PlaceOnce(Guid template, WorldPosition at)
    {
        try
        {
            var present = Spawn.Find(template, at, 0.3, 2).SingleOrDefault();
            return present.IsNone ? Build.PlaceProp(template, at, options: InBase) : present;
        }
        catch (KilnUnavailableException e) { throw new InvalidOperationException(e.Message, e); }
    }

    private static void CheckStock(EntityId ledger, int expected)
    {
        try
        {
            var home = Bases.Of(ledger)!;
            var bindings = LedgerCirculation.ReadBindings(Spawn.Inspect(ledger)!);
            var snapshot = LedgerCirculation.Snapshot(1, StockSnapshot.MaxBytes, home.Id, bindings, true);
            Assert.True(snapshot.Status == StockStatus.Ready);
            Assert.True(snapshot.Bindings.Length == 2 && snapshot.Bindings.All(link => link.Present));
            Assert.True(snapshot.Rows.Single(row => row.Item == Wood).Count == expected, "Combined stock must contain only bound chests");
        }
        catch (KilnUnavailableException e) { throw new InvalidOperationException(e.Message, e); }
    }

    private static Guid GetTemplate() => Content.Templates.Get(LedgerCirculation.LedgerTemplate)?.Guid
        ?? throw new InvalidOperationException("Ledger block did not register.");

    private static readonly BuildOptions InBase = new() { Flags = BuildFlags.InBases };
    private static WorldPosition Offset(WorldPosition center, int x) => new(center.X + x, center.Y, center.Z + 3);

    private static async Task<WorldPosition> FindBase(TestContext test)
    {
        try
        {
            if (Build.Bases.FirstOrDefault(home => !home.Abandoned) is { } active && World.Position(active.Altar) is { } existing)
                return existing;

            const int x = 3800, z = 1434;
            var box = Build.BoxBetween(new WorldPosition(x, 700, z), new WorldPosition(x, 1100, z));
            var cells = await Build.ReadAsync(box);
            for (var y = box.SizeY - 1; y >= 0; y--)
            {
                var cell = cells[box.Index(0, y, 0)];
                if (cell.Fill == 0 || cell.Material is 0 or >= 128) continue;
                var at = new WorldPosition(x, Build.CornerOf(new CellPos(box.X, box.Y + y, box.Z)).Y + cell.Fill / 510.0 + 0.05, z);
                var altar = Build.PlaceProp(Altar, at, options: new() { Flags = BuildFlags.AllowAltars | BuildFlags.InBases });
                Assert.True(!altar.IsNone, "The lab Flame Altar could not be placed");
                await test.Until(() => Bases.Of(altar) is not null, TimeSpan.FromSeconds(10), "the lab altar to establish a base");
                return at;
            }
            throw new InvalidOperationException("No ground at the lab fixture position.");
        }
        catch (KilnUnavailableException e) { throw new InvalidOperationException(e.Message, e); }
    }
}
#endif
