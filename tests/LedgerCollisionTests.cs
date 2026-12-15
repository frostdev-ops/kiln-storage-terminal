using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Kiln;
using Xunit;

namespace KilnStorageTerminal.Tests;

public sealed class LedgerCollisionTests
{
    private const string Mod = "kiln-storage-terminal";
    private const string ShapeName = "flamebound-ledger:box:0,0.347,0.03:0.438,0.341,0.308";
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "KilnStorageTerminal.mod");

    [Fact]
    public void PlacedAndPlacementCollisionFollowTheLedgerModelNotTheClonedChest()
    {
        var pack = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "content/ledger.json")))!;
        var template = Assert.Single(pack["templates"]!["add"]!.AsArray())!;
        Assert.Equal("31608ff9-34ff-5999-b35b-61d0db83b609", (string?)template["guid"]);
        Assert.Equal("item:Prop_Storage_24_T1_Box", (string?)template["base"]);
        var fields = template["fields"]!;
        const string placed = "ColliderResourceComponent.colliders[0]";
        Assert.NotNull(fields[$"{placed}.dataArray[0].shape.halfSize.y"]);
        var placing = pack["itemdata"]![$"{Mod}.flamebound-ledger"]!;
        const string cursor = "equipment.placementColliders[0]";
        var (min, max) = ModelBounds();
        foreach (var (axis, lo, hi) in new[] { ("x", min.X, max.X), ("y", min.Y, max.Y), ("z", min.Z, max.Z) })
        {
            var centre = (float)fields[$"{placed}.dataArray[0].offset.{axis}"]!;
            var half = (float)fields[$"{placed}.dataArray[0].shape.halfSize.{axis}"]!;
            // Round the model's bounds outward to a millimetre: no invisible chest-sized step above it.
            Assert.InRange(lo - (centre - half), -0.00001f, 0.00101f);
            Assert.InRange(centre + half - hi, -0.00001f, 0.00101f);
            Assert.Equal(centre, (float)placing[$"{cursor}.dataArray[0].offset.{axis}"]!);
            Assert.Equal(half, (float)placing[$"{cursor}.dataArray[0].shape.halfSize.{axis}"]!);
            var item = pack["items"]!["add"]![0]!["fields"]!;
            Assert.InRange(Math.Abs((float)item[$"equipment.placementAABBmin.{axis}"]! - (centre - half)), 0, 0.00001f);
            Assert.InRange(Math.Abs((float)item[$"equipment.placementAABBmax.{axis}"]! - (centre + half)), 0, 0.00001f);
        }
        // Jolt caches by hash: never reuse the chest's shape, or a prior geometry's shape.
        var hash = BlockIds.Fnv(BlockIds.Derive(Mod, "collider", ShapeName));
        Assert.NotEqual(1060805364u, hash); // the cloned chest's hash, read offline from the game
        Assert.Equal(hash, (uint)fields[$"{placed}.joltObjects[0].hash"]!);
        Assert.Equal(hash, (uint)placing[$"{cursor}.joltObjects[0].hash"]!);
        Assert.Equal(1, (int)fields["InventorySetup.availableSlotCount"]!);
    }

    [Fact]
    public void ReleaseManifestComesFromThePublishedSdkAndKeepsTheRuntimeFloor()
    {
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "KilnStorageTerminal.kiln.mod.json")))!;
        Assert.Equal("0.10.0", (string?)manifest["version"]);
        Assert.Equal("0.2.62", (string?)manifest["apiVersion"]);
        Assert.Equal(">=0.2.0-dev.33.5", (string?)manifest["dependencies"]!["kiln"]);
        Assert.StartsWith("0.2.0-dev.33.5+", (string?)manifest["kilnBuild"]!["version"]);
        Assert.Equal("0.2.62", (string?)manifest["kilnBuild"]!["api"]);
        Assert.Equal("https://www.nexusmods.com/enshrouded/mods/438", (string?)manifest["url"]);
        Assert.Equal("github", (string?)manifest["updates"]?["provider"]);
        Assert.Equal("frostdev-ops/kiln-storage-terminal", (string?)manifest["updates"]?["repository"]);
        Assert.Equal("kiln-storage-terminal-{version}.zip", (string?)manifest["updates"]?["asset"]);
    }

    private static (Vector3 Min, Vector3 Max) ModelBounds()
    {
        var bytes = File.ReadAllBytes(Path.Combine(Folder, "assets/models/flamebound-ledger.glb"));
        var gltf = JsonNode.Parse(Encoding.UTF8.GetString(bytes, 20, BitConverter.ToInt32(bytes, 12)))!;
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var node in gltf["nodes"]!.AsArray())
        {
            // This export has independent mesh nodes, no hierarchy, matrices or scale. Rotation is not baked.
            Assert.Null(node!["children"]);
            Assert.Null(node["matrix"]);
            Assert.Null(node["scale"]);
            if (node["mesh"] is not { } mesh) continue;
            var rotation = node["rotation"] is { } q ? new Quaternion((float)q[0]!, (float)q[1]!, (float)q[2]!, (float)q[3]!) : Quaternion.Identity;
            var translation = node["translation"] is { } t ? Vec(t) : Vector3.Zero;
            foreach (var primitive in gltf["meshes"]![(int)mesh]!["primitives"]!.AsArray())
            {
                var accessor = gltf["accessors"]![(int)primitive!["attributes"]!["POSITION"]!]!;
                var lo = Vec(accessor["min"]!);
                var hi = Vec(accessor["max"]!);
                for (var i = 0; i < 8; i++)
                {
                    var corner = Vector3.Transform(new Vector3((i & 1) != 0 ? hi.X : lo.X, (i & 2) != 0 ? hi.Y : lo.Y, (i & 4) != 0 ? hi.Z : lo.Z), rotation) + translation;
                    corner.X = -corner.X; // modelcook mirrors glTF X into the game's axes
                    min = Vector3.Min(min, corner);
                    max = Vector3.Max(max, corner);
                }
            }
        }
        return (min, max);
    }

    private static Vector3 Vec(JsonNode n) => new((float)n[0]!, (float)n[1]!, (float)n[2]!);
}
