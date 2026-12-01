using System.Numerics;
using Kiln;
using Xunit;

namespace KilnStorageTerminal.Tests;

public sealed class RelayFlameTests
{
    private static readonly Dictionary<WorldPosition, Vector3> NoProps = [];

    [Fact]
    public void SharedConnectedLinksAndGlowsAppearOnceAndCoverOnlyNearbyPlayers()
    {
        WorldPosition a = new(0, 0, 0), b = new(3, 0, 0);
        WorldPosition[] relays = [new(12, 0, 0), new(24, 0, 0), new(36, 0, 0), new(48, 0, 0), new(0, 0, 30)];
        HashSet<WorldPosition> glows = [];
        HashSet<RelayEdge> streams = [];
        foreach (var ledger in new[] { a, b })
        {
            var reach = new LedgerReach(ledger, relays);
            RelayFlame.CollectVisible(reach, reach.Edges, [a], glows, streams);
        }
        Assert.True(glows.SetEquals(relays[..3]));
        Assert.Equal(5, streams.Count);
        Assert.Contains(new(relays[0], a), streams);
        Assert.Contains(new(relays[0], b), streams);
        Assert.DoesNotContain(streams, e => e.From == relays[4]);
    }

    [Theory]
    [InlineData(0, 4, 0)]
    [InlineData(0, -9, 0)]
    [InlineData(.00001, -9, 0)]
    [InlineData(0, 0, -12)]
    [InlineData(-5, -3, 2)]
    public void RotatedMoteTravelsFromSourceToReceiverInItsLifetime(double x, double y, double z)
    {
        RelayEdge edge = new(new(1000, 23, -321), new(1000 + x, 23 + y, -321 + z));
        Assert.True(RelayFlame.Flight(edge, NoProps, out _, out var rotation, out float speed));
        var displacement = Vector3.Transform(Vector3.UnitY, rotation) * speed * RelayFlame.FlightSeconds;
        Assert.InRange(Vector3.Distance(new((float)x, (float)y, (float)z), displacement), 0, 0.00001);
        Assert.InRange(speed, 0, 1.5f);
    }

    [Fact]
    public void CoincidentAndUnlinkedPointsNeverSpawnTravellingEffects()
    {
        Assert.False(RelayFlame.Flight(new(new(0, 0, 0), new(0, 0, 0)), NoProps, out _, out _, out _));
        Assert.False(RelayFlame.Flight(new(new(0, 0, 0), new(0, 0, RelayFlame.LongestLink + .5)), NoProps, out _, out _, out _));
    }

    // 0.6.0: a host's chest reach goes up to 16 m, past the 12 m relay link, so a chest link can be the longest one.
    [Fact]
    public void ChestLinksAtTheLongestHostReachCarryMotesToViewersAtTheVisibilityBoundary()
    {
        Assert.Equal(LedgerRules.MaxChestReach, RelayFlame.LongestLink);
        WorldPosition chest = new(0, 0, 0), ledger = new(0, 0, LedgerRules.MaxChestReach);
        var reach = new LedgerReach(ledger, [], chestRadius: LedgerRules.MaxChestReach);
        Assert.Equal(new RelayEdge(chest, ledger), reach.ChestEdge(chest));
        var heights = new Dictionary<WorldPosition, Vector3> { [ledger] = new(0, (float)RelayFlame.SealHeight, 0) };
        Assert.True(RelayFlame.Flight(new(chest, ledger), heights, out var origin, out var rotation, out float speed));

        // A viewer just inside the view distance of the ledger end, beyond it: the farthest one the mote is sent to.
        WorldPosition eye = new(0, 0, LedgerRules.MaxChestReach + RelayFlame.ViewDistance - .01);
        Assert.True(RelayFlame.InView(new(chest, ledger), eye));
        var write = new NetWriter();
        new LedgerParticlePulse(eye, [new(origin, rotation, speed)], []).Encode(write);
        var read = new NetReader(write.WrittenSpan);
        var pulse = LedgerParticlePulse.Decode(ref read);
        Assert.InRange(pulse.Flights.Single().Origin.DistanceTo(origin), 0, .0001);
        Assert.Equal(speed, pulse.Flights.Single().Speed);

        write.Clear();
        new LedgerParticlePulse(eye, [new(origin, rotation, RelayFlame.MaxSpeed * 1.01f)], []).Encode(write);
        Assert.Throws<NetFormatException>(() => { var r = new NetReader(write.WrittenSpan); LedgerParticlePulse.Decode(ref r); });
    }

    [Fact]
    public void VisibilityUsesFullSegmentEvenWhenEndpointsAreOutsideTheRadius()
    {
        RelayEdge edge = new(new(-6, 0, 0), new(6, 0, 0));
        Assert.True(RelayFlame.InView(edge, new(0, 36, 0)));
        Assert.False(RelayFlame.InView(edge, new(0, 36, 1)));
        Assert.False(RelayFlame.InView(edge, new(42.1, 0, 0)));
    }

    [Fact]
    public void RaisedEmittersReachViewersAtTheLowerVisibilityBoundary()
    {
        WorldPosition ledger = new(0, 0, 0), relay = new(0, 12, 0), eye = new(0, -36, 0);
        Assert.True(RelayFlame.InView(new(relay, ledger), eye));
        Assert.InRange(RelayFlame.Raised(relay, RelayFlame.CrystalHeight).DistanceTo(eye), 0, RelayFlame.FlowSendRadius);
        Assert.InRange(RelayFlame.Raised(ledger, RelayFlame.CrystalHeight).DistanceTo(eye), 0, RelayFlame.GlowSendRadius);
    }

    [Fact]
    public void FlowUsesTheCrystalAndSealEvenAtMaximumVerticalReach()
    {
        WorldPosition relay = new(4, 30, -25), ledger = new(4, 18, -25);
        var heights = new Dictionary<WorldPosition, Vector3>
        {
            [relay] = LedgerReach.RelayLooks[0].Flame,
            [ledger] = new(0, (float)RelayFlame.SealHeight, 0)
        };
        Assert.True(RelayFlame.Flight(new(relay, ledger), heights, out var start, out var rotation, out float speed));
        Assert.Equal(30.72, start.Y, 6);
        var delta = Vector3.Transform(Vector3.UnitY, rotation) * speed * RelayFlame.FlightSeconds;
        Assert.Equal(18.632, start.Y + delta.Y, 5);
        Assert.InRange(Math.Abs(delta.Z), 0, .00001);
    }

    [Fact]
    public void SharedPhysicalLinkCanCarryParticlesTowardEitherLedger()
    {
        WorldPosition left = new(0, 0, 0), right = new(36, 0, 0);
        WorldPosition[] relays = [new(12, 0, 0), new(24, 0, 0)];
        HashSet<WorldPosition> glows = [];
        HashSet<RelayEdge> streams = [];
        foreach (var ledger in new[] { left, right })
        {
            var reach = new LedgerReach(ledger, relays);
            RelayFlame.CollectVisible(reach, reach.Edges, relays, glows, streams);
        }
        Assert.Equal(2, glows.Count);
        Assert.Equal(4, streams.Count);
        Assert.Contains(new(relays[0], relays[1]), streams);
        Assert.Contains(new(relays[1], relays[0]), streams);
    }

    [Fact]
    public void BudgetRotatesThroughDenseNetworksAndSurvivesTheirRemoval()
    {
        int cursor = 0;
        int[] links = [1, 2, 3, 4, 5];
        Assert.Equal([1, 2], RelayFlame.Rotate(links, 2, ref cursor));
        Assert.Equal([3, 4], RelayFlame.Rotate(links, 2, ref cursor));
        Assert.Equal([5, 1], RelayFlame.Rotate(links, 2, ref cursor));
        Assert.Equal([5], RelayFlame.Rotate([5], 2, ref cursor));
        Assert.Equal(0, cursor);
    }
}
