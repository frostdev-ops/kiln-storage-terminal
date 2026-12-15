using Kiln;

namespace KilnStorageTerminal;

/// <summary>Snapshot of a live player as needed by the ledger's server-side checks.</summary>
internal readonly record struct LedgerPlayer(
    EntityId Entity,
    string Name,
    ulong SteamId,
    ulong AccountId,
    uint Handle,
    bool InGame,
    bool PermissionsKnown,
    PlayerPermissions Permissions)
{
    internal bool Can(PlayerPermissions required) => PermissionsKnown && (Permissions & required) == required;

    internal static LedgerPlayer From(Player player) => new(
        player.Entity,
        player.Name ?? "",
        player.SteamId,
        player.AccountId,
        player.Handle,
        player.InGame,
        player.PermissionsKnown,
        player.Permissions);
}

/// <summary>Snapshot of a live Flame Altar base with its stable altar ids and optional altar name.</summary>
internal sealed record LedgerBase(
    BaseId Id,
    IReadOnlyList<BaseAltar> Altars,
    WorldPosition Min,
    WorldPosition Max,
    string? Name = null)
{
    internal static LedgerBase From(BaseInfo info)
    {
        string? name = null;
        try { name = info.Name; }
        catch (KilnUnavailableException) { }
        return new(info.Id, info.Altars, info.Min, info.Max, name);
    }
}

/// <summary>Snapshot of Kiln's base membership record for one Flame Altar.</summary>
internal sealed record LedgerBaseMembership(ulong Owner, IReadOnlyList<ulong> Members)
{
    internal bool Has(ulong steamId) => steamId != 0 && (Owner == steamId || Members.Contains(steamId));

    internal static LedgerBaseMembership From(BaseMembership membership) =>
        new(membership.Owner, membership.Members);
}

/// <summary>Server-side Kiln services behind the ledger. Production calls the real Kiln APIs; offline tests supply a fake.</summary>
internal interface ILedgerEnvironment
{
    bool IsRemoteClient { get; }
    long TickCount64 { get; }

    bool PlayersAvailable { get; }
    bool SpawnAvailable { get; }
    bool SpawnEntitiesAvailable { get; }
    bool WorldAvailable { get; }
    bool ItemsAvailable { get; }
    bool ItemsMovesAvailable { get; }
    bool CheckedMovesAvailable { get; }
    bool ContainerNamesAvailable { get; }
    bool InventoryKindsAvailable { get; }
    bool BasesAvailable { get; }
    bool BaseMembersAvailable { get; }
    bool EntityDataAvailable { get; }
    bool WorldDataReady { get; }
    bool SavesAvailable { get; }
    bool EntityIdentityAvailable { get; }
    bool BackpackMovesAvailable { get; }
    BackpackMoveState BackpackMovesState { get; }

    LedgerPlayer? FindPlayer(EntityId entity);
    bool MayAuthorize(EntityId entity);
    IReadOnlyList<LedgerPlayer> AllPlayers();

    WorldPosition? WorldPositionOf(EntityId entity);
    EntityTransform? WorldTransformOf(EntityId entity);
    EntityInfo? Inspect(EntityId entity);
    EntityRef EntityRefOf(EntityId entity);
    Guid? TemplateGuid(string templateName);
    IReadOnlyList<EntityId> FindEntities(Guid template, WorldPosition center, double radius, int capacity);

    IReadOnlyList<LedgerBase> AllBases();
    LedgerBase? BaseOf(EntityId entity);
    IReadOnlyList<EntityId> BaseChests(BaseId baseId);
    LedgerBaseMembership? BaseMembersGet(BaseId altarId);

    bool IsPersistent(EntityId entity);
    IEnumerable<EntityId> EntityDataEntities();
    bool TryGetEntityData<T>(EntityId entity, string key, out T value) where T : class;
    void SetEntityData<T>(EntityId entity, string key, T value) where T : class;
    bool RemoveEntityData(EntityId entity, string key);
    bool TryGetWorldData<T>(string key, out T value) where T : class;
    void SetWorldData<T>(string key, T value) where T : class;

    InventoryContents? ReadInventory(EntityId owner);
    string? ContainerName(EntityId entity);
    ItemInfo? LookupItem(string name);
    ItemInfo? GetItem(ItemId item);
    InventorySlot[]? BackpackSlots(EntityId owner);

    Task<MoveResult> MoveAll(EntityId from, EntityId to);
    Task<MoveResult> QuickStack(EntityId from, EntityId to);
    Task<MoveResult> Move(EntityId from, SlotId fromSlot, EntityId to, int count, SlotId? toSlot = null);
    Task<MoveResult> MoveChecked(EntityId from, InventorySlot expected, EntityId to, int count, InventorySlot? destination = null);
    Task<MoveResult> MoveWithin(EntityId owner, InventorySlot expected, InventorySlot destination, int count);
}

internal sealed class KilnLedgerEnvironment : ILedgerEnvironment
{
    internal static readonly KilnLedgerEnvironment Instance = new();

    private KilnLedgerEnvironment() { }

    public bool IsRemoteClient => Client.IsRemote;
    public long TickCount64 => Environment.TickCount64;

    public bool PlayersAvailable => Players.Available;
    public bool SpawnAvailable => Spawn.Available;
    public bool SpawnEntitiesAvailable => Capabilities.Is("spawn.entities");
    public bool WorldAvailable => World.Available;
    public bool ItemsAvailable => Items.Available;
    public bool ItemsMovesAvailable => Items.MovesAvailable;
    public bool CheckedMovesAvailable => CheckedTransfers.Available;
    public bool ContainerNamesAvailable => Items.ContainerNamesAvailable;
    public bool InventoryKindsAvailable => Capabilities.Is(Items.InventoryKindsCapability);
    public bool BasesAvailable => Bases.Available && Capabilities.Is("stations.read");
    public bool BaseMembersAvailable
    {
        get
        {
            try { return BaseMembers.Available && Capabilities.Is(BaseMembers.Capability); }
            catch (KilnUnavailableException) { return false; }
        }
    }
    public bool EntityDataAvailable => EntityData.Available;
    public bool WorldDataReady => Saves.WorldDataReady;
    public bool SavesAvailable => Capabilities.Is("kiln.saves");
    public bool EntityIdentityAvailable => Capabilities.Is("identity.entities");
    public bool BackpackMovesAvailable => BackpackMoves.Available;
    public BackpackMoveState BackpackMovesState => BackpackMoves.State;

    [RequiresCapability("kiln.players")]
    public LedgerPlayer? FindPlayer(EntityId entity) =>
        Players.Find(entity) is { } p ? LedgerPlayer.From(p) : null;

    // Ordinary EditBase is a group permission shared by all bases. Only the operator can assign an unowned base.
    public bool MayAuthorize(EntityId entity) => !Client.IsRemote && entity.IsPlayer &&
        ((Client.IsHosting && Client.LocalPlayer == entity) || Commands.IsAdmin(CommandSource.ForPlayer(entity)));

    [RequiresCapability("kiln.players")]
    public IReadOnlyList<LedgerPlayer> AllPlayers() =>
        Players.All.Select(LedgerPlayer.From).ToArray();

    public WorldPosition? WorldPositionOf(EntityId entity) => World.Position(entity);
    public EntityTransform? WorldTransformOf(EntityId entity) => World.Transform(entity);
    [RequiresCapability("kiln.spawn")]
    public EntityInfo? Inspect(EntityId entity) => Spawn.Inspect(entity);
    public EntityRef EntityRefOf(EntityId entity) => EntityIdentityAvailable ? EntityRef.Of(entity) : default;

    public Guid? TemplateGuid(string templateName) =>
        Capabilities.Is("kiln.gamedata") ? Content.Templates.Get(templateName)?.Guid : null;

    [RequiresCapability("spawn.entities")]
    [RequiresCapability("kiln.spawn")]
    public IReadOnlyList<EntityId> FindEntities(Guid template, WorldPosition center, double radius, int capacity) =>
        Spawn.Find(template, center, radius, capacity);

    [RequiresCapability("stations.read")]
    public IReadOnlyList<LedgerBase> AllBases() =>
        Bases.All.Select(LedgerBase.From).ToArray();

    [RequiresCapability("stations.read")]
    public LedgerBase? BaseOf(EntityId entity) =>
        Bases.Of(entity) is { } b ? LedgerBase.From(b) : null;

    [RequiresCapability("stations.read")]
    [RequiresCapability("items.inventory_kinds")]
    public IReadOnlyList<EntityId> BaseChests(BaseId baseId) => Bases.Chests(baseId);

    [RequiresCapability("bases.members")]
    public LedgerBaseMembership? BaseMembersGet(BaseId altarId) =>
        BaseMembers.Get(altarId) is { } m ? LedgerBaseMembership.From(m) : null;

    [RequiresCapability("kiln.saves")]
    public bool IsPersistent(EntityId entity) => EntityData.IsPersistent(entity);

    [RequiresCapability("kiln.saves")]
    public IEnumerable<EntityId> EntityDataEntities() => EntityData.Entities;

    [RequiresCapability("kiln.saves")]
    public bool TryGetEntityData<T>(EntityId entity, string key, out T value) where T : class =>
        EntityData.TryGet(entity, key, out value!);

    [RequiresCapability("kiln.saves")]
    public void SetEntityData<T>(EntityId entity, string key, T value) where T : class =>
        EntityData.Set(entity, key, value);

    [RequiresCapability("kiln.saves")]
    public bool RemoveEntityData(EntityId entity, string key) =>
        EntityData.Remove(entity, key);

    [RequiresCapability("kiln.saves")]
    public bool TryGetWorldData<T>(string key, out T value) where T : class =>
        WorldData.TryGet(key, out value!);

    [RequiresCapability("kiln.saves")]
    public void SetWorldData<T>(string key, T value) where T : class =>
        WorldData.Set(key, value);

    [RequiresCapability("kiln.items")]
    public InventoryContents? ReadInventory(EntityId owner) => Items.Read(owner);

    [RequiresCapability("items.names")]
    public string? ContainerName(EntityId entity) => Items.ContainerName(entity);

    public ItemInfo? LookupItem(string name) => Items.Lookup(name);
    public ItemInfo? GetItem(ItemId item) => Items.Get(item);

    [RequiresCapability("kiln.items")]
    public InventorySlot[]? BackpackSlots(EntityId owner) => LedgerCirculation.ReadLiveBackpackSlots(owner);

    [RequiresCapability("items.move")]
    public Task<MoveResult> MoveAll(EntityId from, EntityId to) => Items.MoveAll(from, to);

    [RequiresCapability("items.move")]
    public Task<MoveResult> QuickStack(EntityId from, EntityId to) => Items.QuickStack(from, to);

    [RequiresCapability("items.move")]
    public Task<MoveResult> Move(EntityId from, SlotId fromSlot, EntityId to, int count, SlotId? toSlot = null) =>
        Items.Move(from, fromSlot, to, count, toSlot: toSlot);

    public Task<MoveResult> MoveChecked(EntityId from, InventorySlot expected, EntityId to, int count,
        InventorySlot? destination = null) =>
        CheckedTransfers.Move(from, expected, to, count, destination);

    public Task<MoveResult> MoveWithin(EntityId owner, InventorySlot expected, InventorySlot destination, int count) =>
        BackpackMoves.Move(owner, expected, destination, count);
}
