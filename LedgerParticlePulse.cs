using System.Numerics;
using Kiln;

namespace KilnStorageTerminal;

internal readonly record struct LedgerParticleFlight(WorldPosition Origin, Quaternion Orientation, float Speed);

internal sealed record LedgerParticlePulse(WorldPosition Viewer, LedgerParticleFlight[] Flights, WorldPosition[] Glows)
    : INetMessage<LedgerParticlePulse>
{
    // One full position, two counts, and relative coordinates fit the minimum 1 KiB channel.
    public void Encode(NetWriter w)
    {
        w.Position(Viewer).Byte(checked((byte)Flights.Length)).Byte(checked((byte)Glows.Length));
        foreach (var flight in Flights)
        {
            Offset(w, flight.Origin);
            var r = flight.Orientation;
            w.Single(r.X).Single(r.Y).Single(r.Z).Single(r.W).Single(flight.Speed);
        }
        foreach (var glow in Glows) Offset(w, glow);
    }

    private void Offset(NetWriter w, WorldPosition at) =>
        w.Single((float)(at.X - Viewer.X)).Single((float)(at.Y - Viewer.Y)).Single((float)(at.Z - Viewer.Z));

    public static LedgerParticlePulse Decode(ref NetReader r)
    {
        var eye = r.Position3();
        byte flowCount = r.Byte(), glowCount = r.Byte();
        if (flowCount > RelayFlame.FlowBudget || glowCount > RelayFlame.GlowBudget ||
            !double.IsFinite(eye.X) || !double.IsFinite(eye.Y) || !double.IsFinite(eye.Z))
            throw new NetFormatException("Invalid ledger particle pulse.");

        var paths = new LedgerParticleFlight[flowCount];
        for (int i = 0; i < paths.Length; i++)
        {
            var origin = ReadOffset(ref r, eye, RelayFlame.FlowSendRadius);
            var rotation = new Quaternion(r.Single(), r.Single(), r.Single(), r.Single());
            float speed = r.Single();
            if (!(Math.Abs(rotation.LengthSquared() - 1) < .01f) || !(speed > 0 && speed <= RelayFlame.MaxSpeed))
                throw new NetFormatException("Invalid ledger particle path.");
            paths[i] = new(origin, rotation, speed);
        }
        var glows = new WorldPosition[glowCount];
        for (int i = 0; i < glows.Length; i++)
            glows[i] = ReadOffset(ref r, eye, RelayFlame.GlowSendRadius);
        LedgerWire.End(ref r);
        return new(eye, paths, glows);
    }

    private static WorldPosition ReadOffset(ref NetReader r, WorldPosition eye, double radius)
    {
        var offset = new WorldPosition(r.Single(), r.Single(), r.Single());
        if (!(offset.DistanceTo(default) <= radius))
            throw new NetFormatException("Ledger particle is outside the pulse radius.");
        return new(eye.X + offset.X, eye.Y + offset.Y, eye.Z + offset.Z);
    }
}
