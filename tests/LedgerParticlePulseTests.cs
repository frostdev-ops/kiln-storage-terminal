using System.Numerics;
using Kiln;
using Kiln.TestKit;
using Xunit;

namespace KilnStorageTerminal.Tests;

public sealed class LedgerParticlePulseTests
{
    [Fact]
    public void MaximumPulseFitsTheChannelAndPreservesCrystalHeight()
    {
        WorldPosition eye = new(14029.125, 806.5, -399.125);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .8f);
        var flights = Enumerable.Range(0, RelayFlame.FlowBudget).Select(i =>
            new LedgerParticleFlight(new(eye.X + i, eye.Y + .72, eye.Z + 2), rotation, 1.5f)).ToArray();
        var glows = Enumerable.Range(0, RelayFlame.GlowBudget)
            .Select(i => new WorldPosition(eye.X, eye.Y + .72, eye.Z - i)).ToArray();
        var write = new NetWriter();
        new LedgerParticlePulse(eye, flights, glows).Encode(write);
        while (write.Length % 4 != 0) write.Byte(0);
        Assert.InRange(write.Length, 1, 1024);
        var pulse = Decode(write.WrittenSpan);
        Assert.Equal(eye, pulse.Viewer);
        Assert.Equal(flights.Length, pulse.Flights.Length);
        Assert.Equal(glows.Length, pulse.Glows.Length);
        for (int i = 0; i < flights.Length; i++)
        {
            Assert.InRange(flights[i].Origin.DistanceTo(pulse.Flights[i].Origin), 0, .00001);
            Assert.Equal(rotation, pulse.Flights[i].Orientation);
            Assert.Equal(flights[i].Speed, pulse.Flights[i].Speed);
        }
    }

    [Fact]
    public void InvalidPathAndOutOfRangeGlowAreRejected()
    {
        var write = new NetWriter();
        new LedgerParticlePulse(default, [new(default, Quaternion.Identity, float.NaN)], []).Encode(write);
        Assert.Throws<NetFormatException>(() => Decode(write.WrittenSpan));
        write.Clear();
        new LedgerParticlePulse(default, [], [new(100, 0, 0)]).Encode(write);
        Assert.Throws<NetFormatException>(() => Decode(write.WrittenSpan));
    }

    [Fact]
    public void TheClientPreferencePersistsAcrossViewLifetimes()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        kiln.Step();
        kiln.As(mod, () =>
        {
            var settings = Config.Register<LedgerClientSettings>(ConfigKind.Client, "particle-test");
            using (var view = new LedgerParticleView(settings))
            {
                Assert.True(view.Visible);
                view.Toggle();
                Assert.False(view.Visible);
            }
            Assert.Contains("false", File.ReadAllText(settings.FilePath));
            using var reopened = new LedgerParticleView(settings);
            Assert.False(reopened.Visible);
            reopened.Toggle();
            Assert.True(reopened.Visible);
        });
    }

    private static LedgerParticlePulse Decode(ReadOnlySpan<byte> payload)
    {
        var reader = new NetReader(payload);
        return LedgerParticlePulse.Decode(ref reader);
    }
}
