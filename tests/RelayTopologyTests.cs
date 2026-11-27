using Kiln;
using Xunit;

namespace KilnStorageTerminal.Tests;

public sealed class RelayTopologyTests
{
    private static WorldPosition At(double x, double z = 0) => new(x, 0, z);

    [Fact]
    public void EveryEdgePointsUpstreamAcrossTheFull64RelayChain()
    {
        var input = Enumerable.Range(1, LedgerReach.MaxRelays + 2).Select(i => At(12 * i)).Reverse();
        var reach = new LedgerReach(At(0), input);
        Assert.Equal(64, reach.RelayCount);
        for (int i = 0; i < reach.Edges.Count; i++)
        {
            Assert.Equal(new RelayEdge(At((i + 1) * 12), At(i * 12)), reach.Edges[i]);
            Assert.Equal(reach.Edges[i].From, reach.Centers[i + 1]);
        }
        Assert.Equal(new RelayEdge(At(774), At(768)), reach.ChestEdge(At(774)));
        Assert.Null(reach.ChestEdge(At(774.0001)));
    }

    [Fact]
    public void ShortestLinkInTheUpstreamLayerWins()
    {
        var root = At(0);
        var a = At(8, -2);
        var b = At(8, 3);
        var child = At(16, 3);
        var reach = new LedgerReach(root, [child, b, a, child, root]);
        Assert.Equal([new(a, root), new(b, root), new(child, b)], reach.Edges.ToArray());
        Assert.Equal(new RelayEdge(At(13, 3), child), reach.ChestEdge(At(13, 3)));
        Assert.Equal(new RelayEdge(At(2), root), reach.ChestEdge(At(2)));
    }

    [Fact]
    public void TiesChooseTheSameParentAndReceiverForEveryInputOrder()
    {
        var a = At(8, -3);
        var b = At(8, 3);
        var child = At(17);
        var original = new LedgerReach(At(0), [a, b, child]);
        var reordered = new LedgerReach(At(0), [child, b, a, a]);
        Assert.Equal(original.Edges, reordered.Edges);
        Assert.Equal(new RelayEdge(child, a), reordered.Edges[^1]);
        Assert.Equal(new RelayEdge(At(8), a), reordered.ChestEdge(At(8)));
        // Ledger and relay tied exactly on the 6 m boundary. The shorter route wins.
        Assert.Equal(new RelayEdge(At(6), At(0)), new LedgerReach(At(0), [At(12)]).ChestEdge(At(6)));
    }

    [Fact]
    public void RemovingABridgeDropsAllDependentEdgesAndChestAccess()
    {
        var reach = new LedgerReach(At(0), [At(12), At(24.001), At(36.001)]);
        Assert.Equal(new RelayEdge(At(12), At(0)), Assert.Single(reach.Edges));
        Assert.True(reach.Covers(new(12, 6, 0)));
        Assert.False(reach.Covers(new(12, 6.001, 0)));
        Assert.Null(reach.ChestEdge(At(36)));
    }

    [Fact]
    public void CapOnBranchingNetworksIsStableAcrossEnumerationOrders()
    {
        var relays = Enumerable.Range(1, 150).Select(i => At(i * .075)).ToArray();
        var first = new LedgerReach(At(0), relays);
        var second = new LedgerReach(At(0), relays.Reverse());
        Assert.Equal(LedgerReach.MaxRelays, first.RelayCount);
        Assert.Equal(first.Edges, second.Edges);
        Assert.Equal(relays.Take(64), first.Edges.Select(e => e.From));
        Assert.All(first.Edges, edge => Assert.Equal(At(0), edge.To));
    }
}
