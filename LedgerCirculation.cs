using System.Text;
using Kiln;

namespace KilnStorageTerminal;

internal sealed partial class LedgerCirculation
{
    internal const string LedgerTemplate = "kiln-storage-terminal.flamebound-ledger.prop";
    internal const string LedgerItem = "kiln-storage-terminal.flamebound-ledger";
    internal const string BindingsKey = "flamebound-ledger.bindings";
    internal const string ChestKey = "flamebound-ledger.chest";

    // Placed storage chest templates in the game catalog, including two legacy wooden chests.
    // Base crafting stock also includes refilling fruit trees, so membership alone is insufficient.
    private static readonly Dictionary<Guid, string> ChestTemplates = new()
    {
        [new("669facd1-dc9a-41ab-8fa5-6b9f98c6a382")] = "Tiny Chest",
        [new("65baa890-022a-454b-9cb7-b92cb8c06cd4")] = "Small Chest",
        [new("b0dd7d8a-1e69-4518-b52f-e94cfa769ebc")] = "Medium Chest",
        [new("d47db835-fe54-44fd-b5b3-d6c340673c41")] = "Wooden Chest",
        [new("bdebd6a9-9e59-4c65-b056-ad0070db97dc")] = "Large Chest",
        [new("fae7a62e-bc70-4d64-b55a-8d222c152f3a")] = "Huge Chest",
        [new("0c667e7e-0fbd-4cb9-b58d-c3a20df7eaec")] = "Silver Chest",
        [new("6649c0b7-d515-499e-9f16-a86f7ceb5e17")] = "Small Wooden Chest",
        [new("830be430-bb68-49b4-86d1-e546a25c99ac")] = "Large Wooden Chest",
        [new("955ba32f-08ea-414d-bd98-ac75990aef04")] = "Small Magic Chest",
        [new("35258d2b-393e-4d04-9392-bd990be5ae61")] = "Medium Magic Chest",
        [new("439225f1-191d-415c-a335-013419b202e7")] = "Large Magic Chest",
        [new("bc9da485-1665-46fa-aa45-c40911719925")] = "Huge Magic Chest",
        [new("bc834cbd-58f1-494a-97fb-0dc0248eb738")] = "Enormous Magic Chest",
    };

    internal sealed record ChestMark(Guid Id, long? SpawnTime, WorldPosition? Position = null);
    // Paid: one Ledger Page sits in the ledger for this binding. Bindings saved by 0.5.0 have no Paid field and
    // read as free ones. Nickname (0.8.1): the ledger's own name for the chest, none in older saves.
    internal sealed record ChestBinding(Guid Id, Guid Template, string Name, bool Paid = false, string? Nickname = null);
    internal sealed record LedgerBindings(long? SpawnTime, List<ChestBinding> Chests, WorldPosition? Position = null);
    private sealed record Witness(EntityId Entity, Guid Template, long? SpawnTime, WorldPosition Position, EntityRef Reference);
    private sealed class Visit
    {
        public required uint PlayerHandle { get; init; }
        public required Witness Ledger { get; init; }
        public Guid Token { get; } = Guid.NewGuid();
        public bool AtLedger = true;
        public uint? LastNumber;
        public uint? LastRangeNumber;
        public (uint Number, BaseId Base)? Survey;
        public long NextRange;
        public long NextRead;
        public long NextChange;
        public Witness[] Candidates = [];
    }

    private readonly Dictionary<EntityId, Visit> _visits = new();
    private readonly Dictionary<(EntityId Entity, uint Handle), Visit> _moving = [];

    internal static bool IsStorageChest(Guid template) => ChestTemplates.ContainsKey(template);
    internal static bool IsLedger(EntityInfo info) =>
        string.Equals(info.TemplateName, LedgerTemplate, StringComparison.OrdinalIgnoreCase);

    internal LedgerOpened? Observe(EntityId who, EntityId host)
    {
        if (!who.IsPlayer || !Players.Available || !Spawn.Available ||
            Players.Find(who) is not { InGame: true } player) return null;

        _visits.TryGetValue(who, out var previous);
        if (previous is not null)
        {
            previous.AtLedger = false;
            previous.Candidates = [];
        }
        if (Spawn.Inspect(host) is not { Template: { } template } info || !IsLedger(info)) return null;

        var reference = Capabilities.Is("identity.entities") ? EntityRef.Of(host) : default;
        var witness = new Witness(host, template, info.SpawnTime, info.Position, reference);
        var visit = new Visit { Ledger = witness, PlayerHandle = player.Handle };
        if (previous?.PlayerHandle == player.Handle)
        {
            visit.NextRange = previous.NextRange;
            visit.NextRead = previous.NextRead;
            visit.NextChange = previous.NextChange;
        }
        _visits[who] = visit;
        return new(host, visit.Token);
    }

    internal void Forget(EntityId player) => _visits.Remove(player);
    internal void Clear()
    {
        _visits.Clear();
        _moving.Clear();
        _ledgersBusy.Clear();
    }

    internal LedgerRangeSnapshot ReadRange(EntityId sender, LedgerRangeRequest request)
    {
        var status = SurveyAccess(sender, request, begin: true, out var position, out var home);
        if (home is null) return LedgerRangeSnapshot.Notice(request.Number, status);
        var reach = LedgerReach.Read(position, home);
        return new(request.Number, StockStatus.Ready, reach.Centers.ToArray()) { ChestRadius = reach.ChestRadius };
    }

    // Terrain collection can span frames. Verify the reader again before returning the completed survey.
    internal bool CanReadSurvey(EntityId sender, LedgerRangeRequest request) =>
        SurveyAccess(sender, request, begin: false, out _, out _) == StockStatus.Ready;

    private StockStatus SurveyAccess(EntityId sender, LedgerRangeRequest request, bool begin,
        out WorldPosition position, out BaseInfo? home)
    {
        position = default;
        home = null;
        try
        {
            if (!sender.IsPlayer) return StockStatus.AccessDenied;
            if (!Players.Available) return StockStatus.Unavailable;
            if (Players.Find(sender) is not { InGame: true, PermissionsKnown: true } player ||
                !player.Can(PlayerPermissions.AccessInventories)) return StockStatus.AccessDenied;
            if (!_visits.TryGetValue(sender, out var visit) || !visit.AtLedger ||
                visit.PlayerHandle != player.Handle || visit.Token != request.Visit || visit.Ledger.Entity != request.Ledger)
                return StockStatus.OpenLedger;

            if (begin)
            {
                var now = Environment.TickCount64;
                if (visit.LastRangeNumber is { } last && unchecked((int)(request.Number - last)) <= 0)
                    return StockStatus.Busy;
                visit.LastRangeNumber = request.Number;
                if (now < visit.NextRange) return StockStatus.Busy;
                visit.NextRange = now + 500;
            }

            if (!Spawn.Available || !World.Available || !Bases.Available) return StockStatus.Unavailable;
            if (Inspect(visit.Ledger) is not { } ledger || !Near(sender, ledger.Position))
                return StockStatus.OpenLedger;
            var currentBase = Bases.Of(ledger.Entity);
            if (currentBase is null || Bases.Of(sender)?.Id != currentBase.Id) return StockStatus.OutsideBase;
            var survey = (request.Number, currentBase.Id);
            if (begin) visit.Survey = survey;
            else if (visit.Survey != survey) return StockStatus.OpenLedger;
            position = ledger.Position;
            home = currentBase;
            return StockStatus.Ready;
        }
        catch (KilnUnavailableException) { return StockStatus.Unavailable; }
    }

    internal StockSnapshot Handle(EntityId sender, LedgerRequest request, int byteLimit)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(request.Number, status);
        try
        {
            if (!sender.IsPlayer) return Notice(StockStatus.AccessDenied);
            if (!Players.Available) return Notice(StockStatus.Unavailable);
            if (Players.Find(sender) is not { InGame: true, PermissionsKnown: true } player ||
                !player.Can(PlayerPermissions.AccessInventories))
                return Notice(StockStatus.AccessDenied);
            bool canBind = player.Can(PlayerPermissions.EditBase);
            if (!_visits.TryGetValue(sender, out var visit) || visit.PlayerHandle != player.Handle ||
                visit.Ledger.Entity != request.Ledger || visit.Token != request.Visit)
                return Notice(StockStatus.OpenLedger);
            if (visit.LastNumber is { } last && unchecked((int)(request.Number - last)) <= 0)
                return Notice(StockStatus.Busy);
            visit.LastNumber = request.Number;
            if (request.Action is not (LedgerAction.Read or LedgerAction.ScanNearby)) return Notice(StockStatus.AccessDenied);
            if (request.Action != LedgerAction.Read && !canBind) return Notice(StockStatus.AccessDenied);
            var now = Environment.TickCount64;
            if (request.Action == LedgerAction.Read)
            {
                if (now < visit.NextRead) return Notice(StockStatus.Busy);
                visit.NextRead = now + 350;
            }
            else
            {
                if (now < visit.NextChange || _moving.ContainsKey((sender, player.Handle))) return Notice(StockStatus.Busy);
                visit.NextChange = now + 250;
            }
            if (!Spawn.Available || !World.Available || !Items.Available ||
                !Bases.Available || !EntityData.Available || !Saves.WorldDataReady)
                return Notice(StockStatus.Unavailable);
            if (Inspect(visit.Ledger) is not { } ledger) return Notice(StockStatus.OpenLedger);
            var home = Bases.Of(request.Ledger);
            if (home is null || Bases.Of(sender)?.Id != home.Id) return Notice(StockStatus.OutsideBase);
            if (!EntityData.IsPersistent(request.Ledger)) return Notice(StockStatus.Unavailable);

            if (!visit.AtLedger || !Near(sender, ledger.Position)) return Notice(StockStatus.OpenLedger);

            var bindings = ReadBindings(ledger);
            var reach = LedgerReach.Read(ledger.Position, home);
            var pages = canBind ? CountPages(sender, ledger, bindings) : default;
            if (request.Action == LedgerAction.ScanNearby)
                return ScanNearby(request.Number, ledger, home.Id, bindings, visit, byteLimit, reach) with { Pages = pages };
            return Snapshot(request.Number, byteLimit, home.Id, bindings, canBind, reach: reach, view: request.Binding) with { Pages = pages };
        }
        catch (KilnUnavailableException) { return Notice(StockStatus.Unavailable); }
        catch (InvalidDataException) { return Notice(StockStatus.Unavailable); }
    }

    private static StockSnapshot ScanNearby(uint number, EntityInfo ledger, BaseId home, LedgerBindings? bindings,
        Visit visit, int byteLimit, LedgerReach reach)
    {
        if (!Capabilities.Is("stations.read") || !Capabilities.Is(Items.InventoryKindsCapability) ||
            !Items.Available || !Spawn.Available || !Capabilities.Is("kiln.saves"))
            return StockSnapshot.Notice(number, StockStatus.Unavailable);

        var bound = bindings?.Chests.Select(chest => chest.Id).ToHashSet() ?? [];
        // Chests carrying a neighbour's mark after a restart give it back first, whichever ledger binds it: a bound chest
        // is then not offered again, and binding a chest cannot write its own mark over another chest's.
        RehomeMarks();
        var limit = LedgerRules.MaxBindings - bound.Count;
        if (limit <= 0) return StockSnapshot.Notice(number, StockStatus.Full);
        var candidates = new List<(EntityInfo Info, double Distance, string Name)>();
        foreach (var entity in Bases.Chests(home))
        {
            if (Spawn.Inspect(entity) is not { Template: { } template } chest ||
                !ChestTemplates.TryGetValue(template, out var kind) || !EntityData.IsPersistent(entity) ||
                !reach.Covers(chest.Position)) continue;
            if (EntityData.TryGet<ChestMark>(entity, ChestKey, out var mark) && bound.Contains(mark.Id) &&
                SamePlacement(mark.SpawnTime, mark.Position, chest)) continue;
            if (Items.Read(entity) is not { Initialized: true, IsPlayer: false, IsNpc: false }) continue;
            var name = Items.ContainerNamesAvailable ? Items.ContainerName(entity) : null;
            candidates.Add((chest, chest.Position.DistanceTo(ledger.Position),
                LedgerWire.FitName(string.IsNullOrWhiteSpace(name) ? kind : name, StockSnapshot.MaxNameBytes)));
        }

        var rows = new List<NearbyRow>();
        var witnesses = new List<Witness>();
        int bytes = StockSnapshot.HeaderBytes;
        foreach (var candidate in candidates.OrderBy(chest => chest.Distance).ThenBy(chest => chest.Info.Entity.Value).Take(limit))
        {
            bytes += 7 + Encoding.UTF8.GetByteCount(candidate.Name);
            if (bytes > (byteLimit & ~3)) break;
            var info = candidate.Info;
            var stamp = Capabilities.Is("identity.entities") ? EntityRef.Of(info.Entity) : default;
            witnesses.Add(new(info.Entity, info.Template!.Value, info.SpawnTime, info.Position, stamp));
            rows.Add(new(info.Entity, candidate.Name, (ushort)Math.Round(candidate.Distance * 10)));
        }
        visit.Candidates = witnesses.ToArray();
        return StockSnapshot.Notice(number, StockStatus.Nearby) with
        {
            Candidates = rows.ToArray(), Relays = reach.RelayCount, Reach = reach.ChestRadius
        };
    }

    internal async Task<StockSnapshot> Transfer(EntityId sender, LedgerRequest request, int byteLimit)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(request.Number, status);
        if (!sender.IsPlayer || !Players.Available ||
            request.Action is not (LedgerAction.TakeChest or LedgerAction.QuickStack))
            return Notice(StockStatus.AccessDenied);
        if (_visits.GetValueOrDefault(sender) is not { } visit || visit.Token != request.Visit ||
            visit.Ledger.Entity != request.Ledger || !visit.AtLedger)
            return Notice(StockStatus.OpenLedger);
        var mover = (sender, visit.PlayerHandle);
        var now = Environment.TickCount64;
        if (visit.LastNumber is { } last && unchecked((int)(request.Number - last)) <= 0)
            return Notice(StockStatus.Busy);
        visit.LastNumber = request.Number;
        if (_moving.ContainsKey(mover) || now < visit.NextChange) return Notice(StockStatus.Busy);
        visit.NextChange = now + 350;

        try
        {
            if (Players.Find(sender) is not { InGame: true, PermissionsKnown: true } player ||
                visit.PlayerHandle != player.Handle || !player.Can(PlayerPermissions.AccessInventories))
                return Notice(StockStatus.AccessDenied);
            if (!Items.MovesAvailable || !EntityData.Available || !Spawn.Available || !World.Available || !Bases.Available ||
                !Saves.WorldDataReady)
                return Notice(StockStatus.Unavailable);
            if (Inspect(visit.Ledger) is not { } ledger || !Near(sender, ledger.Position))
                return Notice(StockStatus.OpenLedger);
            if (Bases.Of(ledger.Entity) is not { } home || Bases.Of(sender)?.Id != home.Id)
                return Notice(StockStatus.OutsideBase);
            if (ReadBindings(ledger) is not { } bindings ||
                bindings.Chests.FirstOrDefault(chest => chest.Id == request.Binding) is not { } binding)
                return Notice(StockStatus.OpenOrdinaryChest);
            var reach = LedgerReach.Read(ledger.Position, home);
            var target = Resolve(binding, home.Id, reach);
            if (target.IsNone) return Notice(StockStatus.OpenOrdinaryChest);

            _moving.Add(mover, visit);
            MoveResult result;
            try
            {
                result = request.Action == LedgerAction.TakeChest
                    ? await Items.MoveAll(target, sender)
                    : await Items.QuickStack(sender, target);
            }
            finally
            {
                if (ReferenceEquals(_moving.GetValueOrDefault(mover), visit)) _moving.Remove(mover);
            }
            // The game completes the transaction on a later step. Validate this reader again
            // before returning a new inventory snapshot.
            if (!ReferenceEquals(visit, _visits.GetValueOrDefault(sender)) || !visit.AtLedger ||
                Inspect(visit.Ledger) is not { } current || !Near(sender, current.Position))
                return Notice(StockStatus.OpenLedger);
            if (Players.Find(sender) is not { InGame: true, PermissionsKnown: true } reader ||
                visit.PlayerHandle != reader.Handle || !reader.Can(PlayerPermissions.AccessInventories))
                return Notice(StockStatus.AccessDenied);
            var currentHome = Bases.Of(current.Entity);
            if (currentHome is null || currentHome.Id != home.Id || Bases.Of(sender)?.Id != currentHome.Id)
                return Notice(StockStatus.OutsideBase);
            if (result.Status is ItemsStatus.Unavailable or ItemsStatus.Dropped)
                return Notice(StockStatus.Unavailable);
            if (result.Status == ItemsStatus.NoInventory) return Notice(StockStatus.OpenOrdinaryChest);
            if (result.Canceled || (!result.Succeeded && result.Status != ItemsStatus.NoRoom))
                return Notice(StockStatus.MoveRefused);
            var status = result.Done > 0 ? StockStatus.Moved : StockStatus.NoMove;
            var links = ReadBindings(current);
            bool canBind = reader.Can(PlayerPermissions.EditBase);
            return Snapshot(request.Number, byteLimit, currentHome.Id, links, canBind, status,
                LedgerReach.Read(current.Position, currentHome), request.Binding)
                with { Moved = result.Done, Pages = canBind ? CountPages(sender, current, links) : default };
        }
        catch (KilnUnavailableException) { return Notice(StockStatus.Unavailable); }
        catch (InvalidDataException) { return Notice(StockStatus.Unavailable); }
    }

    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("spawn.entities")]
    [RequiresCapability("stations.read")]
    private static EntityId Resolve(ChestBinding binding, BaseId home, LedgerReach reach) =>
        FindPlaced(new(null, [binding])).TryGetValue(binding.Id, out var chest) && reach.Covers(chest.Info.Position) &&
        Bases.Of(chest.Entity)?.Id == home ? chest.Entity : default;

    // SpawnTime is present on newly placed props and normally absent on restored ones.
    // This prevents a fresh placement from inheriting a live attachment with a reused entity number.
    internal static bool SamePlacement(long? savedTime, WorldPosition? savedPosition, EntityInfo live) =>
        (live.SpawnTime is null || live.SpawnTime == savedTime) &&
        (savedPosition is null || savedPosition.Value.DistanceTo(live.Position) <= 0.02);

    private static EntityInfo? Inspect(Witness witness)
    {
        if (witness.Reference.HasSerial && !witness.Reference.IsAlive) return null;
        var info = Spawn.Inspect(witness.Entity);
        return info is not null && info.Template == witness.Template && info.SpawnTime == witness.SpawnTime &&
            witness.Position.DistanceTo(info.Position) <= 0.02 ? info : null;
    }

    private static bool Near(EntityId player, WorldPosition at) =>
        World.Position(player) is { } position && position.DistanceTo(at) <= 8;

    [RequiresCapability("kiln.saves")]
    internal static LedgerBindings? ReadBindings(EntityInfo ledger)
    {
        if (!EntityData.TryGet<LedgerBindings>(ledger.Entity, BindingsKey, out var stored) ||
            !SamePlacement(stored.SpawnTime, stored.Position, ledger)) return null;
        if (stored.Chests is null || stored.Chests.Count > StockSnapshot.MaxBindings ||
            stored.Chests.Any(link => link is null || link.Id == Guid.Empty || string.IsNullOrWhiteSpace(link.Name) ||
                Encoding.UTF8.GetByteCount(link.Name) > StockSnapshot.MaxNameBytes ||
                link.Nickname is { } nickname && (nickname.Length == 0 || LedgerNames.Nickname(nickname) != nickname)) ||
            stored.Chests.DistinctBy(link => link.Id).Count() != stored.Chests.Count)
            throw new InvalidDataException("Invalid chest bindings on the Flamebound Ledger.");
        return stored;
    }

    // Checks a chest for a new binding without writing anything. The mark is the chest's existing identity, if any.
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.items")]
    internal static StockStatus CanBind(LedgerBindings? links, EntityInfo chest, out ChestMark? mark)
    {
        mark = null;
        if (chest.Template is not { } template || !ChestTemplates.ContainsKey(template) ||
            !EntityData.IsPersistent(chest.Entity) || Items.Read(chest.Entity) is not { Initialized: true, IsPlayer: false, IsNpc: false })
            return StockStatus.OpenOrdinaryChest;
        if (EntityData.TryGet<ChestMark>(chest.Entity, ChestKey, out var existing) &&
            existing.Id != Guid.Empty && SamePlacement(existing.SpawnTime, existing.Position, chest))
        {
            if (links?.Chests.Any(link => link.Id == existing.Id) == true) return StockStatus.AlreadyBound;
            mark = existing;
        }
        return (links?.Chests.Count ?? 0) >= LedgerRules.MaxBindings ? StockStatus.Full : StockStatus.Ready;
    }

    // Writes one binding. Paid bindings are written only after their page is in the ledger (LedgerPages).
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.items")]
    internal static StockStatus Bind(EntityInfo ledger, EntityInfo chest, bool paid = false)
    {
        var links = ReadBindings(ledger) ?? new(ledger.SpawnTime, [], ledger.Position);
        var check = CanBind(links, chest, out var mark);
        if (check != StockStatus.Ready) return check;

        var template = chest.Template!.Value;
        var name = Items.ContainerNamesAvailable ? Items.ContainerName(chest.Entity) : null;
        if (string.IsNullOrWhiteSpace(name)) name = ChestTemplates[template];
        var bound = LedgerWire.FitName(name, StockSnapshot.MaxNameBytes);
        if (mark is null)
        {
            mark = new(Guid.NewGuid(), chest.SpawnTime, chest.Position);
            EntityData.Set(chest.Entity, ChestKey, mark);
        }
        links.Chests.Add(new(mark.Id, template, bound, paid));
        EntityData.Set(ledger.Entity, BindingsKey, links);
        return StockStatus.Bound;
    }

    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("kiln.items")]
    [RequiresCapability("spawn.entities")]
    [RequiresCapability("stations.read")]
    internal static StockSnapshot Snapshot(uint number, int byteLimit, BaseId home, LedgerBindings? links,
        bool canBind, StockStatus status = StockStatus.Ready, LedgerReach? reach = null, Guid view = default)
    {
        var counts = new Dictionary<ItemId, long>();
        if (links is null || links.Chests.Count == 0)
            return StockSnapshot.FromStock(number, counts, byteLimit, [], canBind, status) with
            {
                Relays = reach?.RelayCount ?? 0, Reach = reach?.ChestRadius ?? LedgerRules.ChestReach
            };

        var seen = new Dictionary<Guid, string>();
        var singles = new HashSet<ItemId>();
        var looks = new Dictionary<ItemId, ItemLook>();
        ChestView? chest = null;
        // Chests that are still placed where they were bound, in reach or not. A binding whose chest is not among them
        // was picked up or destroyed (a chest placed again is a new placement): it shows as missing, not out of reach.
        var placed = FindPlaced(links);
        foreach (var (id, (entity, info)) in placed)
        {
            if (Bases.Of(entity)?.Id != home || reach?.Covers(info.Position) == false ||
                Items.Read(entity) is not { Initialized: true, IsPlayer: false, IsNpc: false } inventory)
                continue;
            var name = Items.ContainerNamesAvailable ? Items.ContainerName(entity) : null;
            seen.Add(id, LedgerWire.FitName(string.IsNullOrWhiteSpace(name) ? ChestTemplates[info.Template!.Value] : name, StockSnapshot.MaxNameBytes));
            AddStacks(counts, inventory.Slots, singles, looks, ItemLook.Catalog);
            if (id == view) chest = ChestView.Of(id, inventory.Slots, LedgerItemFaces.Shown, ItemLook.Catalog);
        }
        var rows = links.Chests.Select(link => new BindingRow(link.Id, seen.GetValueOrDefault(link.Id, link.Name),
            seen.ContainsKey(link.Id), link.Paid, Missing: !placed.ContainsKey(link.Id), link.Nickname ?? "")).ToArray();
        return StockSnapshot.FromStock(number, counts, byteLimit, rows, canBind, status, LedgerItemFaces.Shown, chest, singles, looks) with
        {
            Relays = reach?.RelayCount ?? 0, Reach = reach?.ChestRadius ?? LedgerRules.ChestReach
        };
    }

    /// <summary>Where the server's log goes (the mod sets it at load; tests leave it null).</summary>
    internal static Logger? Log;

    /// <summary>Each binding's chest that still stands where it was bound (in reach or not), by binding id. A bound chest
    /// that came back from a restart with a neighbour's mark gets its own mark back first (<see cref="RehomeMarks"/>).</summary>
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("spawn.entities")]
    internal static Dictionary<Guid, (EntityId Entity, EntityInfo Info)> FindPlaced(LedgerBindings links)
    {
        var placed = Placed(links);
        if (placed.Count < links.Chests.Count && RehomeMarks() > 0) placed = Placed(links);
        return placed;
    }

    // Kiln.Saves hands a prop's saved data only to a loaded entity of its template within this distance of where it was
    // saved (EntityTable.StaticRadius); 5 cm more covers the rounding of saved positions.
    private const double KilnMatchReach = 0.5 + 0.05;

    // After a restart Kiln.Saves gives a chest's saved data to a loaded chest of the same kind within 0.5 m of where it was
    // saved: on a read, the first such record it finds, not the nearest. Two chests of one kind side by side (a stacked or
    // packed storage wall) can so come back with each other's marks, and both bindings read as missing (Oryx593, 0.6.0).
    // A mark names the place its chest was bound at: each mark that does not match the chest carrying it, on a chest
    // within Kiln's 0.5 m of that place, goes to the one chest of that kind standing exactly there, unless that chest's
    // own mark matches it. A mark farther from its place did not come from a restart: Kiln keeps a chest's data on a
    // reused entity number of the same kind, so it rode along when its chest was picked up and placed elsewhere, and that
    // binding stays missing. Two chests at the place, or two different marks for one chest: nothing tells which is right,
    // so those marks stay where they are. Every mark is on its chest before any is taken off a neighbour, and a chest left
    // holding only a mark that moved loses it. A chest that gets its own mark back while holding another chest's mark that
    // has no chest to go to (picked up, or nothing tells which) loses that one: its binding could not be found either way.
    // Returns how many marks moved.
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("spawn.entities")]
    private static int RehomeMarks()
    {
        // Without the game's entity scan nothing can be looked up at a mark's place: readings go on as before 0.7.1.
        if (!Capabilities.Is("spawn.entities")) return 0;
        // Chests whose mark is not their own (any distance): a chest's own mark may be written over them. EntityData.Entities
        // lists live data only, so reading these claims no saved data that still waits for its chest.
        var foreign = new HashSet<EntityId>();
        var strays = new List<(EntityId Host, ChestMark Mark, Guid Template)>();
        foreach (var entity in EntityData.Entities)
        {
            if (!EntityData.TryGet<ChestMark>(entity, ChestKey, out var mark) ||
                Spawn.Inspect(entity) is not { Template: { } template } info || !IsStorageChest(template) ||
                SamePlacement(mark.SpawnTime, mark.Position, info)) continue;
            foreign.Add(entity);
            if (mark.Id != Guid.Empty && mark.Position is { } place && info.Position.DistanceTo(place) <= KilnMatchReach)
                strays.Add((entity, mark, template));
        }
        if (strays.Count == 0) return 0;

        var claims = new Dictionary<EntityId, List<(EntityId Host, ChestMark Mark)>>();
        foreach (var (host, mark, template) in strays)
        {
            EntityId home = default;
            int found = 0;
            foreach (var chest in Spawn.Find(template, mark.Position!.Value, 0.05, 4))
                if (chest != host && Spawn.Inspect(chest) is { Template: { } kind } info && kind == template &&
                    SamePlacement(mark.SpawnTime, mark.Position, info) && found++ == 0)
                    home = chest;
            if (found != 1) continue;
            // A chest with a mark of its own keeps it. So does one whose read just now claimed saved data still waiting
            // for its chest (Kiln.Saves FindOrMatch): that mark is another chest's, and a later reading puts it back.
            if (!foreign.Contains(home) && EntityData.TryGet<ChestMark>(home, ChestKey, out _)) continue;
            if (!claims.TryGetValue(home, out var claim)) claims[home] = claim = [];
            claim.Add((host, mark));
        }
        var moves = claims.Where(claim => claim.Value.Select(c => c.Mark.Id).Distinct().Count() == 1).ToList();
        if (moves.Count == 0) return 0;

        foreach (var (chest, claim) in moves) EntityData.Set(chest, ChestKey, claim[0].Mark);
        var homes = moves.Select(move => move.Key).ToHashSet();
        foreach (var (_, claim) in moves)
            foreach (var (host, _) in claim)
                if (!homes.Contains(host)) EntityData.Remove(host, ChestKey);
        Log?.Info($"Flamebound Ledger: {moves.Count} bound chest mark(s) were on a neighbouring chest of the same kind " +
            "(Kiln matched them there after a restart); each is back on the chest standing where it was bound.");
        return moves.Count;
    }

    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    private static Dictionary<Guid, (EntityId Entity, EntityInfo Info)> Placed(LedgerBindings links)
    {
        var targets = links.Chests.ToDictionary(link => link.Id);
        var placed = new Dictionary<Guid, (EntityId, EntityInfo)>();
        foreach (var entity in EntityData.Entities)
        {
            if (!EntityData.TryGet<ChestMark>(entity, ChestKey, out var mark) || !targets.TryGetValue(mark.Id, out var link) ||
                placed.ContainsKey(mark.Id) || Spawn.Inspect(entity) is not { Template: { } template } info ||
                link.Template != template || !IsStorageChest(template) || !SamePlacement(mark.SpawnTime, mark.Position, info))
                continue;
            placed.Add(mark.Id, (entity, info));
            if (placed.Count == targets.Count) break;
        }
        return placed;
    }

    // A slot the game keeps an old item id in at count 0 is empty (IsEmpty): never stock. singles: the items whose stacks are
    // single pieces (gear, tools, cans), which the reader's view draws without a count. looks (0.8.2): each item's category,
    // highest rarity and level range over its stacks, for the reader's tips and inspector.
    internal static void AddStacks(Dictionary<ItemId, long> counts, IEnumerable<InventorySlot> slots, ISet<ItemId>? singles = null,
        IDictionary<ItemId, ItemLook>? looks = null, Func<ItemId, ItemInfo?>? catalog = null)
    {
        foreach (var slot in slots)
        {
            if (slot.Category != InventoryCategory.Generic || slot.IsEmpty || slot.Count <= 0) continue;
            counts[slot.Item] = counts.GetValueOrDefault(slot.Item) + slot.Count;
            if ((SlotFlagsOf.Of(slot) & SlotFlags.Single) != 0) singles?.Add(slot.Item);
            if (looks is null) continue;
            var look = ItemLook.Of(slot, catalog);
            looks[slot.Item] = looks.TryGetValue(slot.Item, out var known) ? known.With(look) : look;
        }
    }
}
