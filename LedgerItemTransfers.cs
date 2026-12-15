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
    internal static InventorySlot[]? ReadLiveBackpackSlots(EntityId owner)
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
                ValidateReader(sender, visit, out _, out _, out _, out _) != StockStatus.Ready ||
                _env.BackpackSlots(sender) is not { } slots) return empty;
            var rows = slots.Select(slot => BackpackRow.Of(slot, LedgerItemFaces.Shown, ItemLook.Catalog)).ToArray();
            var response = new BackpackSnapshot(stock.Number, _env.CheckedMovesAvailable, rows) { Moves = _env.BackpackMovesState };
            return response.Split(byteLimit);
        }
        catch (KilnUnavailableException) { return empty; }
    }

    private StockStatus ValidateReader(EntityId sender, Visit visit, out EntityInfo ledger, out LedgerBase home,
        out LedgerPlayer reader, out bool canBind, LedgerBase? originalHome = null)
    {
        ledger = null!;
        home = null!;
        reader = default;
        canBind = false;
        if (!sender.IsPlayer || !ReferenceEquals(_visits.GetValueOrDefault(sender), visit) || !visit.AtLedger)
            return StockStatus.OpenLedger;
        if (!_env.PlayersAvailable || !_env.ItemsAvailable || !_env.EntityDataAvailable || !_env.WorldAvailable ||
            !_env.SpawnAvailable || !_env.BasesAvailable || !_env.WorldDataReady) return StockStatus.Unavailable;
        if (_env.FindPlayer(sender) is not { InGame: true, PermissionsKnown: true } player ||
            !visit.OwnedBy(player) || !player.Can(PlayerPermissions.AccessInventories)) return StockStatus.AccessDenied;
        if (Inspect(_env, visit.Ledger) is not { } current || !Near(_env, sender, current.Position) ||
            !_env.IsPersistent(current.Entity)) return StockStatus.OpenLedger;
        if (_env.BaseOf(current.Entity) is not { } here || _env.BaseOf(sender) is not { } playerBase ||
            !BaseAnchor.SameBaseByAltar(playerBase, here) ||
            originalHome is not null && !BaseAnchor.SameBaseByAltar(originalHome, here)) return StockStatus.OutsideBase;
        ledger = current;
        home = here;
        reader = player;
        canBind = player.Can(PlayerPermissions.EditBase);
        return StockStatus.Ready;
    }

    private static bool IsEndpoint(ILedgerEnvironment env, EntityId entity, ChestBinding link, ChestMark mark,
        CrossBaseNetwork network) =>
        mark.Id == link.Id && env.Inspect(entity) is { Template: { } template } info &&
        template == link.Template && IsStorageChest(template) && SamePlacement(mark.SpawnTime, mark.Position, info) &&
        env.IsPersistent(entity) && env.BaseOf(entity) is { } chestBase && network.Reaches(chestBase, info.Position, link.Base);

    private static List<ChestPage> ReadChests(ILedgerEnvironment env, LedgerBindings? bindings, CrossBaseNetwork network)
    {
        if (bindings is not { Chests.Count: > 0 }) return [];
        var chests = new Dictionary<Guid, ChestPage>();
        var remaining = bindings.Chests.ToDictionary(link => link.Id);
        foreach (var entity in env.EntityDataEntities())
        {
            if (!env.TryGetEntityData<ChestMark>(entity, ChestKey, out var mark) ||
                !remaining.TryGetValue(mark.Id, out var link) || !IsEndpoint(env, entity, link, mark, network) ||
                env.ReadInventory(entity) is not { Initialized: true, IsPlayer: false, IsNpc: false } inventory) continue;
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
    private static async Task<(int Moved, StockStatus Outcome)> TakeFromChest(ILedgerEnvironment env, EntityId sender,
        LedgerItemRequest req, LedgerBindings? bindings, CrossBaseNetwork network, LedgerPlayer reader)
    {
        if (bindings?.Chests.FirstOrDefault(link => link.Id == req.Binding) is not { } binding)
            return (0, StockStatus.OpenOrdinaryChest);
        if (ReadChests(env, new(bindings.SpawnTime, [binding], bindings.Position, bindings.Links), network) is not [var chest])
        {
            var placed = FindPlaced(env, new(null, [binding]));
            var why = network.ClassifyUnreachable(env, binding, placed, reader, requireEdit: false);
            return (0, why == BindingAccess.NoAccess ? StockStatus.AccessDenied
                : why == BindingAccess.BaseMissing ? StockStatus.BaseUnavailable
                : StockStatus.OpenOrdinaryChest);
        }
        if (chest.Slots.FirstOrDefault(slot => slot.Slot == req.ChestSlot) is not { } slot || slot.Item != req.Item ||
            !Movable(slot))
            return (0, StockStatus.MoveRefused);
        int amount = req.Quantity == 0 ? slot.Count : Math.Min(req.Quantity, slot.Count);
        var result = await env.MoveChecked(chest.Owner, slot, sender, amount);
        if (result.Succeeded && result.Done > 0) return (result.Done, StockStatus.Moved);
        return (result.Done, result.Status switch
        {
            ItemsStatus.NoRoom => StockStatus.NoMove,
            ItemsStatus.Unavailable or ItemsStatus.Dropped => StockStatus.Unavailable,
            _ when result.Done > 0 => StockStatus.Moved,
            _ => StockStatus.MoveRefused
        });
    }

    // A move within the reader's own backpack (0.8.2): the stack the reader saw onto the slot the reader saw, moved, merged or
    // swapped by the game's own slot transfer (Kiln's Items.MoveWithin), then a fresh reading so the reader sees the result.
    // The caller checked the request, the visit and the reader (AccessInventories); this checks both slots, and the reader
    // again after the move.
    private async Task<StockSnapshot> Rearrange(EntityId sender, Visit visit, LedgerItemRequest req, int byteLimit, LedgerBase originalHome)
    {
        if (!_env.BackpackMovesAvailable) return StockSnapshot.Notice(req.Number, StockStatus.BagMovesOff);
        int moved = 0;
        var outcome = StockStatus.BagChanged;
        if (_env.BackpackSlots(sender) is { } bag && Array.Find(bag, s => s.Slot == req.BackpackSlot) is { } from &&
            Array.Find(bag, s => s.Slot == req.ToSlot) is { } to)
        {
            outcome = RearrangeCheck(req, from, to);
            if (outcome == StockStatus.Ready)
            {
                var result = await _env.MoveWithin(sender, from, to, req.Quantity);
                moved = Math.Max(0, result.Done);
                outcome = BagOutcome(result);
            }
        }
        var status = ValidateReader(sender, visit, out var ledger, out var home, out var reader, out bool canBind, originalHome);
        if (status != StockStatus.Ready) return StockSnapshot.Notice(req.Number, status) with { Moved = moved };
        if (outcome == StockStatus.BagMovesOff) return StockSnapshot.Notice(req.Number, outcome) with { Moved = moved };
        var links = ReadBindings(_env, ledger);
        var network = CrossBaseNetwork.Resolve(_env, ledger, home, reader, requireEdit: false, links, LedgerRules.MaxBaseLinks);
        return Snapshot(_env, req.Number, byteLimit, network, links, reader, canBind, outcome,
            preparedBase: ActivePreparedBaseName(sender, reader))
            with { Moved = moved, Pages = canBind ? CountPages(_env, sender, ledger, links) : default };
    }

    /// <summary>Whether a move within the backpack may go to Kiln: <see cref="StockStatus.Ready"/>, else why not. Equipped
    /// slots stay (the backpack's slots list them since 0.8.1); both slots must hold what the reader saw (a stack its item and
    /// count, gear its piece and stamp, an empty slot nothing: the game's empty slots that keep an old item id are empty, and
    /// Kiln refuses the ones the game's selection still names); part of a stack goes only into an empty slot or onto the same
    /// item, as in the game.</summary>
    internal static StockStatus RearrangeCheck(LedgerItemRequest req, InventorySlot from, InventorySlot to)
    {
        if (req.Action != LedgerItemAction.Rearrange || from.Slot != req.BackpackSlot || to.Slot != req.ToSlot ||
            from.Category != InventoryCategory.Generic || to.Category != InventoryCategory.Generic) return StockStatus.BagRefused;
        if (from.IsEquipped || to.IsEquipped) return StockStatus.BagRefused;
        if (from.IsEmpty || from.Count <= 0 || from.Item != req.Item || from.Count != req.SeenCount ||
            from.ItemEntity != req.ItemEntity || from.Ref.Entity.Serial != req.Stamp) return StockStatus.BagChanged;
        bool empty = to.IsEmpty || to.Count <= 0;
        if (req.ToItem.IsNone ? !empty
            : empty || to.Item != req.ToItem || to.Count != req.ToCount || to.ItemEntity != req.ToEntity ||
              to.Ref.Entity.Serial != req.ToStamp) return StockStatus.BagChanged;
        if (!Movable(from) || !empty && !Movable(to)) return StockStatus.BagRefused;
        bool merge = !empty && to.Item == from.Item && from.ItemEntity.IsNone && to.ItemEntity.IsNone && !from.IsGear && !to.IsGear;
        if (req.Quantity < from.Count && !empty && !merge) return StockStatus.BagNoRoom;
        return StockStatus.Ready;
    }

    /// <summary>A move within the backpack's result, as the reader is told it.</summary>
    internal static StockStatus BagOutcome(MoveResult result) => result.Status switch
    {
        ItemsStatus.Done => StockStatus.BagMoved,
        ItemsStatus.Partial => result.Done > 0 ? StockStatus.BagPartial : StockStatus.BagNoRoom,
        ItemsStatus.NoRoom => StockStatus.BagNoRoom,
        ItemsStatus.SlotChanged => StockStatus.BagChanged,
        ItemsStatus.Unavailable or ItemsStatus.Dropped => StockStatus.BagMovesOff,
        _ => StockStatus.BagRefused
    };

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
        var now = _env.TickCount64;
        if (now < visit.NextChange || !_moving.TryAdd(mover, visit)) return Notice(StockStatus.Busy);
        visit.NextChange = now + 350;
        try
        {
            var status = ValidateReader(sender, visit, out var ledger, out var home, out var reader, out bool canBind);
            if (status != StockStatus.Ready) return Notice(status);
            var originalHome = home;
            if (req.Action == LedgerItemAction.Rearrange) return await Rearrange(sender, visit, req, byteLimit, originalHome);
            if (!_env.CheckedMovesAvailable) return Notice(StockStatus.Unavailable);
            if (_env.GetItem(req.Item) is not { } item) return Notice(StockStatus.MoveRefused);
            int stackSize = item.IsGear ? 1 : Math.Max(1, item.MaxStack);
            var bindings = ReadBindings(_env, ledger);
            var network = CrossBaseNetwork.Resolve(_env, ledger, home, reader, requireEdit: false, bindings, LedgerRules.MaxBaseLinks);
            if (req.Action == LedgerItemAction.TakeFromChest)
            {
                var (taken, refused) = await TakeFromChest(_env, sender, req, bindings, network, reader);
                moved = taken;
                status = ValidateReader(sender, visit, out ledger, out home, out reader, out canBind, originalHome);
                if (status != StockStatus.Ready) return Notice(status);
                if (moved == 0 && refused is not StockStatus.NoMove) return Notice(refused);
                var current = ReadBindings(_env, ledger);
                var afterNet = CrossBaseNetwork.Resolve(_env, ledger, home, reader, requireEdit: false, current, LedgerRules.MaxBaseLinks);
                return Snapshot(_env, req.Number, byteLimit, afterNet, current, reader, canBind,
                    moved > 0 ? StockStatus.Moved : StockStatus.NoMove, req.Binding, ActivePreparedBaseName(sender, reader))
                    with { Moved = moved, Pages = canBind ? CountPages(_env, sender, ledger, current) : default };
            }
            var route = Route(req, ReadChests(_env, bindings, network), stackSize);
            bool deposit = req.IsDeposit;
            bool toEmpty = req.Action == LedgerItemAction.DepositToEmpty;
            int wanted = req.Quantity;
            var outcome = StockStatus.NoMove;
            bool needsRefresh = false;
            for (int i = 0; i < route.Count; i++)
            {
                var step = req.Action == LedgerItemAction.Deposit ? NextDeposit(route, i, wanted - moved) : route[i];
                // Rebuild after every move. Skipping stale slots on this tick needs only one live graph.
                if (needsRefresh)
                {
                    status = ValidateReader(sender, visit, out ledger, out home, out reader, out canBind, originalHome);
                    if (status != StockStatus.Ready) return Notice(status);
                    bindings = ReadBindings(_env, ledger);
                    network = CrossBaseNetwork.Resolve(_env, ledger, home, reader, requireEdit: false, bindings, LedgerRules.MaxBaseLinks);
                    needsRefresh = false;
                }
                var chest = step.Chest;
                if (bindings?.Chests.FirstOrDefault(link => link.Id == chest.Binding.Id && link.Template == chest.Binding.Template)
                        is not { } currentBinding ||
                    !_env.TryGetEntityData<ChestMark>(chest.Owner, ChestKey, out var mark) ||
                    !IsEndpoint(_env, chest.Owner, currentBinding, mark, network)) continue;
                if (_env.ReadInventory(chest.Owner) is not { Initialized: true, IsPlayer: false, IsNpc: false } inv ||
                    inv.Slots.FirstOrDefault(s => s.Slot == step.Slot.Slot && s.Category == InventoryCategory.Generic) is not { } slot ||
                    !SameStack(slot, step.Slot)) continue;

                InventorySlot? playerSlot = null;
                if (!req.BackpackSlot.IsNone)
                {
                    playerSlot = _env.BackpackSlots(sender)?.FirstOrDefault(s => s.Slot == req.BackpackSlot);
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
                    ? await _env.MoveChecked(sender, playerSlot!, chest.Owner, amount, slot)
                    : await _env.MoveChecked(chest.Owner, slot, sender, amount, playerSlot);
                needsRefresh = true;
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
            status = ValidateReader(sender, visit, out ledger, out home, out reader, out canBind, originalHome);
            if (status != StockStatus.Ready) return Notice(status);
            if (moved == 0 && outcome is not StockStatus.NoMove) return Notice(outcome);
            var links = ReadBindings(_env, ledger);
            var finalNet = CrossBaseNetwork.Resolve(_env, ledger, home, reader, requireEdit: false, links, LedgerRules.MaxBaseLinks);
            return Snapshot(_env, req.Number, byteLimit, finalNet, links, reader, canBind,
                moved > 0 ? StockStatus.Moved : StockStatus.NoMove, preparedBase: ActivePreparedBaseName(sender, reader))
                with { Moved = moved, Pages = canBind ? CountPages(_env, sender, ledger, links) : default };
        }
        catch (OperationCanceledException) { return Notice(StockStatus.Unavailable); }
        catch (KilnUnavailableException) { return Notice(StockStatus.Unavailable); }
        catch (InvalidDataException) { return Notice(StockStatus.Unavailable); }
        finally
        {
            if (ReferenceEquals(_moving.GetValueOrDefault(mover), visit)) _moving.Remove(mover);
        }
    }
}
