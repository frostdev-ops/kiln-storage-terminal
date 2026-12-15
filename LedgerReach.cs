using System.Numerics;
using Kiln;

namespace KilnStorageTerminal;

// Flow travels from the chest or outer relay back toward its ledger.
internal readonly record struct RelayEdge(WorldPosition From, WorldPosition To);

/// <summary>One look of the Flame Relay: the template it places and where its crystal's flame sits, in model space
/// (metres from the placed origin; +Y up, +Z out of the wall a sconce hangs on). Every look is the same relay.</summary>
internal readonly record struct RelayLook(string Template, Vector3 Flame);

internal sealed class LedgerReach
{
    internal const int RelayRadius = 12;
    internal const int MaxRelays = 64;
    // Relays placed before 0.7.0 are saved with this template: it keeps its name.
    internal const string RelayTemplate = "kiln-storage-terminal.flame-relay.prop";
    // Flames from the Blender sources in art/build_relay.py: each look's crystal, as high above its base as the
    // stone relay's flame (CrystalHeight) is above its crystal's base, at that crystal's scale.
    internal static readonly RelayLook[] RelayLooks =
    [
        new(RelayTemplate, new(0, (float)RelayFlame.CrystalHeight, 0)),
        new("kiln-storage-terminal.flame-relay-sconce.prop", new(0, .235f, .235f)),
        new("kiln-storage-terminal.flame-relay-brazier.prop", new(0, .98f, 0)),
        new("kiln-storage-terminal.flame-relay-hanging.prop", new(0, -.625f, 0)),
    ];

    internal static bool IsRelayTemplate(string? templateName) =>
        templateName is not null && RelayLooks.Any(look => string.Equals(look.Template, templateName, StringComparison.OrdinalIgnoreCase));

    private readonly WorldPosition[] _centers;
    internal IReadOnlyList<WorldPosition> Centers => _centers;
    internal IReadOnlyList<RelayEdge> Edges { get; }
    /// <summary>Connected physical Flame Relays (excluding the root ledger and remote cross-base roots).</summary>
    internal int RelayCount => Edges.Count;
    /// <summary>How many initial roots seeded the reach graph (1 for the root ledger plus remote linked roots).</summary>
    internal int RootCount { get; }
    /// <summary>How far the ledger and each relay reach chests: the host's <see cref="LedgerRules.ChestReach"/>.</summary>
    internal int ChestRadius { get; }

    internal LedgerReach(WorldPosition ledger, IEnumerable<WorldPosition> relays, int? chestRadius = null,
        IEnumerable<WorldPosition>? extraRoots = null)
    {
        ChestRadius = Math.Clamp(chestRadius ?? LedgerRules.ChestReach, LedgerRules.MinChestReach, LedgerRules.MaxChestReach);
        var candidates = new HashSet<WorldPosition>(relays);
        var joined = new List<WorldPosition> { ledger };
        candidates.Remove(ledger);
        if (extraRoots is not null)
        {
            var seenRoots = new HashSet<WorldPosition> { ledger };
            foreach (var root in extraRoots)
            {
                if (!seenRoots.Add(root)) continue;
                joined.Add(root);
                candidates.Remove(root);
            }
        }
        RootCount = joined.Count;
        var edges = new List<RelayEdge>();
        int layerStart = 0;
        while (layerStart < joined.Count && edges.Count < MaxRelays)
        {
            int layerEnd = joined.Count;
            for (int head = layerStart; head < layerEnd && edges.Count < MaxRelays; head++)
            {
                var nearby = candidates.Where(p => joined[head].DistanceTo(p) <= RelayRadius)
                    .OrderBy(p => joined[head].DistanceTo(p)).ThenBy(p => p.X).ThenBy(p => p.Y).ThenBy(p => p.Z)
                    .Take(MaxRelays - edges.Count).ToArray();
                foreach (var relay in nearby)
                {
                    // The previous layer supplies the minimum hop count. Within that layer choose
                    // the shortest physical link; the established center order breaks an exact tie.
                    int parent = Nearest(joined, layerStart, layerEnd, relay, RelayRadius);
                    edges.Add(new(relay, joined[parent]));
                    joined.Add(relay);
                    candidates.Remove(relay);
                }
            }
            layerStart = layerEnd;
        }
        _centers = joined.ToArray();
        Edges = edges.ToArray();
    }

    internal RelayEdge? ChestEdge(WorldPosition chest)
    {
        int index = Nearest(_centers, 0, _centers.Length, chest, ChestRadius);
        return index < 0 ? null : new(chest, _centers[index]);
    }

    internal bool Covers(WorldPosition position) => ChestEdge(position).HasValue;

    private static int Nearest(IReadOnlyList<WorldPosition> centers, int start, int end, WorldPosition point, int radius)
    {
        int best = -1;
        double distance = radius;
        for (int i = start; i < end; i++)
        {
            double candidate = centers[i].DistanceTo(point);
            if (candidate <= distance && (best < 0 || candidate < distance))
            {
                best = i;
                distance = candidate;
            }
        }
        return best;
    }

    internal static LedgerReach Read(WorldPosition at, BaseInfo home) =>
        Read(KilnLedgerEnvironment.Instance, at, LedgerBase.From(home));

    internal static LedgerReach Read(ILedgerEnvironment env, WorldPosition at, LedgerBase home)
    {
        try
        {
            if (!env.SpawnEntitiesAvailable || !env.BasesAvailable)
                return new(at, []);
            return new(at, FindRelays(env, home, at).Select(relay => relay.Info.Position));
        }
        catch (KilnUnavailableException)
        {
            return new(at, []);
        }
    }

    /// <summary>The base's relays of every look, each with its look.</summary>
    [RequiresCapability("kiln.gamedata")]
    [RequiresCapability("spawn.entities")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("stations.read")]
    internal static List<(EntityInfo Info, RelayLook Look)> FindRelays(BaseInfo home, WorldPosition at) =>
        FindRelays(KilnLedgerEnvironment.Instance, LedgerBase.From(home), at);

    internal static List<(EntityInfo Info, RelayLook Look)> FindRelays(ILedgerEnvironment env, LedgerBase home, WorldPosition at)
    {
        var relays = new List<(EntityInfo, RelayLook)>();
        foreach (var look in RelayLooks)
            if (env.TemplateGuid(look.Template) is { } template)
                foreach (var info in FindPropEntities(env, template, home, at))
                    relays.Add((info, look));
        return relays;
    }

    [RequiresCapability("spawn.entities")]
    [RequiresCapability("kiln.spawn")]
    [RequiresCapability("stations.read")]
    internal static List<EntityInfo> FindPropEntities(Guid template, BaseInfo home, WorldPosition at) =>
        FindPropEntities(KilnLedgerEnvironment.Instance, template, LedgerBase.From(home), at);

    internal static List<EntityInfo> FindPropEntities(ILedgerEnvironment env, Guid template, LedgerBase home, WorldPosition at)
    {
        var center = new WorldPosition((home.Min.X + home.Max.X) / 2, (home.Min.Y + home.Max.Y) / 2,
            (home.Min.Z + home.Max.Z) / 2);
        double radius = center.DistanceTo(home.Max);
        if (radius <= 0)
        {
            center = at;
            radius = MaxRelays * RelayRadius;
        }
        // The native query compares squared distances. Round outward to include a boundary
        // corner even when sqrt(d²) squared is a little smaller than d².
        radius = Math.BitIncrement(radius);
        // Grow a full buffer before filtering by base; another base can share its bounding sphere.
        int capacity = 64;
        IReadOnlyList<EntityId> found;
        do
        {
            found = env.FindEntities(template, center, radius, capacity);
            if (found.Count < capacity || capacity == 1 << 20) break;
            capacity *= 2;
        } while (true);
        var matches = new List<EntityInfo>();
        foreach (var prop in found)
            if (env.Inspect(prop) is { Template: { } actual } info && actual == template &&
                env.BaseOf(prop) is { } propBase && BaseAnchor.SameBaseByAltar(propBase, home))
                matches.Add(info);
        return matches;
    }
}
