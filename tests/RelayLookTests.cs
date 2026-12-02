using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Kiln;
using Xunit;

namespace KilnStorageTerminal.Tests;

// 0.7.0: the Flame Relay in four looks (the stone relay, a wall sconce, a brazier and a hanging lantern), one relay kind.
public sealed class RelayLookTests
{
    private const string Mod = "kiln-storage-terminal";
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "KilnStorageTerminal.mod");

    private static readonly (string Block, string Surface)[] Looks =
        [("flame-relay", "floor"), ("flame-relay-sconce", "wall"), ("flame-relay-brazier", "floor"), ("flame-relay-hanging", "ceiling")];

    private static JsonObject Props() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "blocks/relay.json")))!["props"]!.AsObject();

    [Fact]
    public void EveryLookIsOneRelayKindAndTheStoneRelayKeepsItsTemplate()
    {
        Assert.Equal(Looks.Select(l => $"{Mod}.{l.Block}.prop"), LedgerReach.RelayLooks.Select(l => l.Template));
        // Relays placed with 0.6.0 and earlier are saved with this template: it must never change.
        Assert.Equal("kiln-storage-terminal.flame-relay.prop", LedgerReach.RelayTemplate);
        Assert.Equal(LedgerReach.RelayTemplate, LedgerReach.RelayLooks[0].Template);
        Assert.DoesNotContain(LedgerReach.RelayLooks, look => look.Template == LedgerCirculation.LedgerTemplate);
    }

    [Fact]
    public void EachLookPlacesOnItsSurfaceForTheStoneRelaysRecipe()
    {
        var props = Props();
        Assert.Equal(Looks.Select(l => l.Block).Order(), props.Select(p => p.Key).Order());
        // Since 0.7.2 the relays' recipes are in content/ledger.json (a block's recipe can't name the knowledge that
        // unlocks it): RecipeUnlockTests.
        var stone = RecipeUnlockTests.Recipe("flame-relay");
        foreach (var (block, surface) in Looks)
        {
            var prop = props[block]!;
            Assert.Equal(surface, (string?)prop["placement"]!["on"]);
            Assert.True((bool)prop["placement"]!["inBase"]!, block);
            Assert.Null(prop["recipe"]);
            var recipe = RecipeUnlockTests.Recipe(block);
            Assert.Equal(stone["inputs"]!.ToJsonString(), recipe["inputs"]!.ToJsonString());
            Assert.Equal(stone["menuGroup"]!.ToJsonString(), recipe["menuGroup"]!.ToJsonString());
            Assert.False(string.IsNullOrWhiteSpace((string?)prop["name"]), block);
            Assert.Contains("twelve metres", (string?)prop["description"]);
        }
        Assert.Equal(Looks.Length, props.Select(p => (string?)p.Value!["name"]).Distinct().Count());
    }

    [Fact]
    public void EveryModelIsTheModsOwnAndCookedUnderItsDerivedGuid()
    {
        var cook = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "assets/cook.json")))!["steps"]!.AsArray();
        var assets = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "assets/assets.json")))!["entries"]!.AsArray();
        foreach (var (block, _) in Looks)
        {
            var visual = Props()[block]!["visual"]!;
            Assert.Null(visual["like"]);
            var model = (string)visual["model"]!;
            Assert.Equal($"assets/models/{block}.glb", model);
            Assert.True(File.Exists(Path.Combine(Folder, model)), model);
            Assert.True(File.Exists(Path.Combine(Folder, (string)visual["icon"]!)), block);
            Assert.True(File.Exists(Path.Combine(Folder, $"blocks/{block}.materials.json")), block);
            Assert.Contains(cook, s => (string?)s!["gltf"] == $"models/{block}.glb" && (string?)s["name"] == $"assets/models/{block}" &&
                (string?)s["stem"] == block && (string?)s["mode"] == "new" && (string?)s["materials"] == "gltf");
            var guid = BlockIds.Derive(Mod, "model", $"assets/models/{block}").ToString();
            Assert.Contains(assets, e => (string?)e!["guid"] == guid && (string?)e["file"] == $"cooked/{block}.bin" &&
                (string?)e["type"] == "keen::RenderModel");
            Assert.Contains(assets, e => (string?)e!["kind"] == "blob" && (string?)e["file"] == $"cooked/{block}.blob");
        }
        // Placed 0.6.0 relays and their items name this model.
        Assert.Equal("bc2f53dd-878e-5958-9c23-c4064dbc1487", BlockIds.Derive(Mod, "model", "assets/models/flame-relay").ToString());
    }

    [Fact]
    public void EachFlameSitsInItsLooksAmberCrystal()
    {
        foreach (var look in LedgerReach.RelayLooks)
        {
            var block = look.Template[(Mod.Length + 1)..^".prop".Length];
            var (min, max) = AmberBounds(Path.Combine(Folder, $"assets/models/{block}.glb"));
            // The flame is in the game's model space; modelcook mirrors x from the glTF's into it.
            var inGltf = look.Flame with { X = -look.Flame.X };
            Assert.True(Vector3.Clamp(inGltf, min, max) == inGltf, $"{block}: flame {look.Flame} outside its amber {min}..{max} (glTF space)");
        }
        Assert.Equal(new Vector3(0, (float)RelayFlame.CrystalHeight, 0), LedgerReach.RelayLooks[0].Flame);
    }

    [Fact]
    public void EveryFlameStaysWithinWhatAClientAccepts()
    {
        // Glows are chosen by the relay's own position within the view distance, then lifted to the flame.
        foreach (var look in LedgerReach.RelayLooks)
            Assert.InRange(look.Flame.Length(), 0, RelayFlame.GlowSendRadius - RelayFlame.ViewDistance);
        Assert.True(LedgerReach.RelayLooks.Single(l => l.Template.EndsWith("-sconce.prop")).Flame.Z > .1f, "a sconce's flame stands out from the wall (+Z)");
        Assert.True(LedgerReach.RelayLooks.Single(l => l.Template.EndsWith("-hanging.prop")).Flame.Y < -.3f, "a hanging relay's flame hangs below the ceiling");
    }

    [Fact]
    public void TheFlameTurnsWithTheRelay()
    {
        var sconce = LedgerReach.RelayLooks[1].Flame;
        var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var turned = RelayFlame.Lift(quarter, sconce);
        Assert.InRange(Vector3.Distance(new(sconce.Z, sconce.Y, -sconce.X), turned), 0, 1e-5f);
        // The stone relay's flame is on its axis: any turn leaves it where 0.6.0 put it.
        var stone = RelayFlame.Lift(Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.1f), LedgerReach.RelayLooks[0].Flame);
        Assert.InRange(Vector3.Distance(new(0, (float)RelayFlame.CrystalHeight, 0), stone), 0, 1e-5f);
        // A broken rotation falls back to upright.
        Assert.Equal(sconce, RelayFlame.Lift(new Quaternion(float.NaN, 0, 0, 1), sconce));
        Assert.Equal(sconce, RelayFlame.Lift(default, sconce));
        // Without a transform the relay's yaw turns it, as the placed entity reports it.
        Assert.InRange(Math.Abs(Quaternion.Dot(quarter, RelayFlame.Turn(null, 90))), 1 - 1e-6f, 1 + 1e-6f);
        var tilted = new EntityTransform(default, Quaternion.CreateFromAxisAngle(Vector3.UnitX, .3f), Vector3.One);
        Assert.Equal(tilted.Rotation, RelayFlame.Turn(tilted, 90));
    }

    [Fact]
    public void MotesLeaveAndGlowAtEachLooksFlame()
    {
        WorldPosition ledger = new(0, 10, 0), hanging = new(0, 14, 9), sconce = new(0, 11, -9);
        var hangingLift = LedgerReach.RelayLooks[3].Flame;
        var sconceLift = RelayFlame.Lift(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI), LedgerReach.RelayLooks[1].Flame);
        var lifts = new Dictionary<WorldPosition, Vector3>
        {
            [ledger] = new(0, (float)RelayFlame.SealHeight, 0),
            [hanging] = hangingLift,
            [sconce] = sconceLift,
        };
        var reach = new LedgerReach(ledger, [hanging, sconce]);
        Assert.Equal(2, reach.RelayCount);
        Assert.True(RelayFlame.Flight(new(hanging, ledger), lifts, out var start, out var rotation, out float speed));
        Assert.InRange(start.DistanceTo(new(0, 14 + hangingLift.Y, 9)), 0, 1e-5);
        var end = Vector3.Transform(Vector3.UnitY, rotation) * speed * RelayFlame.FlightSeconds;
        Assert.InRange(new WorldPosition(start.X + end.X, start.Y + end.Y, start.Z + end.Z).DistanceTo(new(0, 10 + RelayFlame.SealHeight, 0)), 0, 1e-4);
        Assert.True(RelayFlame.Flight(new(sconce, ledger), lifts, out start, out _, out _));
        Assert.InRange(start.DistanceTo(new(sconceLift.X, 11 + sconceLift.Y, -9 + sconceLift.Z)), 0, 1e-5);
        Assert.InRange(RelayFlame.Lifted(sconce, lifts).DistanceTo(start), 0, 1e-9);
        // A chest has no flame: motes leave its lid.
        WorldPosition chest = new(3, 10, 0);
        Assert.InRange(RelayFlame.Lifted(chest, lifts).DistanceTo(RelayFlame.Raised(chest, 1.05)), 0, 1e-6);
    }

    [Fact]
    public void ReachIsMeasuredFromWhereTheRelayIsPlacedForEveryLook()
    {
        // A hanging relay 12 m from the ledger joins even though its crystal hangs lower; 12.01 m does not.
        WorldPosition ledger = new(0, 0, 0);
        Assert.Equal(1, new LedgerReach(ledger, [new(0, 12, 0)]).RelayCount);
        Assert.Equal(0, new LedgerReach(ledger, [new(0, 12.01, 0)]).RelayCount);
    }

    // The box around the model's amber primitives (materials named for amber or honey), in model space.
    private static (Vector3 Min, Vector3 Max) AmberBounds(string glb)
    {
        var bytes = File.ReadAllBytes(glb);
        Assert.Equal("glTF", Encoding.ASCII.GetString(bytes, 0, 4));
        int length = BitConverter.ToInt32(bytes, 12);
        Assert.Equal("JSON", Encoding.ASCII.GetString(bytes, 16, 4));
        var gltf = JsonNode.Parse(Encoding.UTF8.GetString(bytes, 20, length))!;
        var materials = gltf["materials"]!.AsArray().Select(m => (string?)m!["name"] ?? "").ToArray();
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var node in gltf["nodes"]!.AsArray())
        {
            if (node!["mesh"] is not { } meshIndex) continue;
            Assert.Null(node["rotation"]);
            Assert.Null(node["scale"]);
            var t = node["translation"]?.AsArray().Select(v => (float)v!).ToArray() ?? [0, 0, 0];
            var offset = new Vector3(t[0], t[1], t[2]);
            foreach (var primitive in gltf["meshes"]![(int)meshIndex]!["primitives"]!.AsArray())
            {
                var name = materials[(int)primitive!["material"]!];
                if (!name.Contains("amber", StringComparison.OrdinalIgnoreCase) && !name.Contains("honey", StringComparison.OrdinalIgnoreCase)) continue;
                var accessor = gltf["accessors"]![(int)primitive["attributes"]!["POSITION"]!]!;
                var lo = accessor["min"]!.AsArray().Select(v => (float)v!).ToArray();
                var hi = accessor["max"]!.AsArray().Select(v => (float)v!).ToArray();
                min = Vector3.Min(min, new Vector3(lo[0], lo[1], lo[2]) + offset);
                max = Vector3.Max(max, new Vector3(hi[0], hi[1], hi[2]) + offset);
            }
        }
        Assert.True(min.X <= max.X, $"{glb}: no amber primitive");
        return (min, max);
    }
}
