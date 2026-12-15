using System.Text.Json;
using Kiln;
using Xunit;
using static KilnStorageTerminal.LedgerCirculation;

namespace KilnStorageTerminal.Tests;

// A deterministic server world. The real request handlers own the visits, reach, authorizations, bindings and moves.
// Round-trip writes to expose mistakes that would otherwise survive only in a shared in-memory object.
internal sealed class CrossBaseWorld : ILedgerEnvironment
{
    internal static readonly EntityId Who = new(1), Root = new(1024), Outpost = new(1025),
        Relay = new(1026), Chest = new(1027), Local = new(1028), Third = new(1029);
    internal static readonly ItemId Wood = new(51), Page = new(52);
    internal static readonly Guid ChestTemplate = new("65baa890-022a-454b-9cb7-b92cb8c06cd4");
    private static readonly Guid LedgerGuid = Guid.NewGuid(), RelayGuid = Guid.NewGuid();
    internal static readonly BaseId A = new(Guid.NewGuid()), B = new(Guid.NewGuid()), C = new(Guid.NewGuid());
    internal LedgerPlayer Player = new(Who, "Reader", 42, 82, 12, true, true,
        PlayerPermissions.AccessInventories | PlayerPermissions.EditBase);
    internal readonly Dictionary<BaseId, LedgerBase> Bases = [];
    internal readonly Dictionary<EntityId, BaseId> Locations = [];
    internal readonly Dictionary<EntityId, EntityInfo> Props = [];
    internal readonly Dictionary<BaseId, LedgerBaseMembership> Members = [];
    internal readonly Dictionary<EntityId, InventorySlot[]> Slots = [];
    internal readonly Dictionary<(EntityId, string), string> Data = [];
    internal readonly List<(EntityId From, EntityId To, int Count)> Moves = [];
    internal bool FailNextLedgerWrite;
    internal Action? AfterMove;
    internal Task<MoveResult>? PendingMove;
    internal LedgerCirculation Server;
    internal LedgerOpened Visit = null!;
    private uint _seq;

    internal CrossBaseWorld()
    {
        Server = new(this);
        AddBase(A, "Home", 0);
        AddBase(B, "Outpost", 100);
        AddBase(C, "Farm", 200);
        Place(Root, A, 0, LedgerGuid, LedgerTemplate);
        Place(Outpost, B, 100, LedgerGuid, LedgerTemplate);
        Place(Relay, B, 111, RelayGuid, LedgerReach.RelayTemplate);
        Place(Chest, B, 116, ChestTemplate, "Chest");
        Place(Local, A, 4, ChestTemplate, "Chest");
        Place(Third, C, 200, LedgerGuid, LedgerTemplate);
        Slots[Who] = [Slot(Who, Page, 3), Slot(Who, Wood, 2, 1)];
        Open(Root);
    }

    internal void AddBase(BaseId id, string name, int x, params BaseId[] altars)
    {
        Bases[id] = new(id, (altars.Length == 0 ? [id] : altars).Select(a => new BaseAltar(default, a)).ToArray(),
            new(x - 30, -30, -30), new(x + 30, 30, 30), name);
        Members[id] = new(42, []);
    }

    internal void Place(EntityId entity, BaseId id, int x, Guid template, string name)
    {
        Locations[entity] = id;
        Props[entity] = new(entity, template, name, new(x, 0, 0), 0, false, 0, 27, default);
        Slots[entity] = template == ChestTemplate ? [Slot(entity, Wood, 5)] : [Slot(entity, default, 0)];
    }

    internal static InventorySlot Slot(EntityId owner, ItemId item, int count, int index = 0) =>
        new(SlotId.Of(owner, index), item, count, default, 0, null, InventoryCategory.Generic, 0, false, false, false, 0);

    internal void Open(EntityId ledger)
    {
        Locations[Who] = Locations[ledger];
        Visit = Server.Observe(Who, ledger)!;
        Assert.NotNull(Visit);
    }

    internal uint Next() { TickCount64 += 1000; return ++_seq; }
    internal LedgerRequest Request(LedgerAction action, Guid id = default, EntityId chest = default) =>
        new(Next(), action, Visit.Ledger, chest, id, Visit.Visit);
    internal StockSnapshot Do(LedgerAction action = LedgerAction.Read, Guid id = default, int bytes = StockSnapshot.MaxBytes) =>
        Server.Handle(Who, Request(action, id), bytes);
    internal Task<StockSnapshot> Change(LedgerAction action, EntityId chest = default, Guid id = default) =>
        Server.ChangeBindings(Who, Request(action, id, chest), StockSnapshot.MaxBytes);
    internal StockSnapshot Link(CrossBaseLinkKind kind = CrossBaseLinkKind.Ledger, string name = "Outpost")
    {
        var scan = Do(LedgerAction.ScanLinkTargets);
        Assert.Equal(StockStatus.LinkTargets, scan.Status);
        var target = Assert.Single(scan.LinkTargets, r => r.Kind == kind && r.Name.StartsWith(name, StringComparison.Ordinal));
        var result = Do(LedgerAction.LinkBase, target.TargetId);
        Assert.Equal(StockStatus.BaseLinked, result.Status);
        return result;
    }
    internal async Task<Guid> BindRemote()
    {
        Link();
        Assert.Contains(Do(LedgerAction.ScanNearby).Candidates, r => r.Entity == Chest && r.BaseName == "Outpost");
        var reply = await Change(LedgerAction.BindNearby, Chest);
        Assert.Equal(1, reply.Bound);
        return Assert.Single(reply.Bindings, b => b.CrossBase && b.Present && b.Paid).Id;
    }

    public bool IsRemoteClient => false;
    public long TickCount64 { get; set; }
    public bool PlayersAvailable => true;
    public bool SpawnAvailable => true;
    public bool SpawnEntitiesAvailable => true;
    public bool WorldAvailable => true;
    public bool ItemsAvailable => true;
    public bool ItemsMovesAvailable => true;
    public bool CheckedMovesAvailable => true;
    public bool ContainerNamesAvailable => true;
    public bool InventoryKindsAvailable => true;
    public bool BasesAvailable => true;
    public bool BaseMembersAvailable { get; set; } = true;
    public bool EntityDataAvailable => true;
    public bool WorldDataReady => true;
    public bool SavesAvailable => true;
    public bool EntityIdentityAvailable => false;
    public bool BackpackMovesAvailable => false;
    public BackpackMoveState BackpackMovesState => default;
    internal LedgerPlayer? Guest;
    public LedgerPlayer? FindPlayer(EntityId entity) => entity == Who ? Player : entity == Guest?.Entity ? Guest : null;
    internal bool Admin { get; set; }
    public bool MayAuthorize(EntityId entity) => Admin && entity == Who;
    public IReadOnlyList<LedgerPlayer> AllPlayers() => Guest is { } guest ? [Player, guest] : [Player];
    internal WorldPosition? Eye;
    public WorldPosition? WorldPositionOf(EntityId entity) =>
        entity == Who ? Eye ?? Inspect(Visit.Ledger)?.Position :
        entity == Guest?.Entity ? Inspect(Root)?.Position : Inspect(entity)?.Position;
    public EntityTransform? WorldTransformOf(EntityId entity) => null;
    public EntityInfo? Inspect(EntityId entity) => Props.GetValueOrDefault(entity);
    public EntityRef EntityRefOf(EntityId entity) => default;
    public Guid? TemplateGuid(string name) => name switch
    {
        LedgerTemplate => LedgerGuid, LedgerReach.RelayTemplate => RelayGuid, _ => null
    };
    public IReadOnlyList<EntityId> FindEntities(Guid template, WorldPosition center, double radius, int capacity) =>
        Props.Values.Where(p => p.Template == template && p.Position.DistanceTo(center) <= radius)
            .Take(capacity).Select(p => p.Entity).ToArray();
    public IReadOnlyList<LedgerBase> AllBases() => Bases.Values.ToArray();
    public LedgerBase? BaseOf(EntityId entity) => Bases.GetValueOrDefault(Locations.GetValueOrDefault(entity));
    public IReadOnlyList<EntityId> BaseChests(BaseId id) => Props.Values
        .Where(p => p.Template == ChestTemplate && Locations[p.Entity] == id).Select(p => p.Entity).ToArray();
    public LedgerBaseMembership? BaseMembersGet(BaseId id) => Members.GetValueOrDefault(id);
    public bool IsPersistent(EntityId entity) => Props.ContainsKey(entity);
    public IEnumerable<EntityId> EntityDataEntities() => Data.Keys.Select(k => k.Item1).Distinct().ToArray();
    public bool TryGetEntityData<T>(EntityId entity, string key, out T value) where T : class
    {
        value = Data.TryGetValue((entity, key), out var json) ? JsonSerializer.Deserialize<T>(json)! : null!;
        return value is not null;
    }
    public void SetEntityData<T>(EntityId entity, string key, T value) where T : class
    {
        if (FailNextLedgerWrite && entity == Root && key == BindingsKey)
        {
            FailNextLedgerWrite = false;
            throw new InvalidDataException("Simulated write failure");
        }
        Data[(entity, key)] = JsonSerializer.Serialize(value);
    }
    public bool RemoveEntityData(EntityId entity, string key) => Data.Remove((entity, key));
    public bool TryGetWorldData<T>(string key, out T value) where T : class => TryGetEntityData(default, key, out value);
    public void SetWorldData<T>(string key, T value) where T : class => SetEntityData(default, key, value);
    public InventoryContents? ReadInventory(EntityId owner) => Slots.TryGetValue(owner, out var rows)
        ? new(owner, true, (byte)(owner == Who ? 1 : 0), rows.Length, rows.Length, [], rows) : null;
    public string? ContainerName(EntityId entity) => entity == Chest ? "Remote chest" : "Home chest";
    public ItemInfo? LookupItem(string name) => name == LedgerPages.Item ? GetItem(Page) : null;
    public ItemInfo GetItem(ItemId item) => new(item, item == Wood ? "Wood" : LedgerPages.Item, null, 100,
        default, default, false, 0, 0, 0, 0, Guid.Empty);
    public InventorySlot[]? BackpackSlots(EntityId owner) => Slots.GetValueOrDefault(owner);
    public Task<MoveResult> MoveAll(EntityId from, EntityId to) => MoveChecked(from, Slots[from][0], to, Slots[from][0].Count);
    public Task<MoveResult> QuickStack(EntityId from, EntityId to) => MoveChecked(from, Slots[from][1], to, Slots[from][1].Count);
    public Task<MoveResult> Move(EntityId from, SlotId fromSlot, EntityId to, int count, SlotId? toSlot = null) =>
        throw new InvalidOperationException("Should use checked moves");
    public Task<MoveResult> MoveWithin(EntityId owner, InventorySlot expected, InventorySlot destination, int count) =>
        throw new InvalidOperationException();
    public Task<MoveResult> MoveChecked(EntityId from, InventorySlot expected, EntityId to, int count, InventorySlot? destination = null)
    {
        if (PendingMove is not null) return PendingMove;
        int source = Array.IndexOf(Slots[from], expected);
        int dest = destination is null ? Array.FindIndex(Slots[to], s => s.Item == expected.Item || s.IsEmpty)
            : Array.IndexOf(Slots[to], destination);
        Assert.True(source >= 0 && dest >= 0 && count > 0 && count <= expected.Count);
        Slots[from][source] = expected with { Count = expected.Count - count };
        Slots[to][dest] = Slots[to][dest] with { Item = expected.Item, Count = Slots[to][dest].Count + count };
        Moves.Add((from, to, count));
        AfterMove?.Invoke();
        return Task.FromResult(new MoveResult(ItemsStatus.Done, MoveKind.Stack, from, to, count, count, 1, [], "", 0, false, 0, false));
    }
}
