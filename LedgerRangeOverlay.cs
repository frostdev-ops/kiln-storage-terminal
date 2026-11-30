using Kiln;

namespace KilnStorageTerminal;

internal sealed class LedgerRangeOverlay : IDisposable
{
    internal const int LifetimeMs = 45_000;
    private const int MaxVisibleAnchors = 7;
    private const double ViewRadius = 45;
    private const double GroundLift = .06;
    private static readonly Color ChestColor = new(255, 199, 107, 239);
    private static readonly Color RelayColor = new(148, 215, 249, 235);
    private static readonly Color ChestGuide = new(255, 199, 107, 175);
    private static readonly Color RelayGuide = new(148, 215, 249, 188);
    private static readonly Color Text = new(231, 228, 217);
    private static readonly Color Backdrop = new(20, 24, 30, 220);
    private EventSubscription? _subscription;
    private Survey? _active;

    private sealed record Survey(uint Session, long Expires, LedgerRangeSnapshot Snapshot, string Hint);

    internal void Show(uint session, long expires, LedgerRangeSnapshot snapshot, string hint)
    {
        Volatile.Write(ref _active, new(session, expires, snapshot, hint));
        _subscription ??= Events.On<RenderFrameEvent>(Draw);
    }

    internal bool Visible => Volatile.Read(ref _active) is not null;

    internal void Hide()
    {
        Volatile.Write(ref _active, null);
        _subscription?.Dispose();
        _subscription = null;
    }

    private void Draw(RenderFrameEvent frame)
    {
        var active = Volatile.Read(ref _active);
        if (active is null || active.Session != Client.ClientWorldSession || !Client.InGame || frame.Capturing ||
            frame.MenuOpen || !frame.World.Ready ||
            frame.Screen.Kind is not (ScreenKind.InGame or ScreenKind.Other or ScreenKind.None)) return;
        long remaining = active.Expires - Environment.TickCount64;
        if (remaining <= 0) return;

        var centers = active.Snapshot.Centers;
        Span<int> nearest = stackalloc int[MaxVisibleAnchors];
        int shown = Nearest(centers, frame.Camera.Pivot, nearest);
        if (shown > 0)
        {
            var focus = nearest[0];
            float scale = Math.Clamp(frame.Scale, .65f, 2);
            var ground = active.Snapshot.GroundHeights.AsSpan();
            bool drewLedger = false;
            foreach (var index in nearest[..shown])
            {
                var center = centers[index];
                var chestGround = index == 0 && !ground.IsEmpty ? ground[..LedgerRangeSnapshot.SamplesPerRing] : default;
                DrawRing(frame.World, center, active.Snapshot.ChestRadius, chestGround, relayLink: false, scale);
                if (index != focus && index != 0) continue;
                if (index == 0) drewLedger = true;
                var relayGround = index == 0 && !ground.IsEmpty ? ground[LedgerRangeSnapshot.SamplesPerRing..] : default;
                DrawRing(frame.World, center, LedgerReach.RelayRadius, relayGround, relayLink: true, scale);
            }
            if (!drewLedger && centers[0].DistanceTo(frame.Camera.Pivot) <= ViewRadius)
            {
                DrawRing(frame.World, centers[0], active.Snapshot.ChestRadius,
                    ground.IsEmpty ? default : ground[..LedgerRangeSnapshot.SamplesPerRing], relayLink: false, scale);
                DrawRing(frame.World, centers[0], LedgerReach.RelayRadius,
                    ground.IsEmpty ? default : ground[LedgerRangeSnapshot.SamplesPerRing..], relayLink: true, scale);
            }

            var at = centers[focus];
            var label = new WorldPosition(at.X, at.Y + .75, at.Z);
            frame.World.Label(label, focus == 0 ? "Flamebound Ledger" : "Flame Relay", Text, 13, 10, TextStyle.Outline);
        }

        DrawLegend(frame, active, remaining, shown > 0);
    }

    private static int Nearest(WorldPosition[] centers, WorldPosition from, Span<int> nearest)
    {
        Span<double> distances = stackalloc double[MaxVisibleAnchors];
        var count = 0;
        for (int i = 0; i < centers.Length; i++)
        {
            var distance = centers[i].DistanceTo(from);
            if (distance > ViewRadius) continue;
            int at = 0;
            while (at < count && distances[at] <= distance) at++;
            if (at == nearest.Length) continue;
            count = Math.Min(count + 1, nearest.Length);
            for (int j = count - 1; j > at; j--)
            {
                distances[j] = distances[j - 1];
                nearest[j] = nearest[j - 1];
            }
            distances[at] = distance;
            nearest[at] = i;
        }
        return count;
    }

    private static void DrawRing(WorldDraw world, WorldPosition center, int radius, ReadOnlySpan<short> ground,
        bool relayLink, float scale)
    {
        int segments = LedgerRangeSnapshot.SamplesPerRing;
        for (int i = 0; i < segments; i++)
        {
            int next = (i + 1) % segments;
            bool surveyed = !ground.IsEmpty && ground[i] != LedgerRangeSnapshot.NoGround &&
                ground[next] != LedgerRangeSnapshot.NoGround && Math.Abs(ground[i] - ground[next]) <= 150;
            double first = surveyed ? ground[i] / 100d : 0;
            double second = surveyed ? ground[next] / 100d : 0;
            var a = LedgerRangeGeometry.Point(center, LedgerRangeGeometry.LevelRadius(radius, first), i, first + GroundLift);
            var b = LedgerRangeGeometry.Point(center, LedgerRangeGeometry.LevelRadius(radius, second), next, second + GroundLift);
            if (!surveyed || relayLink)
            {
                double dash = surveyed ? .60 : .26;
                b = new(a.X + (b.X - a.X) * dash, a.Y + (b.Y - a.Y) * dash, a.Z + (b.Z - a.Z) * dash);
            }
            var color = relayLink
                ? surveyed ? RelayColor : RelayGuide
                : surveyed ? ChestColor : ChestGuide;
            world.Line(a, b, color, (relayLink ? 1.7f : 2.4f) * scale);
        }
    }

    private static void DrawLegend(RenderFrameEvent frame, Survey active, long remaining, bool withinView)
    {
        float scale = Math.Min(Math.Clamp(frame.Scale, .65f, 2), frame.Width / 650);
        if (!(scale > 0)) return;

        float center = frame.Width * .5f;
        float top = frame.Height * .085f;
        float font = 14 * scale;
        float width = 520 * scale;
        frame.Draw.FillRect(center - width / 2, top, center + width / 2, top + 88 * scale, Backdrop, 5 * scale);
        var title = $"LEDGER RANGE  ·  {(remaining + 999) / 1000}s";
        frame.Draw.Text(center, top + 7 * scale, title, Text, font, TextAlign.Center);
        if (withinView)
        {
            frame.Draw.Text(center - 121 * scale, top + 26 * scale, $"{active.Snapshot.ChestRadius} m chest reach", ChestColor, font,
                TextAlign.Center);
            frame.Draw.Text(center + 121 * scale, top + 26 * scale, "12 m relay reach", RelayColor, font, TextAlign.Center);
        }
        else frame.Draw.Text(center, top + 26 * scale, "Move closer to the ledger or a connected relay.", Text, font, TextAlign.Center);

        frame.Draw.Text(center, top + 45 * scale, "Dotted guides are level. Floors, slopes and altar bounds affect reach.", Text,
            12 * scale, TextAlign.Center);
        frame.Draw.Text(center, top + 63 * scale, active.Hint, Text, 12 * scale, TextAlign.Center);
    }

    public void Dispose() => Hide();
}
