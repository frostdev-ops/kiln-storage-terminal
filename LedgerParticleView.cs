using Kiln;

namespace KilnStorageTerminal;

internal sealed class LedgerClientSettings
{
    public bool ShowParticles { get; set; } = true;
}

internal sealed class LedgerParticleView : IDisposable
{
    private static readonly VfxId Kindle = VfxId.Named("kiln-storage-terminal", "kindled-relay");
    private static readonly VfxId Current = VfxId.Named("kiln-storage-terminal", "relay-current");
    private static readonly TimeSpan FlightLifetime = TimeSpan.FromSeconds(RelayFlame.FlowLifetime);
    private static readonly TimeSpan GlowLifetime = TimeSpan.FromSeconds(RelayFlame.GlowLifetime);
    private readonly object _gate = new();
    private readonly List<VfxHandle> _active = [];
    private readonly ModConfig<LedgerClientSettings> _settings;
    private uint _world;
    private bool _disposed;
    private volatile bool _visible;

    internal LedgerParticleView(ModConfig<LedgerClientSettings> settings)
    {
        _settings = settings;
        _visible = settings.Value.ShowParticles;
        settings.Changed += SettingsChanged;
    }

    internal bool Visible => _visible;

    internal void Toggle() => _settings.Set(nameof(LedgerClientSettings.ShowParticles), !Visible);

    private void SettingsChanged(ConfigChangedEvent change) => _visible = _settings.Value.ShowParticles;

    internal void Tick(in TickInfo tick)
    {
        lock (_gate)
        {
            if (_disposed) return;
            Update();
        }
    }

    internal void DrawPulse(LedgerParticlePulse pulse)
    {
        lock (_gate)
        {
            if (_disposed || !Update() || !Vfx.Available) return;
            // Kiln starts the effect clock when an enqueued play reaches the renderer.
            _active.RemoveAll(effect => !Vfx.IsPlaying(effect));
            foreach (var flight in pulse.Flights)
                Track(Vfx.PlayAt(Current, flight.Origin, rotation: flight.Orientation,
                    parameters: new VfxParams().Set("speed", flight.Speed), lifetime: FlightLifetime));
            foreach (var glow in pulse.Glows)
                Track(Vfx.PlayAt(Kindle, glow, lifetime: GlowLifetime));
        }
    }

    // Called on the client thread. Stop all still-live emissions immediately when the
    // player hides them, including motes left over from earlier batches.
    private bool Update()
    {
        uint world = Client.ClientWorldSession;
        bool visible = Client.InGame && Visible;
        if (_world != world || !visible) StopAll();
        _world = world;
        return visible;
    }

    private void Track(VfxHandle handle)
    {
        if (!handle.IsNone)
            _active.Add(handle);
    }

    private void StopAll()
    {
        foreach (var effect in _active)
        {
            try { Vfx.Stop(effect, immediate: true); }
            catch (KilnUnavailableException) { }
        }
        _active.Clear();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _settings.Changed -= SettingsChanged;
            StopAll();
        }
    }
}
