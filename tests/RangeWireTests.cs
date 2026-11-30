using Kiln;
using Xunit;

namespace KilnStorageTerminal.Tests;

public sealed class RangeWireTests
{
    [Fact]
    public void FullSurveyFitsMinimumChannelAndKeepsOriginAndHeights()
    {
        var ledger = new WorldPosition(14_309.525, 28.225, -613.375);
        var centers = Enumerable.Range(0, LedgerReach.MaxRelays + 1)
            .Select(i => new WorldPosition(ledger.X + i * 11.5, ledger.Y, ledger.Z - i * .25)).ToArray();
        var heights = Enumerable.Range(0, LedgerRangeSnapshot.SampleCount)
            .Select(i => i % 3 == 0 ? LedgerRangeSnapshot.NoGround : (short)(-200 + i * 4)).ToArray();
        var snapshot = new LedgerRangeSnapshot(11, StockStatus.Ready, centers) { GroundHeights = heights, ChestRadius = 9 };

        var writer = new NetWriter();
        snapshot.Encode(writer);
        var payload = new byte[(writer.Length + 3) & ~3];
        writer.WrittenSpan.CopyTo(payload);
        var reply = Decode(payload);

        Assert.Equal(LedgerRangeSnapshot.MaxBytes, payload.Length);
        Assert.True(payload.Length <= 1024);
        Assert.Equal(snapshot.Number, reply.Number);
        Assert.Equal(snapshot.Status, reply.Status);
        Assert.Equal(centers, reply.Centers);
        Assert.Equal(heights, reply.GroundHeights);
        Assert.Equal(9, reply.ChestRadius);
    }

    [Fact]
    public void RangeWireCarriesTheHostsChestReachAndChecksHeightsAgainstIt()
    {
        var heights = new short[LedgerRangeSnapshot.SampleCount];
        heights[0] = 100 * 12;   // 12 m below the ledger: inside a 16 m chest ring, outside the default 6 m one
        var deep = new LedgerRangeSnapshot(1, StockStatus.Ready, [new(1, 2, 3)]) { GroundHeights = heights, ChestRadius = 16 };
        var writer = new NetWriter();
        deep.Encode(writer);
        Assert.Equal(16, Decode(writer.WrittenSpan).ChestRadius);

        writer.Clear();
        (deep with { ChestRadius = LedgerRules.DefaultChestReach }).Encode(writer);
        Assert.Throws<NetFormatException>(() => Decode(writer.WrittenSpan));

        foreach (var radius in new[] { LedgerRules.MinChestReach - 1, LedgerRules.MaxChestReach + 1 })
        {
            writer.Clear();
            (deep with { GroundHeights = [], ChestRadius = radius }).Encode(writer);
            Assert.Throws<NetFormatException>(() => Decode(writer.WrittenSpan));
        }
        Assert.Equal(LedgerReach.RelayRadius, deep.RingRadius(LedgerRangeSnapshot.SamplesPerRing));
        Assert.Equal(16, deep.RingRadius(0));
    }

    [Fact]
    public void RangeWireRejectsOutOfRangeCoordinatesAndImpossibleTerrain()
    {
        var writer = new NetWriter();
        var tooFar = new LedgerRangeSnapshot(1, StockStatus.Ready, [new(1, 2, 3), new(2000, 2, 3)]);
        tooFar.Encode(writer);
        Assert.Throws<NetFormatException>(() => Decode(writer.WrittenSpan));

        writer.Clear();
        var heights = new short[LedgerRangeSnapshot.SampleCount];
        heights[0] = (short)(100 * LedgerRules.DefaultChestReach);
        var impossible = new LedgerRangeSnapshot(1, StockStatus.Ready, [new(1, 2, 3)]) { GroundHeights = heights };
        impossible.Encode(writer);
        Assert.Throws<NetFormatException>(() => Decode(writer.WrittenSpan));
    }

    private static LedgerRangeSnapshot Decode(ReadOnlySpan<byte> payload)
    {
        var reader = new NetReader(payload);
        return LedgerRangeSnapshot.Decode(ref reader);
    }
}
