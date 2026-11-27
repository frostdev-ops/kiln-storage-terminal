using Kiln;

namespace KilnStorageTerminal;

internal static class LedgerTerrainSurvey
{
    private const int SamplesPerTick = 4;
    private const double SearchAbove = 2.0;

    // Each point costs at most two shared-budget ground rays. Unknown voxels, budget
    // refusals, and sharp discontinuities leave a gap for the reference guide.
    internal static async Task<LedgerRangeSnapshot> Sample(LedgerRangeSnapshot snapshot, Func<Task> nextTick)
    {
        if (snapshot.Status != StockStatus.Ready || snapshot.Centers.Length == 0 || !Capabilities.Is("queries.ground"))
            return snapshot;

        var ledger = snapshot.Centers[0];
        var heights = new short[LedgerRangeSnapshot.SampleCount];
        var found = false;
        try
        {
            for (int i = 0; i < heights.Length; i++)
            {
                if (i > 0 && i % SamplesPerTick == 0) await nextTick();
                int radius = i < LedgerRangeSnapshot.SamplesPerRing ? LedgerReach.ChestRadius : LedgerReach.RelayRadius;
                heights[i] = SampleHeight(ledger, radius, i % LedgerRangeSnapshot.SamplesPerRing);
                if (heights[i] != LedgerRangeSnapshot.NoGround) found = true;
            }
        }
        catch (KilnUnavailableException)
        {
            // Geometry remains useful when the host cannot query voxels.
            return snapshot;
        }

        return found ? snapshot with { GroundHeights = heights } : snapshot;
    }

    private static short SampleHeight(WorldPosition center, int radius, int segment)
    {
        if (!Capabilities.Is("queries.ground")) return LedgerRangeSnapshot.NoGround;

        var position = LedgerRangeGeometry.Point(center, radius, segment, SearchAbove);
        var ground = Queries.GroundBelow(position, radius + SearchAbove);
        if (!ground.Ok || ground.Hit is not { } hit) return LedgerRangeSnapshot.NoGround;

        var height = hit.Position.Y - center.Y;
        if (!double.IsFinite(height) || Math.Abs(height) >= radius - .02) return LedgerRangeSnapshot.NoGround;

        var adjusted = LedgerRangeGeometry.LevelRadius(radius, height);
        if (radius - adjusted > .12)
        {
            position = LedgerRangeGeometry.Point(center, adjusted, segment, SearchAbove);
            ground = Queries.GroundBelow(position, radius + SearchAbove);
            if (!ground.Ok || ground.Hit is not { } refined) return LedgerRangeSnapshot.NoGround;

            height = refined.Position.Y - center.Y;
            if (!double.IsFinite(height) || Math.Abs(height) >= radius - .02 ||
                Math.Abs(LedgerRangeGeometry.LevelRadius(radius, height) - adjusted) > .60)
                return LedgerRangeSnapshot.NoGround;
        }
        return (short)Math.Round(height * 100);
    }
}

internal static class LedgerRangeGeometry
{
    private static readonly (double X, double Z)[] Bearings = Enumerable.Range(0, LedgerRangeSnapshot.SamplesPerRing)
        .Select(index =>
        {
            var angle = 2 * Math.PI * index / LedgerRangeSnapshot.SamplesPerRing;
            return (Math.Cos(angle), Math.Sin(angle));
        }).ToArray();

    internal static double LevelRadius(double radius, double height) => Math.Sqrt(Math.Max(0, radius * radius - height * height));

    internal static WorldPosition Point(WorldPosition center, double radius, int bearing, double y = 0)
    {
        var direction = Bearings[bearing];
        return new(center.X + direction.X * radius, center.Y + y, center.Z + direction.Z * radius);
    }
}
