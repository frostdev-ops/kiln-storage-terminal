using System.Numerics;
using Kiln;

namespace KilnStorageTerminal;

internal sealed class RelayFlame
{
    internal const int ViewDistance = 36;
    // The longest link a mote follows: a relay's 12 m hop, or a chest at the most chest reach a host may set (16 m).
    internal const int LongestLink = LedgerRules.MaxChestReach > LedgerReach.RelayRadius
        ? LedgerRules.MaxChestReach : LedgerReach.RelayRadius;
    // Network recipients are measured from the raised emitter. Keep the ground-level
    // visibility decision valid even for a viewer directly below the far end of a link.
    internal const float GlowSendRadius = ViewDistance + 1;
    internal const float FlowSendRadius = ViewDistance + LongestLink + 2;
    internal const int PulseMs = 3600;
    // The stock sprite follows the link in this time. The hook uses the same time
    // to recover link length and fits each mote's own flight within the budget.
    internal const float FlightSeconds = 8f;
    // The fastest mote a client accepts: the longest link plus room for the emitters' heights, in the flight time.
    internal const float MaxSpeed = (LongestLink + 4) / FlightSeconds;
    // Model-space heights at the centres of the stone relay's crystal and the ledger's
    // raised flame seal, from the Blender sources in art/. Each relay look's flame: LedgerReach.RelayLooks.
    internal const double CrystalHeight = .72;
    internal const double SealHeight = .632;
    private const double ChestHeight = 1.05;
    private static readonly Vector3 ChestLift = new(0, (float)ChestHeight, 0);
    internal const int FlowBudget = 24;
    internal const int GlowBudget = 12;
    internal const double FlowLifetime = PulseMs / 1000d + FlightSeconds;
    internal const double GlowLifetime = 3.1;

    private readonly ILedgerEnvironment _env;
    private long _nextPulse;
    private int _flowCursor;
    private int _glowCursor;
    private sealed record SavedChest(BaseId Home, Guid Template, WorldPosition Position);

    internal RelayFlame() : this(KilnLedgerEnvironment.Instance) { }
    internal RelayFlame(ILedgerEnvironment env) => _env = env ?? throw new ArgumentNullException(nameof(env));

    internal void Tick(Action<EntityId, LedgerParticlePulse> send)
    {
        long now = _env.TickCount64;
        if (now < _nextPulse) return;
        _nextPulse = now + PulseMs;
        if (_env.IsRemoteClient || !_env.PlayersAvailable || !_env.WorldAvailable ||
            !_env.BasesAvailable || !_env.SpawnAvailable || !_env.SpawnEntitiesAvailable) return;
        try
        {
            var observers = _env.AllPlayers().Where(p => p.InGame)
                .Select(p => (Player: p, Position: _env.WorldPositionOf(p.Entity)))
                .Where(p => p.Position.HasValue).ToArray();
            if (observers.Length == 0) return;
            if (_env.TemplateGuid(LedgerCirculation.LedgerTemplate) is not { } ledgerGuid) return;

            var allBases = _env.AllBases();
            var baseIndex = new LiveBaseIndex(allBases);
            var viewers = observers.Select(p => p.Position!.Value).ToArray();
            Dictionary<Guid, SavedChest>? marked = null;
            var lifts = new Dictionary<WorldPosition, Vector3>();
            var baseRelays = new Dictionary<BaseId, List<(EntityInfo Info, RelayLook Look)>>();
            var baseLedgers = new Dictionary<BaseId, List<EntityInfo>>();

            foreach (var home in allBases)
            {
                var nearby = viewers.Where(v => NearBase(v, home)).ToArray();
                if (nearby.Length == 0) continue;
                var found = LedgerReach.FindRelays(_env, home, nearby[0]);
                baseRelays[home.Id] = found;
                foreach (var (info, look) in found)
                    lifts[info.Position] = Lift(Turn(_env.WorldTransformOf(info.Entity), info.YawDegrees), look.Flame);
                var ledgers = LedgerReach.FindPropEntities(_env, ledgerGuid, home, nearby[0]);
                baseLedgers[home.Id] = ledgers;
                foreach (var placed in ledgers)
                    lifts[placed.Position] = new(0, (float)SealHeight, 0);
            }

            if (_env.EntityDataAvailable && _env.WorldDataReady)
                marked = ReadMarkedChests(_env);

            // Compute visible links and glows per observer so cross-base links are only shown to observers authorized for them.
            var perObserver = new Dictionary<EntityId, (HashSet<WorldPosition> Glows, HashSet<RelayEdge> Streams)>();
            foreach (var obs in observers)
                perObserver[obs.Player.Entity] = ([], []);

            foreach (var (homeId, ledgers) in baseLedgers)
            {
                if (ledgers.Count == 0 || baseIndex.Get(homeId) is not { } home) continue;
                var localRelays = baseRelays.GetValueOrDefault(homeId)?.Select(r => r.Info.Position).ToList() ?? [];
                foreach (var placed in ledgers)
                {
                    LedgerCirculation.LedgerBindings? bindings = null;
                    if (_env.EntityDataAvailable && _env.WorldDataReady)
                    {
                        try { bindings = LedgerCirculation.ReadBindings(_env, placed); }
                        catch (InvalidDataException) { bindings = null; }
                    }
                    bool hasCrossBase = bindings?.Links is { Count: > 0 } && LedgerRules.MaxBaseLinks > 0;

                    if (!hasCrossBase)
                    {
                        var reach = new LedgerReach(placed.Position, localRelays);
                        IEnumerable<RelayEdge> links = marked is not null
                            ? CollectLinks(placed, new HashSet<BaseId> { homeId }, reach, marked)
                            : reach.Edges;
                        foreach (var (player, pos) in observers)
                        {
                            var eye = pos!.Value;
                            if (!NearBase(eye, home)) continue;
                            var target = perObserver[player.Entity];
                            CollectVisible(reach, links, [eye], target.Glows, target.Streams);
                        }
                        continue;
                    }

                    foreach (var (player, pos) in observers)
                    {
                        var eye = pos!.Value;
                        var net = CrossBaseNetwork.Resolve(_env, placed, home, player, requireEdit: false, bindings, LedgerRules.MaxBaseLinks);
                        // Ensure lifts exist for relays in any linked base visible to this observer.
                        foreach (var allowedId in net.AllowedBases)
                        {
                            if (baseRelays.ContainsKey(allowedId) || baseIndex.Get(allowedId) is not { } linkedBase) continue;
                            if (!NearBase(eye, linkedBase)) continue;
                            var found = LedgerReach.FindRelays(_env, linkedBase, eye);
                            baseRelays[allowedId] = found;
                            foreach (var (info, look) in found)
                                lifts[info.Position] = Lift(Turn(_env.WorldTransformOf(info.Entity), info.YawDegrees), look.Flame);
                        }
                        if (!net.AllowedBases.Any(id => baseIndex.Get(id) is { } b && NearBase(eye, b))) continue;
                        IEnumerable<RelayEdge> links = marked is not null
                            ? CollectLinks(placed, net.AllowedBases, net.Reach, marked)
                            : net.Reach.Edges;
                        var target = perObserver[player.Entity];
                        CollectVisible(net.Reach, links, [eye], target.Glows, target.Streams);
                    }
                }
            }

            foreach (var (player, position) in observers)
            {
                var eye = position!.Value;
                var (glows, streams) = perObserver[player.Entity];
                if (glows.Count == 0 && streams.Count == 0) continue;

                var visible = streams.OrderBy(e => e.From.X).ThenBy(e => e.From.Y).ThenBy(e => e.From.Z)
                    .ThenBy(e => e.To.X).ThenBy(e => e.To.Y).ThenBy(e => e.To.Z).ToArray();
                var flows = new List<LedgerParticleFlight>();
                foreach (var edge in Rotate(visible, FlowBudget, ref _flowCursor))
                {
                    if (!InView(edge, eye)) continue;
                    if (!Flight(edge, lifts, out var origin, out var orientation, out var speed)) continue;
                    flows.Add(new(origin, orientation, speed));
                }

                var flames = glows.OrderBy(p => p.X).ThenBy(p => p.Y).ThenBy(p => p.Z).ToArray();
                var lights = Rotate(flames, GlowBudget, ref _glowCursor)
                    .Where(at => eye.DistanceTo(at) <= ViewDistance)
                    .Select(at => Lifted(at, lifts)).ToArray();

                if (flows.Count != 0 || lights.Length != 0) send(player.Entity, new(eye, flows.ToArray(), lights));
            }
        }
        catch (KilnUnavailableException) { } // A world or relay channel may close between sampling and playing.
    }

    internal static WorldPosition Raised(WorldPosition at, double height) => new(at.X, at.Y + height, at.Z);

    // Where motes leave and glow: a relay's flame or the ledger's seal, else a chest's lid.
    internal static WorldPosition Lifted(WorldPosition at, IReadOnlyDictionary<WorldPosition, Vector3> lifts)
    {
        var lift = lifts.GetValueOrDefault(at, ChestLift);
        return new(at.X + lift.X, at.Y + lift.Y, at.Z + lift.Z);
    }

    // A placed relay's turn: its whole rotation (a sconce faces out of its wall), else its yaw.
    internal static Quaternion Turn(EntityTransform? transform, float yawDegrees) =>
        transform is { Rotation: var rotation } && IsRotation(rotation)
            ? rotation : Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawDegrees * (MathF.PI / 180));

    // A model-space flame turned with its relay. A quaternion that is not a rotation leaves the flame upright.
    internal static Vector3 Lift(Quaternion rotation, Vector3 flame) =>
        IsRotation(rotation) ? Vector3.Transform(flame, Quaternion.Normalize(rotation)) : flame;

    private static bool IsRotation(Quaternion q) =>
        float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W) &&
        Math.Abs(q.LengthSquared() - 1) < .01f;

    internal void Clear()
    {
        _nextPulse = 0;
        _flowCursor = _glowCursor = 0;
    }

    // Sample only the mod's saved chest markers, once for all the nearby ledgers. Inventory
    // contents and player bags are unnecessary for the ambient effect.
    private static Dictionary<Guid, SavedChest> ReadMarkedChests(ILedgerEnvironment env)
    {
        var chests = new Dictionary<Guid, SavedChest>();
        foreach (var entity in env.EntityDataEntities())
        {
            if (!env.TryGetEntityData<LedgerCirculation.ChestMark>(entity, LedgerCirculation.ChestKey, out var mark) ||
                !env.IsPersistent(entity) || env.Inspect(entity) is not { Template: { } template } info ||
                !LedgerCirculation.IsStorageChest(template) ||
                !LedgerCirculation.SamePlacement(mark.SpawnTime, mark.Position, info) ||
                env.BaseOf(entity) is not { } home) continue;
            chests.TryAdd(mark.Id, new(home.Id, template, info.Position));
        }
        return chests;
    }

    [RequiresCapability("kiln.saves")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("stations.read")]
    internal static IReadOnlyList<RelayEdge> Links(EntityInfo ledger, BaseId home, LedgerReach reach) =>
        CollectLinks(KilnLedgerEnvironment.Instance, ledger, new HashSet<BaseId> { home }, reach, ReadMarkedChests(KilnLedgerEnvironment.Instance));

    private IReadOnlyList<RelayEdge> CollectLinks(EntityInfo ledger, IReadOnlySet<BaseId> allowedBases, LedgerReach reach,
        Dictionary<Guid, SavedChest> chests) =>
        CollectLinks(_env, ledger, allowedBases, reach, chests);

    private static IReadOnlyList<RelayEdge> CollectLinks(ILedgerEnvironment env, EntityInfo ledger, IReadOnlySet<BaseId> allowedBases,
        LedgerReach reach, Dictionary<Guid, SavedChest> chests)
    {
        LedgerCirculation.LedgerBindings? bindings;
        try { bindings = LedgerCirculation.ReadBindings(env, ledger); }
        catch (InvalidDataException) { return reach.Edges; }
        if (bindings is null) return reach.Edges;
        var edges = new List<RelayEdge>(reach.Edges);
        foreach (var link in bindings.Chests)
        {
            if (chests.TryGetValue(link.Id, out var chest) && chest.Template == link.Template &&
                allowedBases.Contains(chest.Home) && reach.ChestEdge(chest.Position) is { } edge)
                edges.Add(edge);
        }
        return edges;
    }

    internal static void CollectVisible(LedgerReach reach, IEnumerable<RelayEdge> links, WorldPosition[] viewers,
        HashSet<WorldPosition> glows, HashSet<RelayEdge> streams)
    {
        foreach (var at in reach.Centers.Skip(reach.RootCount))
            if (viewers.Any(v => v.DistanceTo(at) <= ViewDistance)) glows.Add(at);
        foreach (var link in links)
            if (viewers.Any(v => InView(link, v))) streams.Add(link);
    }

    internal static bool Flight(RelayEdge edge, IReadOnlyDictionary<WorldPosition, Vector3> lifts,
        out WorldPosition origin, out Quaternion orientation, out float speed)
    {
        origin = Lifted(edge.From, lifts);
        orientation = Quaternion.Identity;
        speed = 0;
        double gap = edge.From.DistanceTo(edge.To);
        if (!double.IsFinite(gap) || gap < .01 || gap > LongestLink + .001) return false;

        var receiver = Lifted(edge.To, lifts);
        var delta = new Vector3((float)(receiver.X - origin.X), (float)(receiver.Y - origin.Y), (float)(receiver.Z - origin.Z));
        float length = delta.Length();
        if (length < .01f) return false;
        var dir = delta / length;
        // Rotate local up onto the link. atan2 handles vertical and almost-vertical
        // links without cancellation near the downward pole.
        float horizontal = MathF.Sqrt(dir.X * dir.X + dir.Z * dir.Z);
        var axis = horizontal == 0 ? Vector3.UnitX : new Vector3(dir.Z / horizontal, 0, -dir.X / horizontal);
        orientation = Quaternion.CreateFromAxisAngle(axis, MathF.Atan2(horizontal, dir.Y));
        speed = length / FlightSeconds;
        return true;
    }

    internal static bool InView(RelayEdge edge, WorldPosition eye)
    {
        double dx = edge.To.X - edge.From.X, dy = edge.To.Y - edge.From.Y, dz = edge.To.Z - edge.From.Z;
        double lengthSquared = dx * dx + dy * dy + dz * dz;
        if (lengthSquared < .0001) return false;
        double t = Math.Clamp(((eye.X - edge.From.X) * dx + (eye.Y - edge.From.Y) * dy +
            (eye.Z - edge.From.Z) * dz) / lengthSquared, 0, 1);
        return eye.DistanceTo(new(edge.From.X + t * dx, edge.From.Y + t * dy, edge.From.Z + t * dz)) <= ViewDistance;
    }

    // Stable ordering and a rotating start give every visible link a turn, including those
    // in a second player's base when an earlier base alone would exhaust the pulse budget.
    internal static T[] Rotate<T>(T[] candidates, int budget, ref int cursor)
    {
        if (candidates.Length <= budget) { cursor = 0; return candidates; }
        cursor %= candidates.Length;
        var chosen = new T[budget];
        for (int i = 0; i < chosen.Length; i++)
        {
            chosen[i] = candidates[cursor];
            cursor = (cursor + 1) % candidates.Length;
        }
        return chosen;
    }

    private static bool NearBase(WorldPosition v, LedgerBase home) =>
        v.X >= home.Min.X - ViewDistance && v.X <= home.Max.X + ViewDistance &&
        v.Y >= home.Min.Y - ViewDistance && v.Y <= home.Max.Y + ViewDistance &&
        v.Z >= home.Min.Z - ViewDistance && v.Z <= home.Max.Z + ViewDistance;
}
