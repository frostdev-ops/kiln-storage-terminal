using Kiln;

namespace KilnStorageTerminal;

// Binding, unbinding and taking back the ledger's own items. Every change that moves a page runs alone on its ledger
// (one binder at a time), and the page moves through the game's own inventory transaction (Items.Move): see
// LedgerPages for the custody rules.
internal sealed partial class LedgerCirculation
{
    private readonly HashSet<EntityId> _ledgersBusy = [];

    internal static ItemInfo? PageItem() =>
        Items.Lookup(LedgerPages.Item) is { IsGear: false } item &&
        string.Equals(item.Name, LedgerPages.Item, StringComparison.Ordinal) ? item : null;

    private static int StackSize(ItemInfo page) => Math.Max(1, page.MaxStack);

    [RequiresCapability("kiln.items")]
    internal static LedgerPages.Custody? ReadCustody(EntityId ledger, ItemInfo page, LedgerBindings? bindings) =>
        Items.Read(ledger) is { Initialized: true, IsPlayer: false, IsNpc: false } inventory
            ? LedgerPages.Read(inventory.Slots, page.Id, StackSize(page), LedgerPages.PaidCount(bindings))
            : null;

    // What the reader's ledger view shows about pages. Failing reads only hide the counts.
    private static PageCounts CountPages(EntityId reader, EntityInfo ledger, LedgerBindings? bindings)
    {
        try
        {
            if (PageItem() is not { } page || ReadCustody(ledger.Entity, page, bindings) is not { } custody) return default;
            int carried = BackpackSlots(reader) is { } bag ? LedgerPages.Carried(bag, page.Id) : 0;
            return new(carried, custody.Spare, custody.Stored);
        }
        catch (KilnUnavailableException) { return default; }
        catch (InvalidOperationException) { return default; }
        catch (NotSupportedException) { return default; }
    }

    internal async Task<StockSnapshot> ChangeBindings(EntityId sender, LedgerRequest request, int byteLimit)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(request.Number, status);
        if (!sender.IsPlayer || request.Action is not (LedgerAction.BindNearby or LedgerAction.BindAllNearby or
                LedgerAction.Unbind or LedgerAction.UnbindAll or LedgerAction.TakeBack))
            return Notice(StockStatus.AccessDenied);
        if (!_visits.TryGetValue(sender, out var visit) || visit.Token != request.Visit || visit.Ledger.Entity != request.Ledger)
            return Notice(StockStatus.OpenLedger);
        if (visit.LastNumber is { } last && unchecked((int)(request.Number - last)) <= 0) return Notice(StockStatus.Busy);
        visit.LastNumber = request.Number;
        var mover = (sender, visit.PlayerHandle);
        var now = Environment.TickCount64;
        if (now < visit.NextChange || _moving.ContainsKey(mover) || _ledgersBusy.Contains(visit.Ledger.Entity))
            return Notice(StockStatus.Busy);
        visit.NextChange = now + 250;

        try
        {
            var status = ValidateReader(sender, visit, out var ledger, out var home, out bool canBind);
            if (status != StockStatus.Ready) return Notice(status);
            if (!canBind) return Notice(StockStatus.AccessDenied);
            if (!Capabilities.Is("kiln.saves") || !Capabilities.Is("kiln.spawn") || !Capabilities.Is("kiln.items") ||
                !Capabilities.Is("items.move") || !Capabilities.Is("stations.read") ||
                !Items.MovesAvailable || PageItem() is not { } page)
                return Notice(StockStatus.Unavailable);

            _moving.Add(mover, visit);
            var claimed = ledger.Entity;
            _ledgersBusy.Add(claimed);
            try
            {
                var payer = new PagePayer(sender, page);
                StockSnapshot result = request.Action switch
                {
                    LedgerAction.Unbind => await Unbind(payer, visit.Ledger, request.Binding, request.Number),
                    LedgerAction.UnbindAll => await UnbindAll(payer, visit.Ledger, request.Number),
                    LedgerAction.TakeBack => await TakeBack(payer, visit.Ledger, request.Number),
                    _ => await BindCandidates(payer, visit, request),
                };
                if (result.Status is not (StockStatus.Ready or StockStatus.Unbound or StockStatus.UnboundAll or StockStatus.Moved or
                    StockStatus.NoMove))
                    return Inspect(visit.Ledger) is { } still ? result with { Pages = CountPages(sender, still, ReadBindings(still)) } : result;
                // A change written for a reader who has since left is kept; only the reply needs a current reader.
                status = ValidateReader(sender, visit, out ledger, out home, out canBind);
                if (status != StockStatus.Ready) return Notice(status);
                var bindings = ReadBindings(ledger);
                return Snapshot(request.Number, byteLimit, home.Id, bindings, canBind, result.Status,
                    LedgerReach.Read(ledger.Position, home)) with
                {
                    Moved = result.Moved, Bound = result.Bound, Skipped = result.Skipped, Refund = result.Refund,
                    Pages = CountPages(sender, ledger, bindings)
                };
            }
            finally
            {
                _ledgersBusy.Remove(claimed);
                if (ReferenceEquals(_moving.GetValueOrDefault(mover), visit)) _moving.Remove(mover);
            }
        }
        catch (KilnUnavailableException) { return Notice(StockStatus.Unavailable); }
        catch (InvalidDataException) { return Notice(StockStatus.Unavailable); }
    }

    // The inventory that pays and is paid back: a player, or the lab's stand-in character.
    internal readonly record struct PagePayer(EntityId Entity, ItemInfo Page)
    {
        [RequiresCapability("kiln.items")]
        internal InventorySlot[]? Backpack() => BackpackSlots(Entity);
    }

    private async Task<StockSnapshot> BindCandidates(PagePayer payer, Visit visit, LedgerRequest request)
    {
        var chosen = visit.Candidates.Where(chest =>
            request.Action == LedgerAction.BindAllNearby || chest.Entity == request.Chest).ToArray();
        visit.Candidates = [];
        return await BindChests(payer, visit.Ledger, chosen, request.Number);
    }

    // Binds the candidates in the order shown, one page each, as far as pages allow. Pages already in the ledger
    // beyond its paid bindings (spare pages) pay first.
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("kiln.items")]
    [RequiresCapability("items.move")]
    [RequiresCapability("stations.read")]
    private static async Task<StockSnapshot> BindChests(PagePayer payer, Witness ledgerWitness, Witness[] candidates, uint number)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(number, status);
        if (Inspect(ledgerWitness) is not { } ledger || Bases.Of(ledger.Entity) is not { } home)
            return Notice(StockStatus.OpenLedger);
        var bindings = ReadBindings(ledger);
        var reach = LedgerReach.Read(ledger.Position, home);
        var eligible = new List<Witness>();
        var seen = new HashSet<EntityId>();
        bool full = false;
        foreach (var candidate in candidates)
        {
            if (!seen.Add(candidate.Entity) || Inspect(candidate) is not { } target || !reach.Covers(target.Position) ||
                Bases.Of(target.Entity)?.Id != home.Id) continue;
            var check = CanBind(bindings, target, out _);
            if (check == StockStatus.Full) full = true;
            if (check == StockStatus.Ready) eligible.Add(candidate);
        }
        int room = LedgerRules.MaxBindings - (bindings?.Chests.Count ?? 0);
        if (eligible.Count > room) eligible.RemoveRange(Math.Max(0, room), eligible.Count - Math.Max(0, room));
        if (eligible.Count == 0) return Notice(full || room <= 0 ? StockStatus.Full : StockStatus.OpenOrdinaryChest);

        if (ReadCustody(ledger.Entity, payer.Page, bindings) is not { } custody || payer.Backpack() is not { } bag)
            return Notice(StockStatus.Unavailable);
        var plan = LedgerPages.PlanBind(eligible.Count, LedgerPages.Carried(bag, payer.Page.Id), custody);
        if (plan.Bind == 0)
            return Notice(plan.ShortOfRoom > 0 ? StockStatus.PageSlot : StockStatus.NoPages) with { Skipped = eligible.Count };

        int moved = 0;
        StockStatus? refused = null;
        while (moved < plan.Take)
        {
            // Read the stack again right before each move: it may have changed during the previous one.
            if (payer.Backpack()?.FirstOrDefault(slot => LedgerPages.IsPage(slot, payer.Page.Id)) is not { } source ||
                Items.Read(ledger.Entity)?.Slots.FirstOrDefault(slot => slot.Slot == custody.Slot) is not { } target ||
                !(target.IsEmpty || LedgerPages.IsPage(target, payer.Page.Id)))
                break;
            int count = Math.Min(source.Count, plan.Take - moved);
            var result = CheckedTransfers.Available
                ? await CheckedTransfers.Move(payer.Entity, source, ledger.Entity, count, target)
                : await Items.Move(payer.Entity, source.Slot, ledger.Entity, count, toSlot: custody.Slot);
            moved += Math.Max(0, result.Done);
            if (!result.Succeeded || result.Done == 0)
                refused = result.Status is ItemsStatus.Unavailable or ItemsStatus.Dropped ? StockStatus.Unavailable : StockStatus.MoveRefused;
            if (!result.Succeeded || result.Done < count) break;
            if (Inspect(ledgerWitness) is null) break;
        }

        // The pages that arrived are in the ledger now. Write their bindings in the shown order; a chest that went
        // away meanwhile leaves its page as a spare in the ledger.
        if (Inspect(ledgerWitness) is not { } after || Bases.Of(after.Entity) is not { } afterHome)
            return Notice(StockStatus.OpenLedger);
        bindings = ReadBindings(after);
        if (ReadCustody(after.Entity, payer.Page, bindings) is not { } paid) return Notice(StockStatus.Unavailable);
        int available = paid.Spare;
        int bound = 0;
        reach = LedgerReach.Read(after.Position, afterHome);
        foreach (var candidate in eligible)
        {
            if (available <= 0) break;
            if (Inspect(candidate) is not { } target || !reach.Covers(target.Position) ||
                Bases.Of(target.Entity)?.Id != afterHome.Id) continue;
            if (Bind(after, target, paid: true) != StockStatus.Bound) continue;
            bound++;
            available--;
        }
        int skipped = eligible.Count - bound;
        if (bound == 0) return Notice(LedgerPages.NothingBound(plan, moved, refused)) with { Skipped = skipped };
        return Notice(StockStatus.Ready) with { Bound = bound, Skipped = skipped };
    }

    // Removes the binding first, then moves its page to the unbinder. A paid binding is refused while the page
    // would not fit; a page the backpack refuses in the meantime stays in the ledger as a spare page.
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("kiln.items")]
    [RequiresCapability("items.move")]
    [RequiresCapability("stations.read")]
    private static async Task<StockSnapshot> Unbind(PagePayer payer, Witness ledgerWitness, Guid binding, uint number)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(number, status);
        if (Inspect(ledgerWitness) is not { } ledger) return Notice(StockStatus.OpenLedger);
        var bindings = ReadBindings(ledger);
        if (bindings?.Chests.FirstOrDefault(chest => chest.Id == binding) is not { } link)
            return Notice(StockStatus.Ready);
        if (ReadCustody(ledger.Entity, payer.Page, bindings) is not { } custody || payer.Backpack() is not { } bag)
            return Notice(StockStatus.Unavailable);
        var refund = LedgerPages.PlanUnbind(link.Paid, custody,
            LedgerPages.HasRoom(bag, payer.Page.Id, StackSize(payer.Page)));
        if (refund == PageRefund.NoRoom) return Notice(StockStatus.PageRoom);

        bindings.Chests.Remove(link);
        EntityData.Set(ledger.Entity, BindingsKey, bindings);
        if (refund == PageRefund.Returned)
        {
            refund = PageRefund.Kept;
            if (Items.Read(ledger.Entity)?.Slots.FirstOrDefault(slot => LedgerPages.IsPage(slot, payer.Page.Id)) is { } source)
            {
                var result = CheckedTransfers.Available
                    ? await CheckedTransfers.Move(ledger.Entity, source, payer.Entity, 1)
                    : await Items.Move(ledger.Entity, source.Slot, payer.Entity, 1);
                if (result.Done >= 1) refund = PageRefund.Returned;
            }
        }
        return Notice(StockStatus.Unbound) with { Refund = refund };
    }

    // Unbind all (0.6.0): removes every binding, then returns one page for each paid one, as single unbinds do. It is
    // refused while the backpack has no room for all of those pages; a page the backpack refuses in the meantime stays in
    // the ledger as a spare page (Take back returns it). Pages beyond the paid bindings were spares already and stay.
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("kiln.items")]
    [RequiresCapability("items.move")]
    [RequiresCapability("stations.read")]
    private static async Task<StockSnapshot> UnbindAll(PagePayer payer, Witness ledgerWitness, uint number)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(number, status);
        if (Inspect(ledgerWitness) is not { } ledger) return Notice(StockStatus.OpenLedger);
        var bindings = ReadBindings(ledger);
        if (bindings is not { Chests.Count: > 0 }) return Notice(StockStatus.UnboundAll);
        if (ReadCustody(ledger.Entity, payer.Page, bindings) is not { } custody || payer.Backpack() is not { } bag)
            return Notice(StockStatus.Unavailable);
        int chests = bindings.Chests.Count;
        int owed = Math.Min(LedgerPages.PaidCount(bindings), custody.Held);
        if (LedgerPages.Room(bag, payer.Page.Id, StackSize(payer.Page)) < owed)
            return Notice(StockStatus.PageRoom) with { Skipped = Math.Min(owed, StockSnapshot.MaxBindings) };

        bindings.Chests.Clear();
        EntityData.Set(ledger.Entity, BindingsKey, bindings);
        int returned = 0;
        for (int attempt = 0; attempt < 16 && returned < owed; attempt++)
        {
            if (Items.Read(ledger.Entity)?.Slots.LastOrDefault(slot => slot.Category == InventoryCategory.Generic &&
                    LedgerPages.IsPage(slot, payer.Page.Id)) is not { } source) break;
            int count = Math.Min(source.Count, owed - returned);
            var result = CheckedTransfers.Available
                ? await CheckedTransfers.Move(ledger.Entity, source, payer.Entity, count)
                : await Items.Move(ledger.Entity, source.Slot, payer.Entity, count);
            returned += Math.Max(0, result.Done);
            if (!result.Succeeded || result.Done == 0) break;
        }
        return Notice(StockStatus.UnboundAll) with { Bound = chests, Moved = returned, Skipped = owed - returned };
    }

    // Returns spare pages and anything else kept in the ledger's own inventory (items from versions before 0.4).
    // The pages that pay for current bindings stay.
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("kiln.items")]
    [RequiresCapability("items.move")]
    [RequiresCapability("stations.read")]
    private static async Task<StockSnapshot> TakeBack(PagePayer payer, Witness ledgerWitness, uint number)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(number, status);
        int moved = 0;
        var refused = StockStatus.NoMove;
        for (int attempt = 0; attempt < 64; attempt++)
        {
            if (Inspect(ledgerWitness) is not { } ledger) return Notice(StockStatus.OpenLedger) with { Moved = moved };
            var bindings = ReadBindings(ledger);
            if (Items.Read(ledger.Entity) is not { Initialized: true } inventory ||
                ReadCustody(ledger.Entity, payer.Page, bindings) is not { } custody)
                return Notice(StockStatus.Unavailable) with { Moved = moved };
            var stored = inventory.Slots.FirstOrDefault(slot => slot.Category == InventoryCategory.Generic &&
                !slot.IsEmpty && slot.Count > 0 && !LedgerPages.IsPage(slot, payer.Page.Id));
            var spare = custody.Spare > 0
                ? inventory.Slots.LastOrDefault(slot => slot.Category == InventoryCategory.Generic && LedgerPages.IsPage(slot, payer.Page.Id))
                : null;
            var source = stored ?? spare;
            if (source is null) break;
            int count = stored is not null ? 0 : Math.Min(source.Count, custody.Spare);
            var result = await Items.Move(ledger.Entity, source.Slot, payer.Entity, count);
            moved += Math.Max(0, result.Done);
            if (!result.Succeeded || result.Done == 0)
            {
                if (result.Status is ItemsStatus.Unavailable or ItemsStatus.Dropped) refused = StockStatus.Unavailable;
                break;
            }
        }
        return moved > 0 ? Notice(StockStatus.Moved) with { Moved = moved } : Notice(refused);
    }

#if LEDGER_LAB
    // The lab drives the same steps with a stand-in character as the payer (a dedicated lab has no real player).
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("kiln.items")]
    [RequiresCapability("items.move")]
    [RequiresCapability("stations.read")]
    internal static Task<StockSnapshot> LabBind(EntityId payer, ItemInfo page, EntityInfo ledger, IEnumerable<EntityInfo> chests) =>
        BindChests(new(payer, page), WitnessOf(ledger), chests.Select(WitnessOf).ToArray(), 1);
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("kiln.items")]
    [RequiresCapability("items.move")]
    [RequiresCapability("stations.read")]
    internal static Task<StockSnapshot> LabUnbind(EntityId payer, ItemInfo page, EntityInfo ledger, Guid binding) =>
        Unbind(new(payer, page), WitnessOf(ledger), binding, 1);
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("kiln.items")]
    [RequiresCapability("items.move")]
    [RequiresCapability("stations.read")]
    internal static Task<StockSnapshot> LabTakeBack(EntityId payer, ItemInfo page, EntityInfo ledger) =>
        TakeBack(new(payer, page), WitnessOf(ledger), 1);
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("kiln.items")]
    [RequiresCapability("items.move")]
    [RequiresCapability("stations.read")]
    internal static Task<StockSnapshot> LabUnbindAll(EntityId payer, ItemInfo page, EntityInfo ledger) =>
        UnbindAll(new(payer, page), WitnessOf(ledger), 1);
    private static Witness WitnessOf(EntityInfo info) => new(info.Entity, info.Template!.Value, info.SpawnTime, info.Position,
        Capabilities.Is("identity.entities") ? EntityRef.Of(info.Entity) : default);
#endif
}
