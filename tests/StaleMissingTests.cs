using Kiln;
using Kiln.TestKit;
using Xunit;

namespace KilnStorageTerminal.Tests;

// Oryx593 (0.6.0): two bound chests of 23 showed "missing or picked up" while they stood where they were bound;
// unbinding and binding them again fixed it. After a restart Kiln.Saves gives a chest's saved data to a loaded chest of
// the same kind within 0.5 m of where it was saved: on a read (any mod's EntityData read of that chest, the ledger's own
// Scan nearby included), the first such record, not the nearest (Kiln.Saves EntityTable.FindOrMatch). Two chests of one
// kind side by side (a stacked or packed storage wall) can so come back with each other's marks. Each mark still names
// the place its chest was bound at, which no longer matches the chest that carries it: both bindings read as missing.
// The kit cannot save fake entities across a harness restart, so these tests set up the state that restart leaves.
public sealed class StaleMissingTests
{
    private static readonly Guid SmallChest = new("65baa890-022a-454b-9cb7-b92cb8c06cd4");
    private static readonly Guid LargeChest = new("bdebd6a9-9e59-4c65-b056-ad0070db97dc");
    // A, B and E are each within Kiln's 0.5 m of the others; C is 0.5 m above A; F is 3 m from A.
    private static readonly WorldPosition A = new(10, 2, 10), B = new(10.5, 2, 10), C = new(10, 2.5, 10),
        E = new(10.25, 2, 10.4), F = new(13, 2, 10);

    private static (KilnHarness Kiln, ModHandle Mod) Start()
    {
        var kiln = new KilnHarness();
        try
        {
            var mod = kiln.Load<KilnStorageTerminalMod>();
            kiln.Spawned.AddTemplate("Small Chest", TemplateKind.Prop, "Small Chest", SmallChest);
            kiln.Spawned.AddTemplate("Large Chest", TemplateKind.Prop, "Large Chest", LargeChest);
            kiln.Step();
            return (kiln, mod);
        }
        catch
        {
            // one harness at a time per process: a start that fails must not leave the next test waiting for this one
            kiln.Dispose();
            throw;
        }
    }

    // A chest the game loaded from its save: no SpawnTime (so a mark written for it has none either).
    private static EntityId Restored(KilnHarness kiln, WorldPosition at, string template = "Small Chest")
    {
        var placed = Spawn.TryEntity(template, at);
        Assert.True(placed.Ok, placed.Reason);
        kiln.Entities.Remove<Kiln.Ecs.SpawnTime>(placed.Entity);
        Assert.Null(Spawn.Inspect(placed.Entity)!.SpawnTime);
        return placed.Entity;
    }

    private static LedgerCirculation.ChestMark MarkFor(Guid id, WorldPosition at) => new(id, null, at);

    private static LedgerCirculation.ChestMark? MarkOn(EntityId chest) =>
        EntityData.TryGet<LedgerCirculation.ChestMark>(chest, LedgerCirculation.ChestKey, out var mark) ? mark : null;

    private static LedgerCirculation.LedgerBindings Bindings(params Guid[] ids) =>
        new(null, ids.Select((id, i) => new LedgerCirculation.ChestBinding(id, SmallChest, $"Chest {i}", Paid: true)).ToList());

    [Fact]
    public void NeighbouringChestsThatCameBackWithEachOthersMarksAreNotMissing()
    {
        var (kiln, mod) = Start();
        using var _ = kiln;
        kiln.As(mod, () =>
        {
            Guid idA = Guid.NewGuid(), idB = Guid.NewGuid();
            var chestA = Restored(kiln, A);
            var chestB = Restored(kiln, B);
            // What the restart left: each chest carries its neighbour's mark.
            EntityData.Set(chestA, LedgerCirculation.ChestKey, MarkFor(idB, B));
            EntityData.Set(chestB, LedgerCirculation.ChestKey, MarkFor(idA, A));

            var links = Bindings(idA, idB);
            var placed = LedgerCirculation.FindPlaced(links);
            Assert.True(placed.ContainsKey(idA) && placed.ContainsKey(idB), "Both bound chests stand where they were bound.");
            Assert.Equal((chestA, chestB), (placed[idA].Entity, placed[idB].Entity));
            // The marks are back on their own chests, so Scan nearby and Take see the chests bound again.
            Assert.Equal((idA, idB), (MarkOn(chestA)?.Id, MarkOn(chestB)?.Id));
            Assert.Equal(2, LedgerCirculation.FindPlaced(links).Count);
        });
    }

    [Fact]
    public void AMarkTakenByAnUnboundNeighbourGoesBackToItsChest()
    {
        var (kiln, mod) = Start();
        using var _ = kiln;
        kiln.As(mod, () =>
        {
            var idA = Guid.NewGuid();
            var chestA = Restored(kiln, A);
            var unbound = Restored(kiln, C);
            EntityData.Set(unbound, LedgerCirculation.ChestKey, MarkFor(idA, A));

            var placed = LedgerCirculation.FindPlaced(Bindings(idA));
            Assert.Equal(chestA, Assert.Contains(idA, placed).Entity);
            Assert.Equal(idA, MarkOn(chestA)?.Id);
            Assert.Null(MarkOn(unbound));
        });
    }

    [Fact]
    public void AChestReallyPickedUpStaysMissingAndNoOtherChestTakesItsMark()
    {
        var (kiln, mod) = Start();
        using var _ = kiln;
        kiln.As(mod, () =>
        {
            Guid idA = Guid.NewGuid(), idB = Guid.NewGuid();
            var chestB = Restored(kiln, B);
            // Chest A is gone; its mark sits on a neighbour. Chest B, which has a mark of its own, is not given A's.
            var stray = Restored(kiln, C);
            EntityData.Set(chestB, LedgerCirculation.ChestKey, MarkFor(idB, B));
            EntityData.Set(stray, LedgerCirculation.ChestKey, MarkFor(idA, A));

            var placed = LedgerCirculation.FindPlaced(Bindings(idA, idB));
            Assert.False(placed.ContainsKey(idA));
            Assert.Equal(chestB, Assert.Contains(idB, placed).Entity);
            Assert.Equal(idB, MarkOn(chestB)?.Id);
            Assert.Equal(idA, MarkOn(stray)?.Id);
        });
    }

    [Fact]
    public void AChestThatMatchesItsOwnMarkKeepsIt()
    {
        var (kiln, mod) = Start();
        using var _ = kiln;
        kiln.As(mod, () =>
        {
            // Two marks name the same place: the chest there keeps the one it already has.
            Guid idA = Guid.NewGuid(), other = Guid.NewGuid();
            var chestA = Restored(kiln, A);
            var neighbour = Restored(kiln, B);
            EntityData.Set(chestA, LedgerCirculation.ChestKey, MarkFor(other, A));
            EntityData.Set(neighbour, LedgerCirculation.ChestKey, MarkFor(idA, A));

            Assert.Empty(LedgerCirculation.FindPlaced(Bindings(idA)));
            Assert.Equal(other, MarkOn(chestA)?.Id);
            // The mark that found no chest to go to is not dropped either.
            Assert.Equal(idA, MarkOn(neighbour)?.Id);
        });
    }

    [Fact]
    public void ThreeChestsThatCameBackWithRotatedMarksAreNotMissing()
    {
        var (kiln, mod) = Start();
        using var _ = kiln;
        kiln.As(mod, () =>
        {
            Guid idA = Guid.NewGuid(), idB = Guid.NewGuid(), idE = Guid.NewGuid();
            var chestA = Restored(kiln, A);
            var chestB = Restored(kiln, B);
            var chestE = Restored(kiln, E);
            EntityData.Set(chestA, LedgerCirculation.ChestKey, MarkFor(idB, B));
            EntityData.Set(chestB, LedgerCirculation.ChestKey, MarkFor(idE, E));
            EntityData.Set(chestE, LedgerCirculation.ChestKey, MarkFor(idA, A));

            var placed = LedgerCirculation.FindPlaced(Bindings(idA, idB, idE));
            Assert.Equal((chestA, chestB, chestE), (placed[idA].Entity, placed[idB].Entity, placed[idE].Entity));
            Assert.Equal((idA, idB, idE), (MarkOn(chestA)?.Id, MarkOn(chestB)?.Id, MarkOn(chestE)?.Id));
        });
    }

    [Fact]
    public void AReadingOfAnotherLedgerPutsTheMarksBackForBoth()
    {
        var (kiln, mod) = Start();
        using var _ = kiln;
        kiln.As(mod, () =>
        {
            // Chest A is bound to two ledgers, chest B to the second only: the second ledger's reading fixes both.
            Guid idA = Guid.NewGuid(), idB = Guid.NewGuid();
            var chestA = Restored(kiln, A);
            var chestB = Restored(kiln, B);
            EntityData.Set(chestA, LedgerCirculation.ChestKey, MarkFor(idB, B));
            EntityData.Set(chestB, LedgerCirculation.ChestKey, MarkFor(idA, A));

            Assert.Equal(chestB, Assert.Contains(idB, LedgerCirculation.FindPlaced(Bindings(idB))).Entity);
            Assert.Equal(chestA, Assert.Contains(idA, LedgerCirculation.FindPlaced(Bindings(idA))).Entity);
            Assert.Equal(2, LedgerCirculation.FindPlaced(Bindings(idA, idB)).Count);
        });
    }

    [Fact]
    public void AMarkThatRodeAlongWithAChestPlacedElsewhereStaysMissing()
    {
        var (kiln, mod) = Start();
        using var _ = kiln;
        kiln.As(mod, () =>
        {
            // Chest A was picked up and a chest placed 3 m away took its entity number and so its mark (Kiln keeps a
            // chest's data on a reused number of the same kind). After a restart another chest stands where A was:
            // it is not A, and the old binding stays missing.
            var idA = Guid.NewGuid();
            var moved = Restored(kiln, F);
            var newcomer = Restored(kiln, A);
            EntityData.Set(moved, LedgerCirculation.ChestKey, MarkFor(idA, A));

            Assert.Empty(LedgerCirculation.FindPlaced(Bindings(idA)));
            Assert.Null(MarkOn(newcomer));
            Assert.Equal(idA, MarkOn(moved)?.Id);
        });
    }

    [Fact]
    public void ABoundChestHoldingAMovedChestsMarkTakesItsOwnBack()
    {
        var (kiln, mod) = Start();
        using var _ = kiln;
        kiln.As(mod, () =>
        {
            // The restart gave chest A the data of its unbound neighbour B, which held a mark that rode along with a chest
            // placed elsewhere (it names F, 3 m away), and gave B chest A's mark.
            Guid idA = Guid.NewGuid(), gone = Guid.NewGuid();
            var chestA = Restored(kiln, A);
            var chestB = Restored(kiln, B);
            EntityData.Set(chestA, LedgerCirculation.ChestKey, MarkFor(gone, F));
            EntityData.Set(chestB, LedgerCirculation.ChestKey, MarkFor(idA, A));

            Assert.Equal(chestA, Assert.Contains(idA, LedgerCirculation.FindPlaced(Bindings(idA))).Entity);
            Assert.Equal(idA, MarkOn(chestA)?.Id);
            Assert.Null(MarkOn(chestB));
        });
    }

    [Fact]
    public void TwoMarksForOnePlaceBothStayWhereTheyAre()
    {
        var (kiln, mod) = Start();
        using var _ = kiln;
        kiln.As(mod, () =>
        {
            Guid first = Guid.NewGuid(), second = Guid.NewGuid();
            var chestA = Restored(kiln, A);
            var nextB = Restored(kiln, B);
            var nextC = Restored(kiln, C);
            EntityData.Set(nextB, LedgerCirculation.ChestKey, MarkFor(first, A));
            EntityData.Set(nextC, LedgerCirculation.ChestKey, MarkFor(second, A));

            Assert.Empty(LedgerCirculation.FindPlaced(Bindings(first, second)));
            Assert.Null(MarkOn(chestA));
            Assert.Equal((first, second), (MarkOn(nextB)?.Id, MarkOn(nextC)?.Id));
        });
    }

    [Fact]
    public void TwoChestsAtTheMarksPlaceGetNeither()
    {
        var (kiln, mod) = Start();
        using var _ = kiln;
        kiln.As(mod, () =>
        {
            var idA = Guid.NewGuid();
            var one = Restored(kiln, A);
            var two = Restored(kiln, new(A.X + 0.01, A.Y, A.Z));
            var neighbour = Restored(kiln, B);
            EntityData.Set(neighbour, LedgerCirculation.ChestKey, MarkFor(idA, A));

            Assert.Empty(LedgerCirculation.FindPlaced(Bindings(idA)));
            Assert.Null(MarkOn(one));
            Assert.Null(MarkOn(two));
            Assert.Equal(idA, MarkOn(neighbour)?.Id);
        });
    }

    [Fact]
    public void AChestOfAnotherKindAtTheMarksPlaceDoesNotGetIt()
    {
        var (kiln, mod) = Start();
        using var _ = kiln;
        kiln.As(mod, () =>
        {
            var idA = Guid.NewGuid();
            var large = Restored(kiln, A, "Large Chest");
            var small = Restored(kiln, B);
            EntityData.Set(small, LedgerCirculation.ChestKey, MarkFor(idA, A));

            Assert.Empty(LedgerCirculation.FindPlaced(Bindings(idA)));
            Assert.Null(MarkOn(large));
            Assert.Equal(idA, MarkOn(small)?.Id);
        });
    }

    [Fact]
    public void WithoutTheEntityScanReadingsGoOnAndNoMarkMoves()
    {
        var (kiln, mod) = Start();
        using var _ = kiln;
        kiln.As(mod, () =>
        {
            Guid idA = Guid.NewGuid(), idB = Guid.NewGuid();
            var chestA = Restored(kiln, A);
            var chestB = Restored(kiln, B);
            EntityData.Set(chestA, LedgerCirculation.ChestKey, MarkFor(idB, B));
            EntityData.Set(chestB, LedgerCirculation.ChestKey, MarkFor(idA, A));

            kiln.Capabilities.Override("spawn.entities", false);
            Assert.Empty(LedgerCirculation.FindPlaced(Bindings(idA, idB)));
            Assert.Equal((idB, idA), (MarkOn(chestA)?.Id, MarkOn(chestB)?.Id));

            kiln.Capabilities.ClearOverride("spawn.entities");
            Assert.Equal(2, LedgerCirculation.FindPlaced(Bindings(idA, idB)).Count);
        });
    }
}
