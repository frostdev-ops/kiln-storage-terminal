using Kiln;

namespace KilnStorageTerminal;

/// <summary>How a Flamebound Ledger connects to another Flame Altar base (0.10.0).</summary>
internal enum CrossBaseLinkKind : byte
{
    /// <summary>A placed Flamebound Ledger in another base (distant or adjacent). Acts as a remote reach root
    /// and follows that ledger's own authorized cross-base links transitively (with cycle detection).</summary>
    Ledger = 0,
    /// <summary>A placed Flame Relay in another base (distant or adjacent). Acts as a remote reach root in that base.</summary>
    Relay = 1,
    /// <summary>Adjacent base border permission: allows physical 12 m relay hops and chest reach across the border.</summary>
    AdjacentBase = 2
}

/// <summary>Live status of one cross-base link for the current reader.</summary>
internal enum BaseLinkState : byte
{
    Active = 0,
    NoAccess = 1,
    BaseMissing = 2,
    AnchorMissing = 3,
    Disabled = 4,
    SameBase = 5,
    OutOfReach = 6
}

/// <summary>How the opened ledger's own Flame Altar base is authorized for cross-base links.</summary>
internal enum BaseAuthState : byte
{
    Unknown = 0,
    KilnManaged = 1,
    ClaimedByYou = 2,
    ClaimedByOther = 3,
    Unclaimed = 4
}

/// <summary>Live reach/access state of one bound chest for the current reader.</summary>
internal enum BindingAccess : byte
{
    InReach = 0,
    OutOfReach = 1,
    Missing = 2,
    NoAccess = 3,
    BaseMissing = 4
}

/// <summary>Persistent player identity across disconnects and world reloads (never EntityId or display name).</summary>
internal readonly record struct PlayerIdentity(ulong SteamId, ulong AccountId)
{
    internal bool IsKnown => SteamId != 0 || AccountId != 0;

    internal static PlayerIdentity Of(LedgerPlayer player) =>
        new(player.SteamId, player.AccountId);

    internal bool Matches(PlayerIdentity other)
    {
        // Never downgrade a stored Steam identity to a character or a different account on reconnect.
        if (SteamId != 0) return SteamId == other.SteamId;
        return AccountId != 0 && AccountId == other.AccountId;
    }
}

/// <summary>Stale-BaseId-proof reference to a Flame Altar base: tracked by its permanent altar GUIDs, never BaseInfo.Id alone.</summary>
internal sealed record BaseAnchor(Guid[] AltarIds, Guid LastBaseId = default, string? Name = null)
{
    internal const int MaxNameBytes = 48;

    internal bool IsValid => AltarIds is { Length: > 0 and <= 16 } && AltarIds.All(id => id != Guid.Empty)
        && (Name is null || Name == FitName(Name));

    internal string DisplayName => !string.IsNullOrWhiteSpace(Name)
        ? Name
        : AltarIds is { Length: > 0 }
            ? $"Base {AltarIds[0].ToString("N")[..6]}"
            : "Flame Altar base";

    internal bool SharesAltarWith(LedgerBase live) =>
        AltarIds is { Length: > 0 } && live.Altars.Any(a => !a.Id.IsNone && Array.IndexOf(AltarIds, a.Id.Value) >= 0);

    internal bool SharesAltarWith(BaseAnchor other) =>
        AltarIds is { Length: > 0 } && other.AltarIds is { Length: > 0 } &&
        AltarIds.Any(id => Array.IndexOf(other.AltarIds, id) >= 0);

    internal static string? FitName(string? raw)
    {
        var trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 0) return null;
        var clean = new string(trimmed.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length == 0 ? null : LedgerWire.FitName(clean, MaxNameBytes);
    }

    internal static BaseAnchor From(LedgerBase live, string? fallbackName = null)
    {
        var altars = live.Altars.Where(a => !a.Id.IsNone).Select(a => a.Id.Value).Distinct().OrderBy(g => g).ToArray();
        return new(altars, live.Id.Value, FitName(live.Name) ?? FitName(fallbackName));
    }

    internal static string AtPosition(string label, WorldPosition pos)
    {
        var suffix = FormattableString.Invariant($" ({pos.X:0.#}, {pos.Y:0.#}, {pos.Z:0.#})");
        return suffix.Length > MaxNameBytes - 6 ? label : LedgerWire.FitName(label, MaxNameBytes - suffix.Length) + suffix;
    }

    internal static bool SameBaseByAltar(LedgerBase a, LedgerBase b)
    {
        if (!a.Id.IsNone && a.Id == b.Id) return true;
        foreach (var altarA in a.Altars)
        {
            if (altarA.Id.IsNone) continue;
            foreach (var altarB in b.Altars)
                if (altarB.Id == altarA.Id) return true;
        }
        return false;
    }
}

/// <summary>One cross-base link saved on a Flamebound Ledger.</summary>
internal sealed record CrossBaseLink(
    Guid Id,
    CrossBaseLinkKind Kind,
    BaseAnchor Base,
    Guid TargetTemplate = default,
    long? TargetSpawnTime = null,
    WorldPosition? TargetPosition = null,
    BaseAnchor? Source = null,
    Guid TargetMark = default)
{
    internal bool IsValid =>
        Id != Guid.Empty && Enum.IsDefined(Kind) && Base is { IsValid: true } && Source is { IsValid: true } &&
        (Kind == CrossBaseLinkKind.AdjacentBase
            ? TargetTemplate == Guid.Empty && TargetMark == Guid.Empty && TargetPosition is null
            : TargetTemplate != Guid.Empty && TargetMark != Guid.Empty && TargetPosition is { } pos &&
              double.IsFinite(pos.X) && double.IsFinite(pos.Y) && double.IsFinite(pos.Z));
}

/// <summary>One Flamebound Ledger base authorization record saved in WorldData (used only when Kiln's BaseMembers has no record).</summary>
internal sealed record BaseClaim(
    Guid Id,
    Guid[] AltarIds,
    PlayerIdentity Owner,
    List<PlayerIdentity> Trusted,
    string? Name = null)
{
    internal bool SharesAltarWith(LedgerBase live) =>
        AltarIds is { Length: > 0 } && live.Altars.Any(a => !a.Id.IsNone && Array.IndexOf(AltarIds, a.Id.Value) >= 0);

    internal bool Authorizes(PlayerIdentity identity) =>
        Owner.Matches(identity) || Trusted.Any(t => t.Matches(identity));

    internal BaseClaim Copy() => new(Id, [.. AltarIds], Owner, [.. Trusted], Name);
}

internal sealed record BaseClaimStore(int Version, List<BaseClaim> Claims)
{
    internal const int CurrentVersion = 1;
    internal const string WorldKey = "flamebound-ledger.base-claims";
    internal const int MaxClaims = 256;
    internal const int MaxTrustedPerBase = 64;

    internal BaseClaimStore Copy() => new(Version, Claims.Select(c => c.Copy()).ToList());
}

internal enum BaseAccessKind : byte
{
    AllowedByKiln,
    AllowedByClaim,
    Unclaimed,
    Denied,
    Unavailable,
    Disabled
}

/// <summary>Server-side base ownership and permission policy for cross-base operations.</summary>
internal static class CrossBasePolicy
{
    // A border permission grants no remote center. Offer it only for boxes within one physical hop.
    internal static bool CanBridge(LedgerBase a, LedgerBase b)
    {
        static double Gap(double lo, double hi, double otherLo, double otherHi) =>
            Math.Max(0, Math.Max(lo - otherHi, otherLo - hi));
        var gap = new WorldPosition(Gap(a.Min.X, a.Max.X, b.Min.X, b.Max.X),
            Gap(a.Min.Y, a.Max.Y, b.Min.Y, b.Max.Y), Gap(a.Min.Z, a.Max.Z, b.Min.Z, b.Max.Z));
        return gap.DistanceTo(default) <= Math.Max(LedgerReach.RelayRadius, LedgerRules.ChestReach);
    }

    internal static BaseClaimStore? ReadClaims(ILedgerEnvironment env)
    {
        if (!env.WorldDataReady || !env.SavesAvailable) return null;
        if (!env.TryGetWorldData<BaseClaimStore>(BaseClaimStore.WorldKey, out var store) || store is null)
            return new(BaseClaimStore.CurrentVersion, []);
        if (store.Version != BaseClaimStore.CurrentVersion || store.Claims is null || store.Claims.Count > BaseClaimStore.MaxClaims)
            throw new InvalidDataException("Invalid Flamebound Ledger base authorization store.");
        var ids = new HashSet<Guid>();
        foreach (var claim in store.Claims)
        {
            if (claim is null || claim.Id == Guid.Empty || !ids.Add(claim.Id) ||
                claim.AltarIds is not { Length: > 0 and <= 16 } ||
                claim.AltarIds.Any(id => id == Guid.Empty) || !claim.Owner.IsKnown ||
                claim.Trusted is null || claim.Trusted.Count > BaseClaimStore.MaxTrustedPerBase ||
                claim.Trusted.Any(t => !t.IsKnown))
                throw new InvalidDataException("Invalid Flamebound Ledger base authorization entry.");
        }
        return store;
    }

    /// <summary>Evaluates whether <paramref name="player"/> may access <paramref name="live"/> across a cross-base link.
    /// Kiln's <see cref="BaseMembers"/> is always authoritative when present on any altar of <paramref name="live"/>;
    /// when faulted/unavailable, fails closed. When no altar has a BaseMembers record, falls back to Flamebound Ledger's
    /// verified <see cref="BaseClaimStore"/> (never treating an unclaimed base as owned).</summary>
    internal static BaseAccessKind EvaluateBaseAccess(
        ILedgerEnvironment env,
        LedgerPlayer player,
        LedgerBase live,
        bool requireEdit,
        BaseClaimStore? claims)
    {
        if (!player.InGame || !player.PermissionsKnown || !player.Can(PlayerPermissions.AccessInventories))
            return BaseAccessKind.Denied;
        if (requireEdit && !player.Can(PlayerPermissions.EditBase))
            return BaseAccessKind.Denied;
        if (live.Altars.Count is 0 or > 16 || live.Id.IsNone || live.Altars.Any(a => a.Id.IsNone))
            return BaseAccessKind.Unavailable;
        if (!env.BaseMembersAvailable)
            return BaseAccessKind.Unavailable;

        // An overlapping group may have several independently protected altars. A membership on one
        // cannot cancel a denial (including a Ledger authorization on another altar).
        var managed = new HashSet<Guid>();
        foreach (var altar in live.Altars)
        {
            if (env.BaseMembersGet(altar.Id) is not { } member) continue;
            if (!member.Has(player.SteamId)) return BaseAccessKind.Denied;
            managed.Add(altar.Id.Value);
        }
        if (claims is null && managed.Count < live.Altars.Count) return BaseAccessKind.Unavailable;
        var identity = PlayerIdentity.Of(player);
        bool claimed = false;
        foreach (var claim in claims?.Claims ?? [])
        {
            if (!live.Altars.Any(a => !managed.Contains(a.Id.Value) && claim.AltarIds.Contains(a.Id.Value))) continue;
            if (!claim.Authorizes(identity)) return BaseAccessKind.Denied;
            claimed = true;
        }
        return managed.Count > 0 ? BaseAccessKind.AllowedByKiln :
            claimed ? BaseAccessKind.AllowedByClaim : BaseAccessKind.Unclaimed;
    }

    internal static bool IsAllowed(BaseAccessKind access) =>
        access is BaseAccessKind.AllowedByKiln or BaseAccessKind.AllowedByClaim;

    internal static BaseAuthState DescribeHomeAuth(
        ILedgerEnvironment env,
        LedgerPlayer player,
        LedgerBase home,
        BaseClaimStore? claims)
    {
        return EvaluateBaseAccess(env, player, home, false, claims) switch
        {
            BaseAccessKind.AllowedByKiln => BaseAuthState.KilnManaged,
            BaseAccessKind.AllowedByClaim => BaseAuthState.ClaimedByYou,
            BaseAccessKind.Unclaimed => BaseAuthState.Unclaimed,
            BaseAccessKind.Denied => BaseAuthState.ClaimedByOther,
            _ => BaseAuthState.Unknown
        };
    }

    internal static StockStatus CheckAccess(ILedgerEnvironment env, LedgerPlayer player, LedgerBase home,
        bool requireEdit = true) => EvaluateBaseAccess(env, player, home, requireEdit, ReadClaims(env)) switch
    {
        BaseAccessKind.AllowedByClaim or BaseAccessKind.AllowedByKiln => StockStatus.Ready,
        BaseAccessKind.Unclaimed => StockStatus.BaseOwnershipNeeded,
        BaseAccessKind.Denied => StockStatus.AccessDenied,
        _ => StockStatus.BaseUnavailable
    };

    // The only way to create a fallback authorization is an explicit operator action in the base.
    // Reads, pairing, and linking never modify ownership or propagate it to a newly overlapping altar.
    internal static (StockStatus Status, string Message) TryAuthorizeBase(
        ILedgerEnvironment env, LedgerPlayer player, LedgerBase live)
    {
        if (LedgerRules.MaxBaseLinks == 0)
            return (StockStatus.CrossBaseDisabled, "Cross-base links are disabled by the host.");
        if (env.IsRemoteClient || env.BaseOf(player.Entity) is not { } here || !BaseAnchor.SameBaseByAltar(here, live))
            return (StockStatus.OutsideBase, "Stand in the base you want to authorize.");
        var access = CheckAccess(env, player, live);
        if (access == StockStatus.Ready)
            return (StockStatus.BaseAuthorized, "You are already authorized in this base.");
        if (access != StockStatus.BaseOwnershipNeeded)
            return (access, access == StockStatus.AccessDenied ? "You do not have permission in this base."
                : "Base ownership services are unavailable right now.");
        if (!env.MayAuthorize(player.Entity))
            return (StockStatus.BaseOwnershipNeeded, "Ask the host or a server admin to authorize this base and trust you.");
        var identity = PlayerIdentity.Of(player);
        if (!identity.IsKnown) return (StockStatus.AccessDenied, "Your account could not be verified.");
        var current = ReadClaims(env);
        if (current is null) return (StockStatus.BaseUnavailable, "World data is not ready yet.");
        if (current.Claims.Count >= BaseClaimStore.MaxClaims)
            return (StockStatus.LinksFull, "The world has reached the maximum number of Ledger authorizations.");
        var next = current.Copy();
        var anchor = BaseAnchor.From(live);
        next.Claims.Add(new(Guid.NewGuid(), anchor.AltarIds, identity, [], anchor.Name));
        env.SetWorldData(BaseClaimStore.WorldKey, next);
        return (StockStatus.BaseAuthorized, $"Authorized {anchor.DisplayName} for your cross-base links.");
    }

    internal static (bool Ok, string Message) TryUnclaimBase(ILedgerEnvironment env, LedgerPlayer player, LedgerBase live)
    {
        if (!player.InGame || !player.Can(PlayerPermissions.EditBase | PlayerPermissions.AccessInventories))
            return (false, "You need base-edit permission to release a base authorization.");
        if (!env.BaseMembersAvailable || !env.WorldDataReady || !env.SavesAvailable)
            return (false, "Base ownership services are unavailable right now.");
        var identity = PlayerIdentity.Of(player);
        if (!identity.IsKnown) return (false, "Your player identity could not be verified.");
        var current = ReadClaims(env);
        if (current is null) return (false, "World data is not ready yet.");
        var matching = current.Claims.Where(c => c.SharesAltarWith(live)).ToList();
        if (matching.Count == 0) return (false, "This base has no Flamebound Ledger authorization to release.");
        if (!matching.Any(c => c.Owner.Matches(identity)))
            return (false, "Only the player who authorized this base may release it.");

        var liveIds = live.Altars.Where(a => !a.Id.IsNone).Select(a => a.Id.Value).ToHashSet();
        var next = current.Copy();
        for (int i = next.Claims.Count - 1; i >= 0; i--)
        {
            // Merges can put several owners and Kiln memberships in one group. A release
            // affects only this owner's Ledger records on the altars still in this group.
            if (!next.Claims[i].Owner.Matches(identity) || !next.Claims[i].AltarIds.Any(liveIds.Contains)) continue;
            var remaining = next.Claims[i].AltarIds.Where(id => !liveIds.Contains(id)).ToArray();
            if (remaining.Length == 0) next.Claims.RemoveAt(i);
            else next.Claims[i] = next.Claims[i] with { AltarIds = remaining };
        }
        env.SetWorldData(BaseClaimStore.WorldKey, next);
        return (true, $"Released your Flamebound Ledger authorization for {BaseAnchor.From(live).DisplayName}.");
    }

    internal static (bool Ok, string Message) TrySetTrust(
        ILedgerEnvironment env,
        LedgerPlayer owner,
        LedgerBase live,
        LedgerPlayer target,
        bool allow)
    {
        if (!owner.InGame || !owner.Can(PlayerPermissions.EditBase | PlayerPermissions.AccessInventories))
            return (false, "You need base-edit permission to change base trust.");
        if (!env.BaseMembersAvailable || !env.WorldDataReady || !env.SavesAvailable)
            return (false, "Base ownership services are unavailable right now.");
        if (allow && live.Altars.Any(a => !a.Id.IsNone && env.BaseMembersGet(a.Id) is not null))
            return (false, "This base is managed by Kiln base members; manage its members there.");

        var ownerId = PlayerIdentity.Of(owner);
        var targetId = PlayerIdentity.Of(target);
        if (!ownerId.IsKnown || !targetId.IsKnown)
            return (false, "Player identity could not be verified on this server.");
        if (ownerId.Matches(targetId))
            return (false, "You already own this base authorization.");

        var current = ReadClaims(env);
        if (current is null) return (false, "World data is not ready yet.");
        var matching = current.Claims.Where(c => c.SharesAltarWith(live)).ToList();
        if (matching.Count == 0)
            return (false, "Authorize this base first before trusting another player.");
        if (!allow) matching.RemoveAll(c => !c.Owner.Matches(ownerId));
        if (matching.Count == 0 || !matching.All(c => c.Owner.Matches(ownerId)))
            return (false, "Only the player who authorized this base may change its trusted players.");

        var liveIds = live.Altars.Select(a => a.Id.Value).ToHashSet();
        var next = current.Copy();
        bool changed = false;
        foreach (var m in matching)
        {
            if (m.Trusted.Any(t => t.Matches(targetId)) == allow) continue;
            int idx = next.Claims.FindIndex(c => c.Id == m.Id);
            // A merged group can split. Keep the original trust list for altars outside this visit.
            var elsewhere = m.AltarIds.Where(id => !liveIds.Contains(id)).ToArray();
            if (elsewhere.Length > 0)
            {
                if (next.Claims.Count >= BaseClaimStore.MaxClaims)
                    return (false, "The world has reached the maximum number of Ledger authorizations.");
                next.Claims.Add(m.Copy() with { Id = Guid.NewGuid(), AltarIds = elsewhere });
                next.Claims[idx] = next.Claims[idx] with { AltarIds = m.AltarIds.Where(liveIds.Contains).ToArray() };
            }
            var list = next.Claims[idx].Trusted;
            if (allow)
            {
                if (list.Count >= BaseClaimStore.MaxTrustedPerBase)
                    return (false, "This base has reached the maximum number of trusted players.");
                list.Add(targetId);
            }
            else list.RemoveAll(t => t.Matches(targetId));
            changed = true;
        }
        if (changed) env.SetWorldData(BaseClaimStore.WorldKey, next);
        return (true, allow
            ? $"{target.Name} can now use cross-base links with {BaseAnchor.From(live).DisplayName}."
            : $"Removed {target.Name} from {BaseAnchor.From(live).DisplayName}.");
    }
}

/// <summary>Live base index matching both current BaseId and permanent Flame Altar GUIDs.</summary>
internal sealed class LiveBaseIndex
{
    private readonly Dictionary<BaseId, LedgerBase> _byId = [];
    private readonly Dictionary<Guid, LedgerBase> _byAltar = [];
    internal IReadOnlyList<LedgerBase> All { get; }

    internal LiveBaseIndex(IReadOnlyList<LedgerBase> all)
    {
        All = all;
        foreach (var b in all)
        {
            if (!b.Id.IsNone) _byId[b.Id] = b;
            foreach (var altar in b.Altars)
                if (!altar.Id.IsNone) _byAltar[altar.Id.Value] = b;
        }
    }

    internal LedgerBase? Get(BaseId id) => _byId.GetValueOrDefault(id);

    internal List<LedgerBase> ResolveAnchor(BaseAnchor anchor)
    {
        var result = new List<LedgerBase>();
        if (!anchor.IsValid) return result;
        var seen = new HashSet<BaseId>();
        foreach (var altarId in anchor.AltarIds)
            if (_byAltar.TryGetValue(altarId, out var live) && seen.Add(live.Id))
                result.Add(live);
        return result;
    }

    internal bool HasAnyLiveBase(BaseAnchor anchor) =>
        anchor.IsValid && anchor.AltarIds.Any(id => _byAltar.ContainsKey(id));
}

/// <summary>Resolved cross-base reach and authorization graph for one reader and one root ledger.</summary>
internal sealed class CrossBaseNetwork
{
    internal const int MaxCrossBaseHops = 16;

    internal required LedgerBase Home { get; init; }
    internal required LiveBaseIndex Index { get; init; }
    internal required HashSet<BaseId> AllowedBases { get; init; }
    internal required LedgerReach Reach { get; init; }
    internal HashSet<WorldPosition> LinkedRelays { get; init; } = [];
    internal required BaseLinkRow[] LinkRows { get; init; }
    internal required BaseAuthState HomeAuth { get; init; }
    internal required BaseClaimStore? Claims { get; init; }

    internal bool CanUseLinks { get; init; }

    internal bool Reaches(LedgerBase live, WorldPosition at, BaseAnchor? saved) =>
        IsBaseAllowed(live.Id) && (saved is null || CanUseLinks && saved.SharesAltarWith(live)) && Reach.Covers(at);

    internal bool IsBaseAllowed(BaseId id) => !id.IsNone && AllowedBases.Contains(id);

    internal string BaseLabelFor(LedgerBase? live, BaseAnchor? saved)
    {
        if (live is not null && BaseAnchor.SameBaseByAltar(live, Home)) return saved?.DisplayName ?? "";
        if (live is not null) return BaseAnchor.From(live).DisplayName;
        if (saved is { IsValid: true }) return saved.DisplayName;
        return "";
    }

    /// <summary>Classifies a bound chest that was NOT included in the authorized reachable set without leaking remote
    /// existence/contents when the reader lacks access to its base.</summary>
    internal BindingAccess ClassifyUnreachable(
        ILedgerEnvironment env,
        LedgerCirculation.ChestBinding binding,
        Dictionary<Guid, (EntityId Entity, EntityInfo Info)> placed,
        LedgerPlayer reader,
        bool requireEdit)
    {
        // First check saved cross-base anchor BEFORE touching live entity state (prevents existence probing on unauthorized bases).
        if (binding.Base is { IsValid: true } saved)
        {
            if (!CanUseLinks) return BindingAccess.NoAccess;
            var liveMatches = Index.ResolveAnchor(saved);
            if (liveMatches.Count == 0) return BindingAccess.BaseMissing;
            if (placed.TryGetValue(binding.Id, out var present))
            {
                var actual = env.BaseOf(present.Entity);
                if (actual is null || !saved.SharesAltarWith(actual)) return BindingAccess.BaseMissing;
                return CrossBasePolicy.IsAllowed(CrossBasePolicy.EvaluateBaseAccess(env, reader, actual, requireEdit, Claims))
                    ? BindingAccess.OutOfReach : BindingAccess.NoAccess;
            }
            bool anyAuthorized = liveMatches.Any(b =>
                CrossBasePolicy.IsAllowed(CrossBasePolicy.EvaluateBaseAccess(env, reader, b, requireEdit, Claims)));
            if (!anyAuthorized) return BindingAccess.NoAccess;
            return BindingAccess.Missing;
        }

        // Same-base chest (or legacy 0.5.0-0.9.2 binding without saved BaseAnchor).
        if (!placed.TryGetValue(binding.Id, out var found))
            return BindingAccess.Missing;
        var currentBase = env.BaseOf(found.Entity);
        if (currentBase is null) return BindingAccess.BaseMissing;
        if (BaseAnchor.SameBaseByAltar(currentBase, Home)) return BindingAccess.OutOfReach;
        if (!CanUseLinks) return BindingAccess.NoAccess;
        return CrossBasePolicy.IsAllowed(CrossBasePolicy.EvaluateBaseAccess(env, reader, currentBase, requireEdit, Claims))
            ? BindingAccess.OutOfReach
            : BindingAccess.NoAccess;
    }

    internal static CrossBaseNetwork Resolve(
        ILedgerEnvironment env,
        EntityInfo rootLedger,
        LedgerBase homeBase,
        LedgerPlayer reader,
        bool requireEdit,
        LedgerCirculation.LedgerBindings? rootBindings,
        int maxBaseLinks,
        int? chestRadius = null,
        Func<LedgerBase, IEnumerable<WorldPosition>>? relaysForPulse = null)
    {
        BaseClaimStore? claims = null;
        try { claims = CrossBasePolicy.ReadClaims(env); }
        catch (InvalidDataException) { claims = null; }

        var index = new LiveBaseIndex(env.BasesAvailable ? env.AllBases() : [homeBase]);
        var homeAuth = CrossBasePolicy.DescribeHomeAuth(env, reader, homeBase, claims);
        var allowedBases = new HashSet<BaseId> { homeBase.Id };
        var remoteRoots = new List<WorldPosition>();
        var linkedRelays = new HashSet<WorldPosition>();
        var visitedLedgers = new HashSet<EntityId> { rootLedger.Entity };
        var directRows = new List<BaseLinkRow>();
        var authCache = new Dictionary<BaseId, BaseAccessKind>();

        BaseAccessKind AccessOf(LedgerBase live)
        {
            if (authCache.TryGetValue(live.Id, out var cached)) return cached;
            var result = maxBaseLinks <= 0
                ? BaseAccessKind.Disabled
                : CrossBasePolicy.EvaluateBaseAccess(env, reader, live, requireEdit, claims);
            authCache[live.Id] = result;
            return result;
        }

        var queue = new Queue<(LedgerBase Source, LedgerCirculation.LedgerBindings? Bindings, int Depth)>();
        queue.Enqueue((homeBase, rootBindings, 0));

        while (queue.Count > 0)
        {
            var (source, curBindings, depth) = queue.Dequeue();
            bool isRoot = depth == 0;
            var links = curBindings?.Links;
            if (links is not { Count: > 0 }) continue;
            if (depth >= MaxCrossBaseHops) continue;

            foreach (var link in links)
            {
                if (!link.IsValid || !link.Source!.SharesAltarWith(source))
                {
                    if (isRoot) directRows.Add(new(link.Id, link.Kind, link.Base.DisplayName, BaseLinkState.AnchorMissing));
                    continue;
                }
                if (maxBaseLinks <= 0)
                {
                    if (isRoot) directRows.Add(new(link.Id, link.Kind, link.Base.DisplayName, BaseLinkState.Disabled));
                    continue;
                }

                if (!CrossBasePolicy.IsAllowed(AccessOf(homeBase)))
                {
                    if (isRoot) directRows.Add(new(link.Id, link.Kind, link.Base.DisplayName, BaseLinkState.NoAccess));
                    continue;
                }

                var liveMatches = index.ResolveAnchor(link.Base);
                var label = liveMatches.Count == 1 && CrossBasePolicy.IsAllowed(AccessOf(liveMatches[0])) ? BaseAnchor.From(liveMatches[0], link.Base.Name).DisplayName : link.Base.DisplayName;
                if (liveMatches.Count == 0)
                {
                    if (isRoot) directRows.Add(new(link.Id, link.Kind, label, BaseLinkState.BaseMissing));
                    continue;
                }

                if (link.Kind == CrossBaseLinkKind.AdjacentBase)
                {
                    bool anySame = false, anyAllowed = false, tooFar = false;
                    foreach (var targetBase in liveMatches)
                    {
                        if (BaseAnchor.SameBaseByAltar(targetBase, homeBase))
                        {
                            anySame = true;
                            continue;
                        }
                        if (!CrossBasePolicy.IsAllowed(AccessOf(targetBase))) continue;
                        if (CrossBasePolicy.CanBridge(source, targetBase))
                        {
                            allowedBases.Add(targetBase.Id);
                            anyAllowed = true;
                        }
                        else tooFar = true;
                    }
                    if (isRoot)
                    {
                        var state = anyAllowed ? BaseLinkState.Active : anySame ? BaseLinkState.SameBase :
                            tooFar ? BaseLinkState.OutOfReach : BaseLinkState.NoAccess;
                        directRows.Add(new(link.Id, link.Kind, label, state));
                    }
                    continue;
                }

                // Ledger or Relay remote anchor: check base authorization BEFORE probing entity existence (no unauthorized existence leak).
                var authorizedBases = liveMatches.Where(b =>
                    BaseAnchor.SameBaseByAltar(b, homeBase) || CrossBasePolicy.IsAllowed(AccessOf(b))).ToList();
                if (authorizedBases.Count == 0)
                {
                    if (isRoot) directRows.Add(new(link.Id, link.Kind, label, BaseLinkState.NoAccess));
                    continue;
                }

                var targetEntity = FindPlacedAnchor(env, link);
                if (targetEntity is null)
                {
                    if (isRoot) directRows.Add(new(link.Id, link.Kind, label, BaseLinkState.AnchorMissing));
                    continue;
                }

                var entityBase = env.BaseOf(targetEntity.Entity);
                if (entityBase is null || !link.Base.SharesAltarWith(entityBase))
                {
                    if (isRoot) directRows.Add(new(link.Id, link.Kind, label, BaseLinkState.AnchorMissing));
                    continue;
                }

                bool sameAsHome = BaseAnchor.SameBaseByAltar(entityBase, homeBase);
                if (!sameAsHome && !CrossBasePolicy.IsAllowed(AccessOf(entityBase)))
                {
                    if (isRoot) directRows.Add(new(link.Id, link.Kind, BaseAnchor.From(entityBase, link.Base.Name).DisplayName, BaseLinkState.NoAccess));
                    continue;
                }

                if (sameAsHome || targetEntity.Entity == rootLedger.Entity)
                {
                    if (isRoot) directRows.Add(new(link.Id, link.Kind, BaseAnchor.From(entityBase, link.Base.Name).DisplayName, BaseLinkState.SameBase));
                    continue;
                }

                allowedBases.Add(entityBase.Id);
                remoteRoots.Add(targetEntity.Position);
                if (link.Kind == CrossBaseLinkKind.Relay) linkedRelays.Add(targetEntity.Position);
                if (isRoot) directRows.Add(new(link.Id, link.Kind, BaseAnchor.From(entityBase, link.Base.Name).DisplayName, BaseLinkState.Active));

                // Transitive expansion for Ledger links with strict cycle detection.
                if (link.Kind == CrossBaseLinkKind.Ledger && LedgerCirculation.IsLedger(targetEntity) &&
                    visitedLedgers.Count < 128 && visitedLedgers.Add(targetEntity.Entity))
                {
                    LedgerCirculation.LedgerBindings? nextBindings = null;
                    try { nextBindings = LedgerCirculation.ReadBindings(env, targetEntity); }
                    catch (InvalidDataException) { nextBindings = null; }
                    if (nextBindings?.Links is { Count: > 0 })
                        queue.Enqueue((entityBase, nextBindings, depth + 1));
                }
            }
        }

        // Collect all physical Flame Relays inside every authorized reachable base only.
        var relayPositions = new List<WorldPosition>();
        if (env.SpawnAvailable && env.SpawnEntitiesAvailable && env.BasesAvailable)
        {
            foreach (var baseId in allowedBases)
            {
                if (index.Get(baseId) is not { } b) continue;
                if (relaysForPulse is not null)
                {
                    relayPositions.AddRange(relaysForPulse(b));
                    continue;
                }
                var anchorPos = baseId == homeBase.Id ? rootLedger.Position : new WorldPosition((b.Min.X + b.Max.X) / 2, (b.Min.Y + b.Max.Y) / 2, (b.Min.Z + b.Max.Z) / 2);
                foreach (var (info, _) in LedgerReach.FindRelays(env, b, anchorPos))
                    relayPositions.Add(info.Position);
            }
        }

        // Keep the same distinction as in the picker when removing one of several chains.
        if (directRows.Count > 1 && rootBindings?.Links is { } savedLinks)
        {
            var duplicates = directRows.GroupBy(row => (row.Name, row.Kind))
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
            for (int i = 0; i < directRows.Count; i++)
            {
                var row = directRows[i];
                if (duplicates.Contains((row.Name, row.Kind)) && savedLinks[i].TargetPosition is { } at)
                    directRows[i] = row with { Name = BaseAnchor.AtPosition(row.Name, at) };
            }
        }
        var reach = new LedgerReach(rootLedger.Position, relayPositions, chestRadius, remoteRoots);
        return new()
        {
            Home = homeBase,
            Index = index,
            AllowedBases = allowedBases,
            Reach = reach,
            LinkedRelays = linkedRelays,
            CanUseLinks = maxBaseLinks > 0 && (homeAuth is BaseAuthState.KilnManaged or BaseAuthState.ClaimedByYou) &&
                (!requireEdit || reader.Can(PlayerPermissions.EditBase)),
            LinkRows = directRows.ToArray(),
            HomeAuth = homeAuth,
            Claims = claims
        };
    }

    internal static EntityInfo? FindPlacedAnchor(ILedgerEnvironment env, CrossBaseLink link)
    {
        if (!env.SpawnAvailable || !env.SpawnEntitiesAvailable || link.TargetPosition is not { } at) return null;
        var found = env.FindEntities(link.TargetTemplate, at, 0.05, 8);
        foreach (var entity in found)
        {
            if (env.Inspect(entity) is not { Template: { } template } info || template != link.TargetTemplate) continue;
            if (!LedgerCirculation.SamePlacement(link.TargetSpawnTime, link.TargetPosition, info) ||
                !env.TryGetEntityData<LedgerCirculation.ChestMark>(entity, LedgerCirculation.AnchorKey, out var mark) ||
                mark.Id != link.TargetMark || !LedgerCirculation.SamePlacement(mark.SpawnTime, mark.Position, info)) continue;
            if (link.Kind == CrossBaseLinkKind.Ledger && (!LedgerCirculation.IsLedger(info) || !env.IsPersistent(entity))) continue;
            if (link.Kind == CrossBaseLinkKind.Relay && (!LedgerReach.IsRelayTemplate(info.TemplateName) || !env.IsPersistent(entity))) continue;
            return info;
        }
        return null;
    }

    internal static bool IsDuplicateLink(IEnumerable<CrossBaseLink> existing, CrossBaseLinkKind kind, BaseAnchor targetBase,
        EntityInfo? targetEntity)
    {
        foreach (var link in existing)
        {
            if (link.Kind != kind || !link.Base.SharesAltarWith(targetBase)) continue;
            if (kind == CrossBaseLinkKind.AdjacentBase) return true;
            if (targetEntity is not null && link.TargetTemplate == targetEntity.Template &&
                LedgerCirculation.SamePlacement(link.TargetSpawnTime, link.TargetPosition, targetEntity))
                return true;
        }
        return false;
    }
}
