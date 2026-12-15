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
    // Base (0.10.0): the remote Flame Altar base's permanent altar anchor when bound across bases (null for same-base/older saves).
    internal sealed record ChestBinding(Guid Id, Guid Template, string Name, bool Paid = false, string? Nickname = null,
        BaseAnchor? Base = null);
    internal sealed record LedgerBindings(long? SpawnTime, List<ChestBinding> Chests, WorldPosition? Position = null,
        List<CrossBaseLink>? Links = null);
    internal sealed record Witness(EntityId Entity, Guid Template, long? SpawnTime, WorldPosition Position,
        EntityRef Reference, BaseAnchor? ScannedBase = null);
    internal sealed record LinkCandidate(Guid TargetId, CrossBaseLinkKind Kind, BaseAnchor Base, Witness? Anchor,
        string DisplayName, bool Prepared);
    internal sealed record PendingLink(Guid Token, uint PlayerHandle, PlayerIdentity Identity, Witness SourceLedger,
        BaseAnchor SourceBase, long ExpiresAt);

    private sealed class Visit
    {
        public required uint PlayerHandle { get; init; }
        public required PlayerIdentity Reader { get; init; }
        public bool OwnedBy(LedgerPlayer player) => player.Handle == PlayerHandle &&
            (!Reader.IsKnown || Reader.Matches(PlayerIdentity.Of(player)));
        public required Witness Ledger { get; init; }
        public Guid Token { get; } = Guid.NewGuid();
        public bool AtLedger = true;
        public uint? LastNumber;
        public uint? LastRangeNumber;
        public (uint Number, BaseAnchor Base)? Survey;
        public WorldPosition[] SurveyCenters = [];
        public long NextRange;
        public long NextRead;
        public long NextChange;
        public BaseAnchor? ScannedHome;
        public Witness[] Candidates = [];
        public LinkCandidate[] LinkCandidates = [];
    }

    private readonly ILedgerEnvironment _env;
    private readonly Dictionary<EntityId, Visit> _visits = new();
    private readonly Dictionary<(EntityId Entity, uint Handle), Visit> _moving = [];
    private readonly Dictionary<EntityId, PendingLink> _pendingLinks = [];

    internal ILedgerEnvironment Env => _env;

    internal LedgerCirculation() : this(KilnLedgerEnvironment.Instance) { }
    internal LedgerCirculation(ILedgerEnvironment env) => _env = env ?? throw new ArgumentNullException(nameof(env));

    internal static bool IsStorageChest(Guid template) => ChestTemplates.ContainsKey(template);
    internal static bool IsLedger(EntityInfo info) =>
        string.Equals(info.TemplateName, LedgerTemplate, StringComparison.OrdinalIgnoreCase);

    internal LedgerOpened? Observe(EntityId who, EntityId host)
    {
        if (!who.IsPlayer || !_env.PlayersAvailable || !_env.SpawnAvailable ||
            _env.FindPlayer(who) is not { InGame: true } player) return null;

        _visits.TryGetValue(who, out var previous);
        if (previous is not null)
        {
            previous.AtLedger = false;
            previous.Candidates = [];
            previous.LinkCandidates = [];
        }
        if (_env.Inspect(host) is not { Template: { } template } info || !IsLedger(info)) return null;

        var reference = _env.EntityRefOf(host);
        var witness = new Witness(host, template, info.SpawnTime, info.Position, reference);
        var visit = new Visit { Ledger = witness, PlayerHandle = player.Handle, Reader = PlayerIdentity.Of(player) };
        if (previous?.PlayerHandle == player.Handle)
        {
            visit.NextRange = previous.NextRange;
            visit.NextRead = previous.NextRead;
            visit.NextChange = previous.NextChange;
        }
        _visits[who] = visit;
        return new(host, visit.Token);
    }

    internal void Forget(EntityId player)
    {
        _visits.Remove(player);
        _pendingLinks.Remove(player);
    }

    internal void Clear()
    {
        _visits.Clear();
        _moving.Clear();
        _ledgersBusy.Clear();
        _pendingLinks.Clear();
    }

    internal void OnBasesChanged()
    {
        if (!_env.BasesAvailable || _pendingLinks.Count == 0) return;
        try
        {
            var index = new LiveBaseIndex(_env.AllBases());
            var stale = _pendingLinks.Where(kv => !index.HasAnyLiveBase(kv.Value.SourceBase)).Select(kv => kv.Key).ToArray();
            foreach (var key in stale) _pendingLinks.Remove(key);
        }
        catch (KilnUnavailableException) { }
    }

    internal LedgerRangeSnapshot ReadRange(EntityId sender, LedgerRangeRequest request)
    {
        var status = SurveyAccess(sender, request, begin: true, out var ledger, out var home, out var reader);
        if (home is null || ledger is null) return LedgerRangeSnapshot.Notice(request.Number, status);
        var centers = SurveyCenters(ledger, home, reader, out int radius);
        _visits[sender].SurveyCenters = centers;
        return new(request.Number, StockStatus.Ready, centers) { ChestRadius = radius };
    }

    private WorldPosition[] SurveyCenters(EntityInfo ledger, LedgerBase home, LedgerPlayer reader, out int radius)
    {
        var bindings = _env.EntityDataAvailable && _env.WorldDataReady ? SafeReadBindings(_env, ledger) : null;
        var network = CrossBaseNetwork.Resolve(_env, ledger, home, reader, requireEdit: false, bindings, LedgerRules.MaxBaseLinks);
        // Range survey offsets fit within RelayRadius * MaxRelays of the surveyed ledger and at most MaxRelays + 1 centers.
        double maxOffset = LedgerReach.RelayRadius * LedgerReach.MaxRelays;
        var centers = new List<WorldPosition> { ledger.Position };
        var seen = new HashSet<WorldPosition> { ledger.Position };
        foreach (var center in network.Reach.Centers.Skip(1))
        {
            if (centers.Count >= LedgerReach.MaxRelays + 1) break;
            if (ledger.Position.DistanceTo(center) <= maxOffset && seen.Add(center))
                centers.Add(center);
        }
        radius = network.Reach.ChestRadius;
        return centers.ToArray();
    }

    // Terrain collection can span frames. Verify the reader again before returning the completed survey.
    internal bool CanReadSurvey(EntityId sender, LedgerRangeRequest request) =>
        SurveyAccess(sender, request, begin: false, out var ledger, out var home, out var reader) == StockStatus.Ready &&
        _visits[sender].SurveyCenters.SequenceEqual(SurveyCenters(ledger!, home!, reader, out _));

    private StockStatus SurveyAccess(EntityId sender, LedgerRangeRequest request, bool begin,
        out EntityInfo? ledgerInfo, out LedgerBase? home, out LedgerPlayer reader)
    {
        ledgerInfo = null;
        home = null;
        reader = default;
        try
        {
            if (!sender.IsPlayer) return StockStatus.AccessDenied;
            if (!_env.PlayersAvailable) return StockStatus.Unavailable;
            if (_env.FindPlayer(sender) is not { InGame: true, PermissionsKnown: true } player ||
                !player.Can(PlayerPermissions.AccessInventories)) return StockStatus.AccessDenied;
            if (!_visits.TryGetValue(sender, out var visit) || !visit.AtLedger ||
                !visit.OwnedBy(player) || visit.Token != request.Visit || visit.Ledger.Entity != request.Ledger)
                return StockStatus.OpenLedger;

            if (begin)
            {
                var now = _env.TickCount64;
                if (visit.LastRangeNumber is { } last && unchecked((int)(request.Number - last)) <= 0)
                    return StockStatus.Busy;
                visit.LastRangeNumber = request.Number;
                if (now < visit.NextRange) return StockStatus.Busy;
                visit.NextRange = now + 500;
            }

            if (!_env.SpawnAvailable || !_env.WorldAvailable || !_env.BasesAvailable) return StockStatus.Unavailable;
            if (Inspect(_env, visit.Ledger) is not { } ledger || !_env.IsPersistent(ledger.Entity) || !Near(_env, sender, ledger.Position))
                return StockStatus.OpenLedger;
            var currentBase = _env.BaseOf(ledger.Entity);
            if (currentBase is null || _env.BaseOf(sender) is not { } playerBase ||
                !BaseAnchor.SameBaseByAltar(playerBase, currentBase))
                return StockStatus.OutsideBase;
            var currentAnchor = BaseAnchor.From(currentBase);
            if (begin) visit.Survey = (request.Number, currentAnchor);
            else if (visit.Survey is not { } started || started.Number != request.Number ||
                     !started.Base.SharesAltarWith(currentBase))
                return StockStatus.OpenLedger;
            ledgerInfo = ledger;
            home = currentBase;
            reader = player;
            return StockStatus.Ready;
        }
        catch (KilnUnavailableException) { return StockStatus.Unavailable; }
    }

    internal StockSnapshot Handle(EntityId sender, LedgerRequest request, int byteLimit)
    {
        if (request.Action is LedgerAction.AuthorizeBase or LedgerAction.PrepareLink or LedgerAction.ScanLinkTargets or
            LedgerAction.LinkBase or LedgerAction.UnlinkBase)
            return HandleCrossBase(sender, request, byteLimit);

        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(request.Number, status);
        try
        {
            if (!sender.IsPlayer) return Notice(StockStatus.AccessDenied);
            if (!_env.PlayersAvailable) return Notice(StockStatus.Unavailable);
            if (_env.FindPlayer(sender) is not { InGame: true, PermissionsKnown: true } player ||
                !player.Can(PlayerPermissions.AccessInventories))
                return Notice(StockStatus.AccessDenied);
            bool canBind = player.Can(PlayerPermissions.EditBase);
            if (!_visits.TryGetValue(sender, out var visit) || !visit.OwnedBy(player) ||
                visit.Ledger.Entity != request.Ledger || visit.Token != request.Visit)
                return Notice(StockStatus.OpenLedger);
            if (visit.LastNumber is { } last && unchecked((int)(request.Number - last)) <= 0)
                return Notice(StockStatus.Busy);
            visit.LastNumber = request.Number;
            if (request.Action is not (LedgerAction.Read or LedgerAction.ScanNearby)) return Notice(StockStatus.AccessDenied);
            if (request.Action != LedgerAction.Read && !canBind) return Notice(StockStatus.AccessDenied);
            var now = _env.TickCount64;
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
            if (!_env.SpawnAvailable || !_env.WorldAvailable || !_env.ItemsAvailable ||
                !_env.BasesAvailable || !_env.EntityDataAvailable || !_env.WorldDataReady)
                return Notice(StockStatus.Unavailable);
            if (Inspect(_env, visit.Ledger) is not { } ledger) return Notice(StockStatus.OpenLedger);
            var home = _env.BaseOf(request.Ledger);
            if (home is null || _env.BaseOf(sender) is not { } playerBase || !BaseAnchor.SameBaseByAltar(playerBase, home))
                return Notice(StockStatus.OutsideBase);
            if (!_env.IsPersistent(request.Ledger)) return Notice(StockStatus.Unavailable);

            if (!visit.AtLedger || !Near(_env, sender, ledger.Position)) return Notice(StockStatus.OpenLedger);

            var bindings = ReadBindings(_env, ledger);
            bool requireEdit = request.Action == LedgerAction.ScanNearby;
            var network = CrossBaseNetwork.Resolve(_env, ledger, home, player, requireEdit, bindings, LedgerRules.MaxBaseLinks);
            var pages = canBind ? CountPages(_env, sender, ledger, bindings) : default;
            if (request.Action == LedgerAction.ScanNearby)
                return ScanNearby(_env, request.Number, ledger, network, bindings, visit, byteLimit, ActivePreparedBaseName(sender, player)) with
                {
                    Pages = pages
                };
            return Snapshot(_env, request.Number, byteLimit, network, bindings, player, canBind, view: request.Binding,
                preparedBase: ActivePreparedBaseName(sender, player)) with { Pages = pages };
        }
        catch (KilnUnavailableException) { return Notice(StockStatus.Unavailable); }
        catch (InvalidDataException) { return Notice(StockStatus.Unavailable); }
    }

    private static StockSnapshot ScanNearby(ILedgerEnvironment env, uint number, EntityInfo ledger, CrossBaseNetwork network,
        LedgerBindings? bindings, Visit visit, int byteLimit, string preparedBase)
    {
        if (!env.BasesAvailable || !env.InventoryKindsAvailable ||
            !env.ItemsAvailable || !env.SpawnAvailable || !env.SavesAvailable)
            return StockSnapshot.Notice(number, StockStatus.Unavailable);

        var bound = bindings?.Chests.Select(chest => chest.Id).ToHashSet() ?? [];
        // Chests carrying a neighbour's mark after a restart give it back first, whichever ledger binds it: a bound chest
        // is then not offered again, and binding a chest cannot write its own mark over another chest's.
        RehomeMarks(env);
        var limit = LedgerRules.MaxBindings - bound.Count;
        if (limit <= 0) return StockSnapshot.Notice(number, StockStatus.Full);

        var candidates = new List<(EntityInfo Info, double Distance, string Name, string BaseName, BaseAnchor Base)>();
        var seenEntities = new HashSet<EntityId>();
        foreach (var baseId in network.AllowedBases)
        {
            var liveBase = network.Index.Get(baseId);
            string baseLabel = liveBase is null || BaseAnchor.SameBaseByAltar(liveBase, network.Home)
                ? "" : BaseAnchor.From(liveBase).DisplayName;
            foreach (var entity in env.BaseChests(baseId))
            {
                if (!seenEntities.Add(entity)) continue;
                if (env.Inspect(entity) is not { Template: { } template } chest ||
                    !ChestTemplates.TryGetValue(template, out var kind) || !env.IsPersistent(entity) ||
                    !network.Reach.Covers(chest.Position)) continue;
                if (env.BaseOf(entity) is not { } chestBase || !network.IsBaseAllowed(chestBase.Id)) continue;
                if (env.TryGetEntityData<ChestMark>(entity, ChestKey, out var mark) && bound.Contains(mark.Id) &&
                    SamePlacement(mark.SpawnTime, mark.Position, chest)) continue;
                if (env.ReadInventory(entity) is not { Initialized: true, IsPlayer: false, IsNpc: false }) continue;
                var name = env.ContainerNamesAvailable ? env.ContainerName(entity) : null;
                candidates.Add((chest, chest.Position.DistanceTo(ledger.Position),
                    LedgerWire.FitName(string.IsNullOrWhiteSpace(name) ? kind : name, StockSnapshot.MaxNameBytes),
                    baseLabel, BaseAnchor.From(chestBase)));
            }
        }

        var rows = new List<NearbyRow>();
        var witnesses = new List<Witness>();
        var header = StockSnapshot.Notice(number, StockStatus.Nearby) with
        {
            BaseLinks = network.LinkRows, PreparedBase = preparedBase, HomeAuth = network.HomeAuth,
            Relays = network.Reach.RelayCount, Reach = network.Reach.ChestRadius
        };
        var bytes = header.PickerBytes(byteLimit, out var packet);
        foreach (var candidate in candidates.OrderBy(chest => chest.BaseName.Length > 0).ThenBy(chest => chest.Distance)
                     .ThenBy(chest => chest.Info.Entity.Value).Take(limit))
        {
            bytes += 8 + Encoding.UTF8.GetByteCount(candidate.Name) + Encoding.UTF8.GetByteCount(candidate.BaseName);
            if (bytes > (byteLimit & ~3)) break;
            var info = candidate.Info;
            var stamp = env.EntityRefOf(info.Entity);
            witnesses.Add(new(info.Entity, info.Template!.Value, info.SpawnTime, info.Position, stamp, candidate.Base));
            ushort distance = (ushort)Math.Clamp(Math.Round(candidate.Distance * 10), 0, ushort.MaxValue);
            rows.Add(new(info.Entity, candidate.Name, distance, candidate.BaseName));
        }
        visit.LinkCandidates = [];
        visit.ScannedHome = BaseAnchor.From(network.Home);
        visit.Candidates = witnesses.ToArray();
        return packet with { Candidates = rows.ToArray() };
    }

    internal async Task<StockSnapshot> Transfer(EntityId sender, LedgerRequest request, int byteLimit)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(request.Number, status);
        if (!sender.IsPlayer || !_env.PlayersAvailable ||
            request.Action is not (LedgerAction.TakeChest or LedgerAction.QuickStack))
            return Notice(StockStatus.AccessDenied);
        if (_visits.GetValueOrDefault(sender) is not { } visit || visit.Token != request.Visit ||
            visit.Ledger.Entity != request.Ledger || !visit.AtLedger)
            return Notice(StockStatus.OpenLedger);
        var mover = (sender, visit.PlayerHandle);
        var now = _env.TickCount64;
        if (visit.LastNumber is { } last && unchecked((int)(request.Number - last)) <= 0)
            return Notice(StockStatus.Busy);
        visit.LastNumber = request.Number;
        if (_moving.ContainsKey(mover) || now < visit.NextChange) return Notice(StockStatus.Busy);
        visit.NextChange = now + 350;

        try
        {
            if (_env.FindPlayer(sender) is not { InGame: true, PermissionsKnown: true } player ||
                !visit.OwnedBy(player) || !player.Can(PlayerPermissions.AccessInventories))
                return Notice(StockStatus.AccessDenied);
            if (!_env.ItemsAvailable || !_env.ItemsMovesAvailable || !_env.EntityDataAvailable || !_env.SpawnAvailable || !_env.WorldAvailable ||
                !_env.BasesAvailable || !_env.WorldDataReady)
                return Notice(StockStatus.Unavailable);
            if (Inspect(_env, visit.Ledger) is not { } ledger || !_env.IsPersistent(ledger.Entity) || !Near(_env, sender, ledger.Position))
                return Notice(StockStatus.OpenLedger);
            if (_env.BaseOf(ledger.Entity) is not { } home || _env.BaseOf(sender) is not { } playerBase ||
                !BaseAnchor.SameBaseByAltar(playerBase, home))
                return Notice(StockStatus.OutsideBase);
            if (ReadBindings(_env, ledger) is not { } bindings ||
                bindings.Chests.FirstOrDefault(chest => chest.Id == request.Binding) is not { } binding)
                return Notice(StockStatus.OpenOrdinaryChest);
            var network = CrossBaseNetwork.Resolve(_env, ledger, home, player, requireEdit: false, bindings, LedgerRules.MaxBaseLinks);
            var target = Resolve(_env, binding, network);
            if (target.IsNone)
            {
                var placed = FindPlaced(_env, new(null, [binding]));
                var why = network.ClassifyUnreachable(_env, binding, placed, player, requireEdit: false);
                return Notice(why == BindingAccess.NoAccess ? StockStatus.AccessDenied
                    : why == BindingAccess.BaseMissing ? StockStatus.BaseUnavailable
                    : StockStatus.OpenOrdinaryChest);
            }

            _moving.Add(mover, visit);
            MoveResult result;
            try
            {
                result = request.Action == LedgerAction.TakeChest
                    ? await _env.MoveAll(target, sender)
                    : await _env.QuickStack(sender, target);
            }
            finally
            {
                if (ReferenceEquals(_moving.GetValueOrDefault(mover), visit)) _moving.Remove(mover);
            }
            // The game completes the transaction on a later step. Validate this reader again
            // before returning a new inventory snapshot.
            if (!ReferenceEquals(visit, _visits.GetValueOrDefault(sender)) || !visit.AtLedger ||
                Inspect(_env, visit.Ledger) is not { } current || !Near(_env, sender, current.Position))
                return Notice(StockStatus.OpenLedger);
            if (_env.FindPlayer(sender) is not { InGame: true, PermissionsKnown: true } reader ||
                !visit.OwnedBy(reader) || !reader.Can(PlayerPermissions.AccessInventories))
                return Notice(StockStatus.AccessDenied);
            var currentHome = _env.BaseOf(current.Entity);
            if (currentHome is null || !BaseAnchor.SameBaseByAltar(currentHome, home) ||
                _env.BaseOf(sender) is not { } currentPlayerBase || !BaseAnchor.SameBaseByAltar(currentPlayerBase, currentHome))
                return Notice(StockStatus.OutsideBase);
            if (result.Status is ItemsStatus.Unavailable or ItemsStatus.Dropped)
                return Notice(StockStatus.Unavailable);
            if (result.Status == ItemsStatus.NoInventory) return Notice(StockStatus.OpenOrdinaryChest);
            if (result.Canceled || (!result.Succeeded && result.Status != ItemsStatus.NoRoom))
                return Notice(StockStatus.MoveRefused);
            var status = result.Done > 0 ? StockStatus.Moved : StockStatus.NoMove;
            var links = ReadBindings(_env, current);
            bool canBind = reader.Can(PlayerPermissions.EditBase);
            var afterNet = CrossBaseNetwork.Resolve(_env, current, currentHome, reader, requireEdit: false, links, LedgerRules.MaxBaseLinks);
            return Snapshot(_env, request.Number, byteLimit, afterNet, links, reader, canBind, status, request.Binding,
                ActivePreparedBaseName(sender, reader))
                with { Moved = result.Done, Pages = canBind ? CountPages(_env, sender, current, links) : default };
        }
        catch (KilnUnavailableException) { return Notice(StockStatus.Unavailable); }
        catch (InvalidDataException) { return Notice(StockStatus.Unavailable); }
    }

    private static EntityId Resolve(ILedgerEnvironment env, ChestBinding binding, CrossBaseNetwork network) =>
        FindPlaced(env, new(null, [binding])).TryGetValue(binding.Id, out var chest) &&
        env.IsPersistent(chest.Entity) && env.BaseOf(chest.Entity) is { } chestBase &&
        network.Reaches(chestBase, chest.Info.Position, binding.Base) &&
        env.ReadInventory(chest.Entity) is { Initialized: true, IsPlayer: false, IsNpc: false }
            ? chest.Entity : default;

    // SpawnTime is present on newly placed props and normally absent on restored ones.
    // This prevents a fresh placement from inheriting a live attachment with a reused entity number.
    internal static bool SamePlacement(long? savedTime, WorldPosition? savedPosition, EntityInfo live) =>
        (live.SpawnTime is null || live.SpawnTime == savedTime) &&
        (savedPosition is null || savedPosition.Value.DistanceTo(live.Position) <= 0.02);

    private static EntityInfo? Inspect(ILedgerEnvironment env, Witness witness)
    {
        if (witness.Reference.HasSerial && !witness.Reference.IsAlive) return null;
        if (witness.ScannedBase is { } scanned &&
            (env.BaseOf(witness.Entity) is not { } live || !scanned.SharesAltarWith(live))) return null;
        var info = env.Inspect(witness.Entity);
        return info is not null && info.Template == witness.Template && info.SpawnTime == witness.SpawnTime &&
            witness.Position.DistanceTo(info.Position) <= 0.02 ? info : null;
    }

    private static bool Near(ILedgerEnvironment env, EntityId player, WorldPosition at) =>
        env.WorldPositionOf(player) is { } position && position.DistanceTo(at) <= 8;

    private static LedgerBindings? SafeReadBindings(ILedgerEnvironment env, EntityInfo ledger)
    {
        try { return ReadBindings(env, ledger); }
        catch (InvalidDataException) { return null; }
    }

    [RequiresCapability("kiln.saves")]
    internal static LedgerBindings? ReadBindings(EntityInfo ledger) => ReadBindings(KilnLedgerEnvironment.Instance, ledger);

    internal static LedgerBindings? ReadBindings(ILedgerEnvironment env, EntityInfo ledger)
    {
        if (!env.TryGetEntityData<LedgerBindings>(ledger.Entity, BindingsKey, out var stored) ||
            !SamePlacement(stored.SpawnTime, stored.Position, ledger)) return null;
        if (stored.Chests is null || stored.Chests.Count > StockSnapshot.MaxBindings ||
            stored.Chests.Any(link => link is null || link.Id == Guid.Empty || string.IsNullOrWhiteSpace(link.Name) ||
                Encoding.UTF8.GetByteCount(link.Name) > StockSnapshot.MaxNameBytes ||
                link.Nickname is { } nickname && (nickname.Length == 0 || LedgerNames.Nickname(nickname) != nickname) ||
                link.Base is { IsValid: false }) ||
            stored.Chests.DistinctBy(link => link.Id).Count() != stored.Chests.Count)
            throw new InvalidDataException("Invalid chest bindings on the Flamebound Ledger.");
        if (stored.Links is not null && (stored.Links.Count > LedgerRules.MaxBaseLinksCap ||
            stored.Links.Any(link => link is null || !link.IsValid) ||
            stored.Links.DistinctBy(link => link.Id).Count() != stored.Links.Count))
            throw new InvalidDataException("Invalid cross-base links on the Flamebound Ledger.");
        return stored;
    }

    private static LedgerBindings CloneBindings(LedgerBindings? existing, EntityInfo ledger) =>
        existing is null
            ? new(ledger.SpawnTime, [], ledger.Position, null)
            : new(existing.SpawnTime, [.. existing.Chests], existing.Position,
                existing.Links is { Count: > 0 } l ? [.. l] : null);

    // Checks a chest for a new binding without writing anything. The mark is the chest's existing identity, if any.
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.items")]
    internal static StockStatus CanBind(LedgerBindings? links, EntityInfo chest, out ChestMark? mark) =>
        CanBind(KilnLedgerEnvironment.Instance, links, chest, out mark);

    internal static StockStatus CanBind(ILedgerEnvironment env, LedgerBindings? links, EntityInfo chest, out ChestMark? mark)
    {
        mark = null;
        if (chest.Template is not { } template || !ChestTemplates.ContainsKey(template) ||
            !env.IsPersistent(chest.Entity) || env.ReadInventory(chest.Entity) is not { Initialized: true, IsPlayer: false, IsNpc: false })
            return StockStatus.OpenOrdinaryChest;
        if (env.TryGetEntityData<ChestMark>(chest.Entity, ChestKey, out var existing) &&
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
    internal static StockStatus Bind(EntityInfo ledger, EntityInfo chest, bool paid = false) =>
        Bind(KilnLedgerEnvironment.Instance, ledger, chest, paid, remoteBase: null);

    internal static StockStatus Bind(ILedgerEnvironment env, EntityInfo ledger, EntityInfo chest, bool paid = false,
        BaseAnchor? remoteBase = null)
    {
        var links = CloneBindings(ReadBindings(env, ledger), ledger);
        var check = CanBind(env, links, chest, out var mark);
        if (check != StockStatus.Ready) return check;

        var template = chest.Template!.Value;
        var name = env.ContainerNamesAvailable ? env.ContainerName(chest.Entity) : null;
        if (string.IsNullOrWhiteSpace(name)) name = ChestTemplates[template];
        var bound = LedgerWire.FitName(name, StockSnapshot.MaxNameBytes);
        bool wroteMark = false;
        if (mark is null)
        {
            mark = new(Guid.NewGuid(), chest.SpawnTime, chest.Position);
            env.SetEntityData(chest.Entity, ChestKey, mark);
            wroteMark = true;
        }
        links.Chests.Add(new(mark.Id, template, bound, paid, null, remoteBase));
        try
        {
            env.SetEntityData(ledger.Entity, BindingsKey, links);
        }
        catch
        {
            if (wroteMark)
            {
                try { env.RemoveEntityData(chest.Entity, ChestKey); } catch { }
            }
            throw;
        }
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
        var env = KilnLedgerEnvironment.Instance;
        var liveHome = env.BasesAvailable ? env.AllBases().FirstOrDefault(b => b.Id == home) : null;
        liveHome ??= new(home, [new(default, home)], default, default);
        var index = new LiveBaseIndex([liveHome]);
        var network = new CrossBaseNetwork
        {
            Home = liveHome,
            Index = index,
            AllowedBases = [home],
            Reach = reach ?? new(default, []),
            LinkRows = [],
            HomeAuth = BaseAuthState.Unknown,
            Claims = null
        };
        return Snapshot(env, number, byteLimit, network, links, default, canBind, status, view);
    }

    internal static StockSnapshot Snapshot(ILedgerEnvironment env, uint number, int byteLimit, CrossBaseNetwork network,
        LedgerBindings? links, LedgerPlayer reader, bool canBind, StockStatus status = StockStatus.Ready,
        Guid view = default, string preparedBase = "")
    {
        var counts = new Dictionary<ItemId, long>();
        if (links is null || links.Chests.Count == 0)
            return StockSnapshot.FromStock(number, counts, byteLimit, [], canBind, status,
                baseLinks: network.LinkRows, homeAuth: network.HomeAuth, preparedBase: preparedBase) with
            {
                Relays = network.Reach.RelayCount, Reach = network.Reach.ChestRadius
            };

        var seen = new Dictionary<Guid, (string Name, string BaseName)>();
        var singles = new HashSet<ItemId>();
        var looks = new Dictionary<ItemId, ItemLook>();
        ChestView? chest = null;
        // Chests that are still placed where they were bound, in reach or not.
        var placed = FindPlaced(env, links);
        var byId = links.Chests.ToDictionary(c => c.Id);
        foreach (var (id, (entity, info)) in placed)
        {
            if (env.BaseOf(entity) is not { } chestBase || !env.IsPersistent(entity) ||
                !network.Reaches(chestBase, info.Position, byId[id].Base) ||
                env.ReadInventory(entity) is not { Initialized: true, IsPlayer: false, IsNpc: false } inventory)
                continue;
            var name = env.ContainerNamesAvailable ? env.ContainerName(entity) : null;
            var displayName = LedgerWire.FitName(string.IsNullOrWhiteSpace(name) ? ChestTemplates[info.Template!.Value] : name, StockSnapshot.MaxNameBytes);
            var baseName = network.BaseLabelFor(chestBase, byId.GetValueOrDefault(id)?.Base);
            seen.Add(id, (displayName, baseName));
            AddStacks(counts, inventory.Slots, singles, looks, ItemLook.Catalog);
            if (id == view) chest = ChestView.Of(id, inventory.Slots, LedgerItemFaces.Shown, ItemLook.Catalog);
        }

        var rows = new BindingRow[links.Chests.Count];
        for (int i = 0; i < links.Chests.Count; i++)
        {
            var link = links.Chests[i];
            if (seen.TryGetValue(link.Id, out var active))
            {
                rows[i] = new(link.Id, active.Name, Present: true, Paid: link.Paid, Missing: false,
                    Nickname: link.Nickname ?? "", State: null, BaseName: active.BaseName);
            }
            else
            {
                var access = network.ClassifyUnreachable(env, link, placed, reader, requireEdit: false);
                var baseLabel = link.Base is { IsValid: true } saved && !saved.SharesAltarWith(network.Home)
                    ? saved.DisplayName : "";
                rows[i] = access switch
                {
                    BindingAccess.Missing => new(link.Id, link.Name, Present: false, Paid: link.Paid, Missing: true,
                        Nickname: link.Nickname ?? "", State: null, BaseName: baseLabel),
                    BindingAccess.OutOfReach => new(link.Id, link.Name, Present: false, Paid: link.Paid, Missing: false,
                        Nickname: link.Nickname ?? "", State: null, BaseName: baseLabel),
                    _ => new(link.Id, link.Name, Present: false, Paid: link.Paid, Missing: false,
                        Nickname: link.Nickname ?? "", State: access, BaseName: baseLabel)
                };
            }
        }
        return StockSnapshot.FromStock(number, counts, byteLimit, rows, canBind, status, LedgerItemFaces.Shown, chest, singles, looks,
            network.LinkRows, network.HomeAuth, preparedBase) with
        {
            Relays = network.Reach.RelayCount, Reach = network.Reach.ChestRadius
        };
    }

    /// <summary>Where the server's log goes (the mod sets it at load; tests leave it null).</summary>
    internal static Logger? Log;

    /// <summary>Each binding's chest that still stands where it was bound (in reach or not), by binding id. A bound chest
    /// that came back from a restart with a neighbour's mark gets its own mark back first (<see cref="RehomeMarks"/>).</summary>
    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("spawn.entities")]
    internal static Dictionary<Guid, (EntityId Entity, EntityInfo Info)> FindPlaced(LedgerBindings links) =>
        FindPlaced(KilnLedgerEnvironment.Instance, links);

    internal static Dictionary<Guid, (EntityId Entity, EntityInfo Info)> FindPlaced(ILedgerEnvironment env, LedgerBindings links)
    {
        var placed = Placed(env, links);
        if (placed.Count < links.Chests.Count && RehomeMarks(env) > 0) placed = Placed(env, links);
        return placed;
    }

    // Kiln.Saves hands a prop's saved data only to a loaded entity of its template within this distance of where it was
    // saved (EntityTable.StaticRadius); 5 cm more covers the rounding of saved positions.
    private const double KilnMatchReach = 0.5 + 0.05;

    private static int RehomeMarks(ILedgerEnvironment env)
    {
        // Without the game's entity scan nothing can be looked up at a mark's place: readings go on as before 0.7.1.
        if (!env.SpawnEntitiesAvailable) return 0;
        var foreign = new HashSet<EntityId>();
        var strays = new List<(EntityId Host, ChestMark Mark, Guid Template)>();
        foreach (var entity in env.EntityDataEntities())
        {
            if (!env.TryGetEntityData<ChestMark>(entity, ChestKey, out var mark) ||
                env.Inspect(entity) is not { Template: { } template } info || !IsStorageChest(template) ||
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
            foreach (var chest in env.FindEntities(template, mark.Position!.Value, 0.05, 4))
                if (chest != host && env.Inspect(chest) is { Template: { } kind } info && kind == template &&
                    SamePlacement(mark.SpawnTime, mark.Position, info) && found++ == 0)
                    home = chest;
            if (found != 1) continue;
            if (!foreign.Contains(home) && env.TryGetEntityData<ChestMark>(home, ChestKey, out _)) continue;
            if (!claims.TryGetValue(home, out var claim)) claims[home] = claim = [];
            claim.Add((host, mark));
        }
        var moves = claims.Where(claim => claim.Value.Select(c => c.Mark.Id).Distinct().Count() == 1).ToList();
        if (moves.Count == 0) return 0;

        foreach (var (chest, claim) in moves) env.SetEntityData(chest, ChestKey, claim[0].Mark);
        var homes = moves.Select(move => move.Key).ToHashSet();
        foreach (var (_, claim) in moves)
            foreach (var (host, _) in claim)
                if (!homes.Contains(host)) env.RemoveEntityData(host, ChestKey);
        Log?.Info($"Flamebound Ledger: {moves.Count} bound chest mark(s) were on a neighbouring chest of the same kind " +
            "(Kiln matched them there after a restart); each is back on the chest standing where it was bound.");
        return moves.Count;
    }

    private static Dictionary<Guid, (EntityId Entity, EntityInfo Info)> Placed(ILedgerEnvironment env, LedgerBindings links)
    {
        var targets = links.Chests.ToDictionary(link => link.Id);
        var placed = new Dictionary<Guid, (EntityId, EntityInfo)>();
        foreach (var entity in env.EntityDataEntities())
        {
            if (!env.TryGetEntityData<ChestMark>(entity, ChestKey, out var mark) || !targets.TryGetValue(mark.Id, out var link) ||
                placed.ContainsKey(mark.Id) || env.Inspect(entity) is not { Template: { } template } info ||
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
