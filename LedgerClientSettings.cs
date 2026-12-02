using Kiln;

namespace KilnStorageTerminal;

/// <summary>How the Items tab shows the stored items (0.8.2).</summary>
internal enum LedgerItemsView
{
    /// <summary>Tiles with the item's icon, its name and its count (as 0.8.0).</summary>
    Tiles,
    /// <summary>Square cells with the icon and a count plate; the name is in the tip.</summary>
    Icons,
    /// <summary>Compact rows with the name and the count.</summary>
    List
}

/// <summary>Each player's own Flamebound Ledger choices (the client config, <c>kiln-storage-terminal-client.json</c>).</summary>
internal sealed class LedgerClientSettings
{
    public bool ShowParticles { get; set; } = true;

    [Comment("How the ledger's Items tab shows the stored items: Tiles (icon, name and count), Icons (icon and count, the name\n" +
             "when you point at one) or List (name and count in compact rows). The ledger's view picker sets it.")]
    public LedgerItemsView ItemsView { get; set; } = LedgerItemsView.Tiles;
}

/// <summary>
/// The ledger screen's view choices in the client config: read on any thread (the screen draws on the render thread), saved
/// on the tick thread through <c>post</c> (Kiln's config writes are tick-thread only). A choice applies at once; a file edit
/// applies when Kiln reloads the file.
/// </summary>
/// <remarks>The screen's choice and the count of choices still on their way to the file change together under one lock, so
/// a settings change raised on the tick thread (a particle toggle, a file reload) cannot put an older view back between a
/// choice and its save. When the last save is written the screen takes the file's value, so the two end up the same.</remarks>
internal sealed class LedgerViewSettings : IDisposable
{
    private readonly ModConfig<LedgerClientSettings> _settings;
    private readonly Action<Action> _post;
    private readonly Lock _gate = new();
    private volatile LedgerItemsView _items;
    // Choices still on their way to the file: until they are written, the file's older value is not taken back.
    private int _saving;

    internal LedgerViewSettings(ModConfig<LedgerClientSettings> settings, Action<Action> post)
    {
        _settings = settings;
        _post = post;
        _items = Known(settings.Value.ItemsView);
        settings.Changed += SettingsChanged;
    }

    /// <summary>How the Items tab shows the stored items.</summary>
    internal LedgerItemsView ItemsView => _items;

    /// <summary>Shows the stored items as <paramref name="view"/> from now on and keeps it for the next time.</summary>
    internal void SetItemsView(LedgerItemsView view)
    {
        view = Known(view);
        lock (_gate)
        {
            if (view == _items) return;
            _items = view;
            _saving++;
        }
        _post(() =>
        {
            bool saved = false;
            try { saved = _settings.TrySet(nameof(LedgerClientSettings.ItemsView), view, out _); }
            finally
            {
                // tick thread, as every Changed: the file's value read here is the one just written
                var file = Known(_settings.Value.ItemsView);
                lock (_gate)
                {
                    // the last save written: the screen shows what the file holds (a save the file refused keeps the
                    // choice for this session)
                    if (--_saving == 0 && saved) _items = file;
                }
            }
        });
    }

    private void SettingsChanged(ConfigChangedEvent change)
    {
        var file = Known(_settings.Value.ItemsView);
        lock (_gate)
        {
            if (_saving == 0) _items = file;
        }
    }

    // A value from a newer version's file (or a number) shows tiles.
    private static LedgerItemsView Known(LedgerItemsView view) => Enum.IsDefined(view) ? view : LedgerItemsView.Tiles;

    public void Dispose() => _settings.Changed -= SettingsChanged;
}
