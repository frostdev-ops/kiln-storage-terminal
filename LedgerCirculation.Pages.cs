using Kiln;

namespace KilnStorageTerminal;

// Binding, unbinding and taking back the ledger's own items. Every change that moves a page runs alone on its ledger
// (one binder at a time), and the page moves through the game's own inventory transaction (Items.Move): see
// LedgerPages for the custody rules.
internal sealed partial class LedgerCirculation
{
    private readonly Dictionary<EntityId, Visit> _ledgersBusy = [];

    internal static ItemInfo? PageItem() => PageItem(KilnLedgerEnvironment.Instance);

    internal static ItemInfo? PageItem(ILedgerEnvironment env) =>
        env.LookupItem(LedgerPages.Item) is { IsGear: false } item &&
        string.Equals(item.Name, LedgerPages.Item, StringComparison.Ordinal) ? item : null;

    private static int StackSize(ItemInfo page) => Math.Max(1, page.MaxStack);

    [RequiresCapability("kiln.items")]
    internal static LedgerPages.Custody? ReadCustody(EntityId ledger, ItemInfo page, LedgerBindings? bindings) =>
        ReadCustody(KilnLedgerEnvironment.Instance, ledger, page, bindings);

    internal static LedgerPages.Custody? ReadCustody(ILedgerEnvironment env, EntityId ledger, ItemInfo page, LedgerBindings? bindings) =>
        env.ReadInventory(ledger) is { Initialized: true, IsPlayer: false, IsNpc: false } inventory
            ? LedgerPages.Read(inventory.Slots, page.Id, StackSize(page), LedgerPages.PaidCount(bindings))
            : null;

    // What the reader's ledger view shows about pages. Failing reads only hide the counts.
    private static PageCounts CountPages(ILedgerEnvironment env, EntityId reader, EntityInfo ledger, LedgerBindings? bindings)
    {
        try
        {
            if (PageItem(env) is not { } page || ReadCustody(env, ledger.Entity, page, bindings) is not { } custody) return default;
            int carried = env.BackpackSlots(reader) is { } bag ? LedgerPages.Carried(bag, page.Id) : 0;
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
        var now = _env.TickCount64;
        if (now < visit.NextChange || _moving.ContainsKey(mover) || _ledgersBusy.ContainsKey(visit.Ledger.Entity))
            return Notice(StockStatus.Busy);
        visit.NextChange = now + 250;

        try
        {
            var status = ValidateReader(sender, visit, out var ledger, out var home, out var reader, out bool canBind);
            if (status != StockStatus.Ready) return Notice(status);
            if (!canBind) return Notice(StockStatus.AccessDenied);
            if (!_env.SavesAvailable || !_env.SpawnAvailable || !_env.ItemsAvailable ||
                !_env.ItemsMovesAvailable || !_env.BasesAvailable || PageItem(_env) is not { } page)
                return Notice(StockStatus.Unavailable);

            // Unbinding edits only this ledger. An authorized editor can reclaim pages even if a remote base
            // disappeared or a link broke, without reading or changing the unavailable chest.
            if (request.Action is LedgerAction.Unbind or LedgerAction.UnbindAll &&
                ReadBindings(_env, ledger)?.Chests.Any(c => c.Base is not null &&
                    (request.Action == LedgerAction.UnbindAll || c.Id == request.Binding)) == true)
            {
                var auth = CrossBasePolicy.CheckAccess(_env, reader, home);
                if (auth != StockStatus.Ready) return Notice(auth);
            }

            _moving.Add(mover, visit);
            var claimed = ledger.Entity;
            _ledgersBusy.Add(claimed, visit);
            try
            {
                // A player slot can be reused while a transaction completes. Keep the actual visit, not just its entity id.
                bool StillHere() => ValidateReader(sender, visit, out _, out var current, out _, out var edit) == StockStatus.Ready
                    && edit && BaseAnchor.SameBaseByAltar(home, current);
                var payer = new PagePayer(sender, page, reader, StillHere);
                StockSnapshot result = request.Action switch
                {
                    LedgerAction.Unbind => await Unbind(_env, payer, visit.Ledger, request.Binding, request.Number),
                    LedgerAction.UnbindAll => await UnbindAll(_env, payer, visit.Ledger, request.Number),
                    LedgerAction.TakeBack => await TakeBack(_env, payer, visit.Ledger, request.Number),
                    _ => await BindCandidates(payer, visit, request),
                };
                if (!StillHere()) return Notice(StockStatus.OpenLedger);
                if (result.Status is not (StockStatus.Ready or StockStatus.Unbound or StockStatus.UnboundAll or StockStatus.Moved or
                    StockStatus.NoMove))
                    return Inspect(_env, visit.Ledger) is { } still
                        ? result with { Pages = CountPages(_env, sender, still, ReadBindings(_env, still)) } : result;
                // A change written for a reader who has since left is kept; only the reply needs a current reader.
                status = ValidateReader(sender, visit, out ledger, out home, out reader, out canBind);
                if (status != StockStatus.Ready) return Notice(status);
                var bindings = ReadBindings(_env, ledger);
                var network = CrossBaseNetwork.Resolve(_env, ledger, home, reader, requireEdit: false, bindings, LedgerRules.MaxBaseLinks);
                return Snapshot(_env, request.Number, byteLimit, network, bindings, reader, canBind, result.Status,
                    preparedBase: ActivePreparedBaseName(sender, reader)) with
                {
                    Moved = result.Moved, Bound = result.Bound, Skipped = result.Skipped, Refund = result.Refund,
                    Pages = CountPages(_env, sender, ledger, bindings)
                };
            }
            finally
            {
                if (ReferenceEquals(_ledgersBusy.GetValueOrDefault(claimed), visit)) _ledgersBusy.Remove(claimed);
                if (ReferenceEquals(_moving.GetValueOrDefault(mover), visit)) _moving.Remove(mover);
            }
        }
        catch (OperationCanceledException) { return Notice(StockStatus.Unavailable); }
        catch (KilnUnavailableException) { return Notice(StockStatus.Unavailable); }
        catch (InvalidDataException) { return Notice(StockStatus.Unavailable); }
    }

    // The inventory that pays and is paid back: a player, or the lab's stand-in character.
    internal readonly record struct PagePayer(EntityId Entity, ItemInfo Page, LedgerPlayer? Player = null, Func<bool>? Check = null)
    {
        internal bool Current => Check?.Invoke() ?? true;
        internal InventorySlot[]? Backpack(ILedgerEnvironment env) => env.BackpackSlots(Entity);
        internal InventorySlot[]? Backpack() => Backpack(KilnLedgerEnvironment.Instance);
    }

    private async Task<StockSnapshot> BindCandidates(PagePayer payer, Visit visit, LedgerRequest request)
    {
        var chosen = visit.Candidates.Where(chest =>
            request.Action == LedgerAction.BindAllNearby || chest.Entity == request.Chest).ToArray();
        visit.Candidates = [];
        visit.NextChest = 0;
        if (_env.BaseOf(visit.Ledger.Entity) is not { } home || visit.ScannedHome?.SharesAltarWith(home) != true)
            return StockSnapshot.Notice(request.Number, StockStatus.OpenOrdinaryChest);
        return await BindChests(_env, payer, visit.Ledger, chosen, request.Number, visit.ScannedHome);
    }

    // Binds the candidates in the order shown, one page each, as far as pages allow. Pages already in the ledger
    // beyond its paid bindings (spare pages) pay first. Cross-base chests require live base authorization both before
    // taking pages and after the await before writing bindings; unused pages taken for a failed cross-base bind are
    // returned when room allows, else kept safely as spare pages in the ledger.
    private static async Task<StockSnapshot> BindChests(ILedgerEnvironment env, PagePayer payer, Witness ledgerWitness,
        Witness[] candidates, uint number, BaseAnchor? scannedHome = null)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(number, status);
        if (Inspect(env, ledgerWitness) is not { } ledger || env.BaseOf(ledger.Entity) is not { } home)
            return Notice(StockStatus.OpenLedger);
        var bindings = ReadBindings(env, ledger);

        CrossBaseNetwork? network = null;
        LedgerReach reach;
        if (payer.Player is { } livePlayer)
        {
            network = CrossBaseNetwork.Resolve(env, ledger, home, livePlayer, requireEdit: true, bindings, LedgerRules.MaxBaseLinks);
            reach = network.Reach;
        }
        else
        {
            reach = LedgerReach.Read(env, ledger.Position, home);
        }

        // Both placements can still share their old altars after a merge or split.
        // Require a new choice before changing a remote binding into a local one or vice versa.
        bool SameSide(Witness chest, LedgerBase currentHome, LedgerBase target) =>
            scannedHome is null || chest.ScannedBase is { } scanned &&
            scanned.SharesAltarWith(scannedHome) == BaseAnchor.SameBaseByAltar(currentHome, target);

        var eligible = new List<Witness>();
        var seen = new HashSet<EntityId>();
        bool full = false;
        foreach (var candidate in candidates)
        {
            if (!seen.Add(candidate.Entity) || Inspect(env, candidate) is not { } target || !reach.Covers(target.Position) ||
                env.BaseOf(target.Entity) is not { } targetBase || !SameSide(candidate, home, targetBase) ||
                !(network?.IsBaseAllowed(targetBase.Id) ?? BaseAnchor.SameBaseByAltar(targetBase, home))) continue;
            var check = CanBind(env, bindings, target, out _);
            if (check == StockStatus.Full) full = true;
            if (check == StockStatus.Ready) eligible.Add(candidate);
        }
        int room = LedgerRules.MaxBindings - (bindings?.Chests.Count ?? 0);
        if (eligible.Count > room) eligible.RemoveRange(Math.Max(0, room), eligible.Count - Math.Max(0, room));
        if (eligible.Count == 0) return Notice(full || room <= 0 ? StockStatus.Full : StockStatus.OpenOrdinaryChest);

        if (ReadCustody(env, ledger.Entity, payer.Page, bindings) is not { } custody || payer.Backpack(env) is not { } bag)
            return Notice(StockStatus.Unavailable);
        var plan = LedgerPages.PlanBind(eligible.Count, LedgerPages.Carried(bag, payer.Page.Id), custody);
        if (plan.Bind == 0)
            return Notice(plan.ShortOfRoom > 0 ? StockStatus.PageSlot : StockStatus.NoPages) with { Skipped = eligible.Count };

        int moved = 0;
        StockStatus? refused = null;
        while (moved < plan.Take)
        {
            if (!payer.Current) return Notice(StockStatus.OpenLedger);
            if (moved > 0 && payer.Player.HasValue)
            {
                if (env.FindPlayer(payer.Entity) is not { } live || env.BaseOf(ledger.Entity) is not { } currentHome)
                    return Notice(StockStatus.OpenLedger);
                var liveNet = CrossBaseNetwork.Resolve(env, ledger, currentHome, live, true, ReadBindings(env, ledger), LedgerRules.MaxBaseLinks);
                if (eligible.Count(c => Inspect(env, c) is { } target && env.BaseOf(target.Entity) is { } b &&
                        SameSide(c, currentHome, b) && liveNet.Reaches(b, target.Position, null)) <= moved + plan.FromSpare) break;
            }
            // Read the stack again right before each move: it may have changed during the previous one.
            if (payer.Backpack(env)?.FirstOrDefault(slot => LedgerPages.IsPage(slot, payer.Page.Id)) is not { } source ||
                env.ReadInventory(ledger.Entity)?.Slots.FirstOrDefault(slot => slot.Slot == custody.Slot) is not { } target ||
                !(target.IsEmpty || LedgerPages.IsPage(target, payer.Page.Id)))
                break;
            int count = Math.Min(source.Count, plan.Take - moved);
            var result = env.CheckedMovesAvailable
                ? await env.MoveChecked(payer.Entity, source, ledger.Entity, count, target)
                : await env.Move(payer.Entity, source.Slot, ledger.Entity, count, toSlot: custody.Slot);
            moved += Math.Max(0, result.Done);
            if (!result.Succeeded || result.Done == 0)
                refused = result.Status is ItemsStatus.Unavailable or ItemsStatus.Dropped ? StockStatus.Unavailable : StockStatus.MoveRefused;
            if (!result.Succeeded || result.Done < count) break;
            if (Inspect(env, ledgerWitness) is null) break;
        }

        // The pages that arrived are in the ledger now. Re-verify live player permissions, bases, and reach after the await
        // before writing any binding; a chest whose base became inaccessible or went away meanwhile is never bound.
        if (!payer.Current || Inspect(env, ledgerWitness) is not { } after || env.BaseOf(after.Entity) is not { } afterHome ||
            !BaseAnchor.SameBaseByAltar(afterHome, home))
            return Notice(StockStatus.OpenLedger);

        LedgerPlayer? afterPlayer = null;
        if (payer.Player is { } beforePlayer)
        {
            if (env.FindPlayer(payer.Entity) is not { InGame: true, PermissionsKnown: true } currentPlayer ||
                currentPlayer.Handle != beforePlayer.Handle ||
                !currentPlayer.Can(PlayerPermissions.AccessInventories) ||
                !currentPlayer.Can(PlayerPermissions.EditBase) ||
                !Near(env, payer.Entity, after.Position) ||
                env.BaseOf(payer.Entity) is not { } playerHome ||
                !BaseAnchor.SameBaseByAltar(playerHome, afterHome))
            {
                return Notice(StockStatus.AccessDenied);
            }
            afterPlayer = currentPlayer;
        }

        bindings = ReadBindings(env, after);
        if (ReadCustody(env, after.Entity, payer.Page, bindings) is not { } paid) return Notice(StockStatus.Unavailable);
        int available = paid.Spare;
        int bound = 0;

        CrossBaseNetwork? afterNet = null;
        LedgerReach afterReach;
        if (afterPlayer is { } currentReader)
        {
            afterNet = CrossBaseNetwork.Resolve(env, after, afterHome, currentReader, requireEdit: true, bindings, LedgerRules.MaxBaseLinks);
            afterReach = afterNet.Reach;
        }
        else
        {
            afterReach = LedgerReach.Read(env, after.Position, afterHome);
        }

        try
        {
            foreach (var candidate in eligible)
            {
                if (available <= 0) break;
                if (Inspect(env, candidate) is not { } target || !afterReach.Covers(target.Position) ||
                    env.BaseOf(target.Entity) is not { } targetBase || !SameSide(candidate, afterHome, targetBase)) continue;
                bool ok = afterNet is not null
                    ? afterNet.IsBaseAllowed(targetBase.Id)
                    : BaseAnchor.SameBaseByAltar(targetBase, afterHome);
                if (!ok) continue;
                var remoteAnchor = BaseAnchor.SameBaseByAltar(targetBase, afterHome) ? null : BaseAnchor.From(targetBase);
                if (Bind(env, after, target, paid: true, remoteAnchor) != StockStatus.Bound) continue;
                bound++;
                available--;
            }
        }
        finally
        {
            // A write can also fail after some bindings have committed. Refund only new,
            // unspent pages, checking the ledger's actual spare count and the original visit.
            int unusedTaken = Math.Max(0, moved - Math.Max(0, bound - plan.FromSpare));
            if (unusedTaken > 0 && afterPlayer is not null)
                await TryRefundUnusedPages(env, payer, after, unusedTaken);
        }

        int skipped = candidates.Length - bound;
        if (bound == 0) return Notice(LedgerPages.NothingBound(plan, moved, refused)) with { Skipped = skipped };
        return Notice(StockStatus.Ready) with { Bound = bound, Skipped = skipped };
    }

    // Best-effort rollback of newly moved pages when a cross-base candidate lost access/reach during the await.
    // Any page that cannot be returned immediately remains safely inside the ledger as a spare page (never lost).
    private static async Task TryRefundUnusedPages(ILedgerEnvironment env, PagePayer payer, EntityInfo ledger, int count)
    {
        if (count <= 0 || !payer.Current) return;
        try
        {
            var bindings = ReadBindings(env, ledger);
            if (ReadCustody(env, ledger.Entity, payer.Page, bindings) is not { } custody || custody.Spare <= 0) return;
            int toReturn = Math.Min(count, custody.Spare);
            if (payer.Backpack(env) is not { } bag ||
                LedgerPages.Room(bag, payer.Page.Id, StackSize(payer.Page)) < 1) return;
            int returned = 0;
            for (int attempt = 0; attempt < 8 && returned < toReturn && payer.Current; attempt++)
            {
                if (env.ReadInventory(ledger.Entity)?.Slots.LastOrDefault(slot => slot.Category == InventoryCategory.Generic &&
                        LedgerPages.IsPage(slot, payer.Page.Id)) is not { } source) break;
                int step = Math.Min(source.Count, toReturn - returned);
                var result = env.CheckedMovesAvailable
                    ? await env.MoveChecked(ledger.Entity, source, payer.Entity, step)
                    : await env.Move(ledger.Entity, source.Slot, payer.Entity, step);
                returned += Math.Max(0, result.Done);
                if (!result.Succeeded || result.Done == 0) break;
            }
        }
        catch (KilnUnavailableException) { }
    }

    // Removes the binding first, then moves its page to the unbinder. A paid binding is refused while the page
    // would not fit; a page the backpack refuses in the meantime stays in the ledger as a spare page.
    private static async Task<StockSnapshot> Unbind(ILedgerEnvironment env, PagePayer payer, Witness ledgerWitness,
        Guid binding, uint number)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(number, status);
        if (Inspect(env, ledgerWitness) is not { } ledger) return Notice(StockStatus.OpenLedger);
        var bindings = ReadBindings(env, ledger);
        if (bindings?.Chests.FirstOrDefault(chest => chest.Id == binding) is not { } link)
            return Notice(StockStatus.Ready);
        if (ReadCustody(env, ledger.Entity, payer.Page, bindings) is not { } custody || payer.Backpack(env) is not { } bag)
            return Notice(StockStatus.Unavailable);
        var refund = LedgerPages.PlanUnbind(link.Paid, custody,
            LedgerPages.HasRoom(bag, payer.Page.Id, StackSize(payer.Page)));
        if (refund == PageRefund.NoRoom) return Notice(StockStatus.PageRoom);

        var updated = CloneBindings(bindings, ledger);
        updated.Chests.RemoveAll(c => c.Id == binding);
        env.SetEntityData(ledger.Entity, BindingsKey, updated);
        if (refund == PageRefund.Returned)
        {
            refund = PageRefund.Kept;
            if (env.ReadInventory(ledger.Entity)?.Slots.FirstOrDefault(slot => LedgerPages.IsPage(slot, payer.Page.Id)) is { } source)
            {
                var result = env.CheckedMovesAvailable
                    ? await env.MoveChecked(ledger.Entity, source, payer.Entity, 1)
                    : await env.Move(ledger.Entity, source.Slot, payer.Entity, 1);
                if (result.Done >= 1) refund = PageRefund.Returned;
            }
        }
        return Notice(StockStatus.Unbound) with { Refund = refund };
    }

    // Unbind all (0.6.0): removes every binding, then returns one page for each paid one, as single unbinds do. It is
    // refused while the backpack has no room for all of those pages; a page the backpack refuses in the meantime stays in
    // the ledger as a spare page (Take back returns it). Pages beyond the paid bindings were spares already and stay.
    private static async Task<StockSnapshot> UnbindAll(ILedgerEnvironment env, PagePayer payer, Witness ledgerWitness, uint number)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(number, status);
        if (Inspect(env, ledgerWitness) is not { } ledger) return Notice(StockStatus.OpenLedger);
        var bindings = ReadBindings(env, ledger);
        if (bindings is not { Chests.Count: > 0 }) return Notice(StockStatus.UnboundAll);
        if (ReadCustody(env, ledger.Entity, payer.Page, bindings) is not { } custody || payer.Backpack(env) is not { } bag)
            return Notice(StockStatus.Unavailable);
        int chests = bindings.Chests.Count;
        int owed = Math.Min(LedgerPages.PaidCount(bindings), custody.Held);
        if (LedgerPages.Room(bag, payer.Page.Id, StackSize(payer.Page)) < owed)
            return Notice(StockStatus.PageRoom) with { Skipped = Math.Min(owed, StockSnapshot.MaxBindings) };

        var updated = CloneBindings(bindings, ledger);
        updated.Chests.Clear();
        env.SetEntityData(ledger.Entity, BindingsKey, updated);
        int returned = 0;
        for (int attempt = 0; attempt < 16 && returned < owed && payer.Current; attempt++)
        {
            if (env.ReadInventory(ledger.Entity)?.Slots.LastOrDefault(slot => slot.Category == InventoryCategory.Generic &&
                    LedgerPages.IsPage(slot, payer.Page.Id)) is not { } source) break;
            int count = Math.Min(source.Count, owed - returned);
            var result = env.CheckedMovesAvailable
                ? await env.MoveChecked(ledger.Entity, source, payer.Entity, count)
                : await env.Move(ledger.Entity, source.Slot, payer.Entity, count);
            returned += Math.Max(0, result.Done);
            if (!result.Succeeded || result.Done == 0) break;
        }
        return Notice(StockStatus.UnboundAll) with { Bound = chests, Moved = returned, Skipped = owed - returned };
    }

    // Returns spare pages and anything else kept in the ledger's own inventory (items from versions before 0.4).
    // The pages that pay for current bindings stay.
    private static async Task<StockSnapshot> TakeBack(ILedgerEnvironment env, PagePayer payer, Witness ledgerWitness, uint number)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(number, status);
        int moved = 0;
        var refused = StockStatus.NoMove;
        for (int attempt = 0; attempt < 64; attempt++)
        {
            if (!payer.Current || Inspect(env, ledgerWitness) is not { } ledger) return Notice(StockStatus.OpenLedger) with { Moved = moved };
            var bindings = ReadBindings(env, ledger);
            if (env.ReadInventory(ledger.Entity) is not { Initialized: true } inventory ||
                ReadCustody(env, ledger.Entity, payer.Page, bindings) is not { } custody)
                return Notice(StockStatus.Unavailable) with { Moved = moved };
            var stored = inventory.Slots.FirstOrDefault(slot => slot.Category == InventoryCategory.Generic &&
                !slot.IsEmpty && slot.Count > 0 && !LedgerPages.IsPage(slot, payer.Page.Id));
            var spare = custody.Spare > 0
                ? inventory.Slots.LastOrDefault(slot => slot.Category == InventoryCategory.Generic && LedgerPages.IsPage(slot, payer.Page.Id))
                : null;
            var source = stored ?? spare;
            if (source is null) break;
            int count = stored is not null ? source.Count : Math.Min(source.Count, custody.Spare);
            var result = env.CheckedMovesAvailable
                ? await env.MoveChecked(ledger.Entity, source, payer.Entity, count)
                : await env.Move(ledger.Entity, source.Slot, payer.Entity, count);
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
        BindChests(KilnLedgerEnvironment.Instance, new(payer, page), WitnessOf(ledger), chests.Select(WitnessOf).ToArray(), 1);
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("kiln.items")]
    [RequiresCapability("items.move")]
    [RequiresCapability("stations.read")]
    internal static Task<StockSnapshot> LabUnbind(EntityId payer, ItemInfo page, EntityInfo ledger, Guid binding) =>
        Unbind(KilnLedgerEnvironment.Instance, new(payer, page), WitnessOf(ledger), binding, 1);
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("kiln.items")]
    [RequiresCapability("items.move")]
    [RequiresCapability("stations.read")]
    internal static Task<StockSnapshot> LabTakeBack(EntityId payer, ItemInfo page, EntityInfo ledger) =>
        TakeBack(KilnLedgerEnvironment.Instance, new(payer, page), WitnessOf(ledger), 1);
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("kiln.items")]
    [RequiresCapability("items.move")]
    [RequiresCapability("stations.read")]
    internal static Task<StockSnapshot> LabUnbindAll(EntityId payer, ItemInfo page, EntityInfo ledger) =>
        UnbindAll(KilnLedgerEnvironment.Instance, new(payer, page), WitnessOf(ledger), 1);
    private static Witness WitnessOf(EntityInfo info) => new(info.Entity, info.Template!.Value, info.SpawnTime, info.Position,
        Capabilities.Is("identity.entities") ? EntityRef.Of(info.Entity) : default);
#endif
}
