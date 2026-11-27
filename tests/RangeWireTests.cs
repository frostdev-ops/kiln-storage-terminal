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
        var snapshot = new LedgerRangeSnapshot(11, StockStatus.Ready, centers) { GroundHeights = heights };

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
        heights[0] = (short)(100 * LedgerReach.ChestRadius);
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
