using Kiln;

namespace KilnStorageTerminal;

internal sealed partial class LedgerCirculation
{
    internal sealed record ChestPage(ChestBinding Binding, EntityId Owner, IReadOnlyList<InventorySlot> Slots);
    internal sealed record ChestSlot(ChestPage Chest, InventorySlot Slot, int Room, long ChestRoom, bool HasItem);

    // SlotSelection identifies the two action-bar pages, which also report category Generic. Every backpack slot stays, in
    // page order (the game's rows), equipped ones too (0.8.1: an eternal spell chosen as ammunition is equipped in its slot);
    // the reader's view shows those where they are and the moves refuse them (Movable, WithdrawTarget).
    [RequiresCapability("kiln.items")]
    private static InventorySlot[]? BackpackSlots(EntityId owner)
    {
        if (Items.Read(owner) is not { Initialized: true, IsPlayer: true } inventory ||
            GameTypes.Find("keen::ecs::SlotSelection")?.Resolved.Field("actionbarEntityIds") is not { } field ||
            field.Type.Size != 8 || World.ReadBytes(owner, "SlotSelection") is not { } bytes ||
            field.Offset < 0 || field.Offset > bytes.Length - 8) return null;
        uint firstBar = BitConverter.ToUInt32(bytes, field.Offset);
        uint secondBar = BitConverter.ToUInt32(bytes, field.Offset + 4);
        return inventory.Slots.Where(slot => slot.Category == InventoryCategory.Generic &&
            slot.Slot.Inventory.Value != firstBar && slot.Slot.Inventory.Value != secondBar).ToArray();
    }

    internal BackpackSnapshot[] Backpack(EntityId sender, Guid token, StockSnapshot stock, int byteLimit)
    {
        BackpackSnapshot[] empty = [BackpackSnapshot.Empty(stock.Number)];
        if (!StockSnapshot.HasRows(stock.Status) && stock.Status != StockStatus.TooLarge) return empty;
        try
        {
            if (!_visits.TryGetValue(sender, out var visit) || visit.Token != token ||
                ValidateReader(sender, visit, out _, out _, out _) != StockStatus.Ready ||
                BackpackSlots(sender) is not { } slots) return empty;
            var rows = slots.Select(slot => BackpackRow.Of(slot, LedgerItemFaces.Shown, ItemLook.Catalog)).ToArray();
            var response = new BackpackSnapshot(stock.Number, CheckedTransfers.Available, rows);
            return response.Split(byteLimit);
        }
        catch (KilnUnavailableException) { return empty; }
    }

    private StockStatus ValidateReader(EntityId sender, Visit visit, out EntityInfo ledger, out BaseInfo home, out bool canBind)
    {
        ledger = null!;
        home = null!;
        canBind = false;
        if (!sender.IsPlayer || !ReferenceEquals(_visits.GetValueOrDefault(sender), visit) || !visit.AtLedger)
            return StockStatus.OpenLedger;
        if (!Players.Available || !Items.Available || !EntityData.Available || !World.Available || !Spawn.Available ||
            !Bases.Available || !Saves.WorldDataReady) return StockStatus.Unavailable;
        if (Players.Find(sender) is not { InGame: true, PermissionsKnown: true } player ||
            player.Handle != visit.PlayerHandle || !player.Can(PlayerPermissions.AccessInventories)) return StockStatus.AccessDenied;
        if (Inspect(visit.Ledger) is not { } current || !Near(sender, current.Position) ||
            !EntityData.IsPersistent(current.Entity)) return StockStatus.OpenLedger;
        if (Bases.Of(current.Entity) is not { } here || Bases.Of(sender)?.Id != here.Id) return StockStatus.OutsideBase;
        ledger = current;
        home = here;
        canBind = player.Can(PlayerPermissions.EditBase);
        return StockStatus.Ready;
    }

    private static bool IsEndpoint(EntityId entity, ChestBinding link, ChestMark mark, BaseId home, LedgerReach reach) =>
        mark.Id == link.Id && Spawn.Inspect(entity) is { Template: { } template } info &&
        template == link.Template && IsStorageChest(template) && SamePlacement(mark.SpawnTime, mark.Position, info) &&
        EntityData.IsPersistent(entity) && reach.Covers(info.Position) && Bases.Of(entity)?.Id == home;

    private static List<ChestPage> ReadChests(LedgerBindings? bindings, BaseId home, LedgerReach reach)
    {
        if (bindings is not { Chests.Count: > 0 }) return [];
        var chests = new Dictionary<Guid, ChestPage>();
        var remaining = bindings.Chests.ToDictionary(link => link.Id);
        foreach (var entity in EntityData.Entities)
        {
            if (!EntityData.TryGet<ChestMark>(entity, ChestKey, out var mark) ||
                !remaining.TryGetValue(mark.Id, out var link) || !IsEndpoint(entity, link, mark, home, reach) ||
                Items.Read(entity) is not { Initialized: true, IsPlayer: false, IsNpc: false } inventory) continue;
            remaining.Remove(mark.Id);
            chests.Add(link.Id, new(link, entity, inventory.Slots.Where(slot => slot.Category == InventoryCategory.Generic).ToArray()));
            if (remaining.Count == 0) break;
        }
        // EntityData enumerates in world order. Quick moves use the ledger's binding order.
        return bindings.Chests.Select(link => chests.GetValueOrDefault(link.Id)).OfType<ChestPage>().ToList();
    }

    private static bool Movable(InventorySlot slot) => !slot.IsEmpty && !slot.IsEquipped &&
        (!slot.IsGear && slot.ItemEntity.IsNone || !slot.ItemEntity.IsNone && slot.Ref.Entity.HasSerial);

    internal static int Room(InventorySlot slot, ItemId item, int stackSize)
    {
        if (slot.IsEmpty) return stackSize;
        return slot.Item == item && !slot.IsGear && slot.ItemEntity.IsNone ? Math.Max(0, stackSize - slot.Count) : 0;
    }

    internal static List<ChestSlot> Route(LedgerItemRequest req, List<ChestPage> chests, int stackSize)
    {
        var slots = new List<ChestSlot>();
        if (req.Action == LedgerItemAction.DepositToEmpty)
        {
            foreach (var chest in chests)
                foreach (var slot in chest.Slots)
                    if (slot.IsEmpty) slots.Add(new(chest, slot, stackSize, 0, false));
            return slots;
        }
        foreach (var chest in chests)
        {
            var hasItem = chest.Slots.Any(s => !s.IsEmpty && s.Item == req.Item);
            var chestRoom = chest.Slots.LongCount(s => s.IsEmpty) * stackSize;
            foreach (var slot in chest.Slots)
            {
                var room = Room(slot, req.Item, stackSize);
                if (req.Action == LedgerItemAction.Deposit ? room > 0 : slot.Item == req.Item && Movable(slot))
                    slots.Add(new(chest, slot, room, chestRoom, hasItem));
            }
        }
        if (req.Action == LedgerItemAction.Withdraw)
            return slots.OrderBy(s => s.Slot.Count).ThenBy(s => s.Chest.Binding.Id).ThenBy(s => s.Slot.Slot.Value).ToList();

        return slots;
    }

    // Best fit means the least spare capacity if all remaining items fit, otherwise the most
    // available room. Rank again after each actual move so a partial changes the next choice.
    internal static ChestSlot NextDeposit(List<ChestSlot> candidates, int first, int remaining)
    {
        static (bool Empty, bool NewType, bool Insufficient, long Difference, Guid Chest, ulong Slot) Rank(ChestSlot s, int n)
        {
            long capacity = s.Slot.IsEmpty ? s.ChestRoom : s.Room;
            return (s.Slot.IsEmpty, !s.HasItem, capacity < n, Math.Abs(capacity - n), s.Chest.Binding.Id, s.Slot.Slot.Value);
        }
        int best = first;
        var bestRank = Rank(candidates[best], remaining);
        for (int i = first + 1; i < candidates.Count; i++)
        {
            var rank = Rank(candidates[i], remaining);
            if (rank.CompareTo(bestRank) >= 0) continue;
            best = i;
            bestRank = rank;
        }
        (candidates[first], candidates[best]) = (candidates[best], candidates[first]);
        return candidates[first];
    }

    private static bool SameStack(InventorySlot current, InventorySlot expected) =>
        current.Slot == expected.Slot && current.Item == expected.Item && current.Count == expected.Count &&
        current.ItemEntity == expected.ItemEntity && current.Ref == expected.Ref;

    internal static bool DepositWitness(LedgerItemRequest req, InventorySlot slot, int moved) =>
        Movable(slot) && slot.Item == req.Item && slot.Count == req.SeenCount - moved &&
        slot.ItemEntity == req.ItemEntity && slot.Ref.Entity.Serial == req.Stamp;

    // An empty target is any IsEmpty slot, one the game left an old item id in at count 0 too (Kiln's checked move witnesses
    // it as empty, as the game counts it).
    internal static bool WithdrawTarget(LedgerItemRequest req, InventorySlot slot, int moved) =>
        slot.Count == (long)req.SeenCount + moved &&
        (slot.IsEmpty || slot.Item == req.Item && !slot.IsGear && slot.ItemEntity.IsNone && !slot.IsEquipped);

    // One stack of one bound chest to the backpack (0.8.1): the slot the reader saw, if it still holds that item; one item
    // or, for Quantity 0, the whole stack as it is now. The game puts it where it fits, as a withdrawal without a slot.
    // Answers the items moved and, when none moved, why.
    private static async Task<(int Moved, StockStatus Outcome)> TakeFromChest(EntityId sender, LedgerItemRequest req,
        LedgerBindings? bindings, BaseId home, LedgerReach reach)
    {
        if (bindings?.Chests.FirstOrDefault(link => link.Id == req.Binding) is not { } binding ||
            ReadChests(new(bindings.SpawnTime, [binding], bindings.Position), home, reach) is not [var chest])
            return (0, StockStatus.OpenOrdinaryChest);
        if (chest.Slots.FirstOrDefault(slot => slot.Slot == req.ChestSlot) is not { } slot || slot.Item != req.Item ||
            !Movable(slot))
            return (0, StockStatus.MoveRefused);
        int amount = req.Quantity == 0 ? slot.Count : Math.Min(req.Quantity, slot.Count);
        var result = await CheckedTransfers.Move(chest.Owner, slot, sender, amount);
        if (result.Succeeded && result.Done > 0) return (result.Done, StockStatus.Moved);
        return (result.Done, result.Status switch
        {
            ItemsStatus.NoRoom => StockStatus.NoMove,
            ItemsStatus.Unavailable or ItemsStatus.Dropped => StockStatus.Unavailable,
            _ when result.Done > 0 => StockStatus.Moved,
            _ => StockStatus.MoveRefused
        });
    }

    internal async Task<StockSnapshot> TransferItem(EntityId sender, LedgerItemRequest req, int byteLimit)
    {
        int moved = 0;
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(req.Number, status) with { Moved = moved };
        if (!req.Valid || !sender.IsPlayer) return Notice(StockStatus.AccessDenied);
        if (!_visits.TryGetValue(sender, out var visit) || visit.Token != req.Visit || visit.Ledger.Entity != req.Ledger)
            return Notice(StockStatus.OpenLedger);
        if (visit.LastNumber is { } last && unchecked((int)(req.Number - last)) <= 0) return Notice(StockStatus.Busy);
        visit.LastNumber = req.Number;
        var mover = (sender, visit.PlayerHandle);
        var now = Environment.TickCount64;
        if (now < visit.NextChange || !_moving.TryAdd(mover, visit)) return Notice(StockStatus.Busy);
        visit.NextChange = now + 350;
        try
        {
            var status = ValidateReader(sender, visit, out var ledger, out var home, out bool canBind);
            if (status != StockStatus.Ready) return Notice(status);
            if (!CheckedTransfers.Available) return Notice(StockStatus.Unavailable);
            if (Items.Get(req.Item) is not { } item) return Notice(StockStatus.MoveRefused);
            int stackSize = item.IsGear ? 1 : Math.Max(1, item.MaxStack);
            var bindings = ReadBindings(ledger);
            var reach = LedgerReach.Read(ledger.Position, home);
            if (req.Action == LedgerItemAction.TakeFromChest)
            {
                var (taken, refused) = await TakeFromChest(sender, req, bindings, home.Id, reach);
                moved = taken;
                status = ValidateReader(sender, visit, out ledger, out home, out canBind);
                if (status != StockStatus.Ready) return Notice(status);
                if (moved == 0 && refused is not StockStatus.NoMove) return Notice(refused);
                var current = ReadBindings(ledger);
                return Snapshot(req.Number, byteLimit, home.Id, current, canBind,
                    moved > 0 ? StockStatus.Moved : StockStatus.NoMove, LedgerReach.Read(ledger.Position, home), req.Binding)
                    with { Moved = moved, Pages = canBind ? CountPages(sender, ledger, current) : default };
            }
            var route = Route(req, ReadChests(bindings, home.Id, reach), stackSize);
            bool deposit = req.IsDeposit;
            bool toEmpty = req.Action == LedgerItemAction.DepositToEmpty;
            int wanted = req.Quantity;
            var outcome = StockStatus.NoMove;
            for (int i = 0; i < route.Count; i++)
            {
                var step = req.Action == LedgerItemAction.Deposit ? NextDeposit(route, i, wanted - moved) : route[i];
                // Every await allows world changes, another player, or a different native inventory UI to act.
                status = ValidateReader(sender, visit, out ledger, out home, out canBind);
                if (status != StockStatus.Ready) return Notice(status);
                var chest = step.Chest;
                bindings = ReadBindings(ledger);
                reach = LedgerReach.Read(ledger.Position, home);
                if (bindings?.Chests.Any(link => link.Id == chest.Binding.Id && link.Template == chest.Binding.Template) != true ||
                    !EntityData.TryGet<ChestMark>(chest.Owner, ChestKey, out var mark) ||
                    !IsEndpoint(chest.Owner, chest.Binding, mark, home.Id, reach)) continue;
                if (Items.Read(chest.Owner) is not { Initialized: true, IsPlayer: false, IsNpc: false } inv ||
                    inv.Slots.FirstOrDefault(s => s.Slot == step.Slot.Slot && s.Category == InventoryCategory.Generic) is not { } slot ||
                    !SameStack(slot, step.Slot)) continue;

                InventorySlot? playerSlot = null;
                if (!req.BackpackSlot.IsNone)
                {
                    playerSlot = BackpackSlots(sender)?.FirstOrDefault(s => s.Slot == req.BackpackSlot);
                    if (playerSlot is null || !(deposit ? DepositWitness(req, playerSlot, moved) : WithdrawTarget(req, playerSlot, moved)))
                    {
                        outcome = StockStatus.MoveRefused;
                        break;
                    }
                }

                if (wanted == 0) wanted = slot.Count; // "one stack" is the first eligible source.
                int amount = Math.Min(wanted - moved, deposit ? step.Room : slot.Count);
                if (!deposit && playerSlot is not null)
                {
                    int room = Room(playerSlot, req.Item, stackSize);
                    if (req.Quantity > 0 && room < wanted - moved)
                    {
                        outcome = StockStatus.BackpackRoom;
                        break;
                    }
                    amount = Math.Min(amount, room);
                }
                if (amount <= 0) break;
                var result = deposit
                    ? await CheckedTransfers.Move(sender, playerSlot!, chest.Owner, amount, slot)
                    : await CheckedTransfers.Move(chest.Owner, slot, sender, amount, playerSlot);
                moved = checked(moved + result.Done);
                if (!result.Succeeded || result.Done == 0)
                {
                    outcome = result.Status switch
                    {
                        ItemsStatus.NoRoom => StockStatus.NoMove,
                        ItemsStatus.Unavailable or ItemsStatus.Dropped => StockStatus.Unavailable,
                        _ => StockStatus.MoveRefused
                    };
                    break;
                }
                if (toEmpty || req.Quantity == 0 || moved >= wanted || result.Done < amount) break;
            }
            status = ValidateReader(sender, visit, out ledger, out home, out canBind);
            if (status != StockStatus.Ready) return Notice(status);
            if (moved == 0 && outcome is not StockStatus.NoMove) return Notice(outcome);
            var links = ReadBindings(ledger);
            return Snapshot(req.Number, byteLimit, home.Id, links, canBind,
                moved > 0 ? StockStatus.Moved : StockStatus.NoMove, LedgerReach.Read(ledger.Position, home))
                with { Moved = moved, Pages = canBind ? CountPages(sender, ledger, links) : default };
        }
        catch (KilnUnavailableException) { return Notice(StockStatus.Unavailable); }
        catch (InvalidDataException) { return Notice(StockStatus.Unavailable); }
        finally
        {
            if (ReferenceEquals(_moving.GetValueOrDefault(mover), visit)) _moving.Remove(mover);
        }
    }
}
