using Kiln;

namespace KilnStorageTerminal;

internal readonly record struct LedgerRangeRequest(uint Number, EntityId Ledger, Guid Visit = default)
    : INetMessage<LedgerRangeRequest>
{
    public void Encode(NetWriter writer) => writer.UInt32(Number).Entity(Ledger).Guid(Visit);

    public static LedgerRangeRequest Decode(ref NetReader reader)
    {
        var request = new LedgerRangeRequest(reader.UInt32(), reader.Entity(), reader.Guid());
        LedgerWire.End(ref reader);
        if (request.Ledger.IsNone || request.Visit == Guid.Empty)
            throw new NetFormatException("Invalid range request.");
        return request;
    }
}

internal sealed record LedgerRangeSnapshot(uint Number, StockStatus Status, WorldPosition[] Centers)
    : INetMessage<LedgerRangeSnapshot>
{
    internal const int SamplesPerRing = 24;
    internal const int SampleCount = 2 * SamplesPerRing;
    internal const short NoGround = short.MinValue;
    // Number, status, center count, chest reach, full ledger position, relay XYZ offsets, and two sampled rings.
    internal const int MaxBytes = (7 + 24 + 12 * LedgerReach.MaxRelays + 1 + 2 * SampleCount + 3) & ~3;
    internal short[] GroundHeights { get; init; } = [];
    /// <summary>The host's chest reach in metres (<see cref="LedgerRules.ChestReach"/>): the inner ring's radius.</summary>
    internal int ChestRadius { get; init; } = LedgerRules.ChestReach;

    internal int RingRadius(int sample) => sample < SamplesPerRing ? ChestRadius : LedgerReach.RelayRadius;

    internal static LedgerRangeSnapshot Notice(uint number, StockStatus status) => new(number, status, []);

    public void Encode(NetWriter writer)
    {
        writer.UInt32(Number).Byte((byte)Status).Byte(checked((byte)Centers.Length)).Byte(checked((byte)ChestRadius));
        if (Centers.Length > 0)
        {
            var ledger = Centers[0];
            writer.Position(ledger);
            for (int i = 1; i < Centers.Length; i++)
            {
                var center = Centers[i];
                writer.Single((float)(center.X - ledger.X)).Single((float)(center.Y - ledger.Y))
                    .Single((float)(center.Z - ledger.Z));
            }
        }

        writer.Byte(checked((byte)GroundHeights.Length));
        foreach (var height in GroundHeights) writer.Int16(height);
    }

    public static LedgerRangeSnapshot Decode(ref NetReader reader)
    {
        var number = reader.UInt32();
        var status = (StockStatus)reader.Byte();
        var count = reader.Byte();
        int chestRadius = reader.Byte();
        if (!Enum.IsDefined(status) || count > LedgerReach.MaxRelays + 1 || (status == StockStatus.Ready) != (count > 0) ||
            chestRadius is < LedgerRules.MinChestReach or > LedgerRules.MaxChestReach)
            throw new NetFormatException("Invalid range snapshot.");

        var centers = new WorldPosition[count];
        if (centers.Length > 0)
        {
            var ledger = reader.Position3();
            if (!Finite(ledger)) throw new NetFormatException("Invalid ledger position.");
            centers[0] = ledger;
            double limit = LedgerReach.RelayRadius * LedgerReach.MaxRelays + .002;
            for (int i = 1; i < centers.Length; i++)
            {
                var offset = new WorldPosition(reader.Single(), reader.Single(), reader.Single());
                var center = new WorldPosition(ledger.X + offset.X, ledger.Y + offset.Y, ledger.Z + offset.Z);
                if (!Finite(offset) || !Finite(center) || offset.DistanceTo(default) > limit)
                    throw new NetFormatException("Invalid relay position.");
                centers[i] = center;
            }
        }

        var sampleCount = reader.Byte();
        if (sampleCount != 0 && (sampleCount != SampleCount || count == 0))
            throw new NetFormatException("Invalid range terrain sample count.");
        var heights = new short[sampleCount];
        for (int i = 0; i < heights.Length; i++)
        {
            var height = reader.Int16();
            var radius = i < SamplesPerRing ? chestRadius : LedgerReach.RelayRadius;
            if (height != NoGround && Math.Abs((int)height) >= radius * 100)
                throw new NetFormatException("Invalid range terrain height.");
            heights[i] = height;
        }
        LedgerWire.End(ref reader);
        return new(number, status, centers) { GroundHeights = heights, ChestRadius = chestRadius };
    }

    private static bool Finite(WorldPosition position) =>
        double.IsFinite(position.X) && double.IsFinite(position.Y) && double.IsFinite(position.Z);
}
