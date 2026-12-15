using Kiln;

namespace KilnStorageTerminal;

/// <summary>The host's Flamebound Ledger rules: kiln/config/kiln-storage-terminal-server.json (0.6.0). A change applies at
/// the next reading, with no restart. Joined players need no copy: every ledger reading carries the host's values.</summary>
[Comment("Flamebound Ledger rules for this host. The host's values apply to everyone who reads its ledgers.")]
internal sealed class LedgerServerSettings
{
    [Comment("How many chests one Flamebound Ledger can bind (each binding uses one Ledger Page).\n" +
        "Lowering it keeps the chests a ledger already has; it binds no more until it is under the new limit.\n" +
        "Up to 128: every reading lists the bound chests, and larger lists slow it."),
     Range(1, LedgerRules.MaxBindingsCap, 1)]
    public int MaxBindings { get; set; } = LedgerRules.DefaultBindings;

    [Comment("How far, in metres, the ledger and each connected Flame Relay reach chests.\n" +
        "Chests must be in the ledger's own base or an authorized linked base. Relays still link within 12 m of each other.\n" +
        "Lowering it leaves chests beyond the new reach bound but out of reach until they are moved closer."),
     Range(LedgerRules.MinChestReach, LedgerRules.MaxChestReach, 1)]
    public int ChestReach { get; set; } = LedgerRules.DefaultChestReach;

    [Comment("How many cross-base links one Flamebound Ledger can hold (0 disables cross-base links).\n" +
        "Lowering it keeps existing links saved; setting 0 turns cross-base reach off at the next reading."),
     Range(0, LedgerRules.MaxBaseLinksCap, 1)]
    public int MaxBaseLinks { get; set; } = LedgerRules.DefaultBaseLinks;
}

internal static class LedgerRules
{
    internal const int DefaultBindings = 32;
    // The wire format counts bindings in one byte, and a full list of 128 with long names stays well inside a reading.
    internal const int MaxBindingsCap = 128;
    internal const int DefaultChestReach = 6;
    internal const int MinChestReach = 2;
    // Past 16 m one ledger's reach spans most of a starting base, and the range survey samples farther than its
    // ground rays are meant for. Relays extend reach further.
    internal const int MaxChestReach = 16;
    internal const int DefaultBaseLinks = 16;
    internal const int MaxBaseLinksCap = 16;

    private static LedgerServerSettings _settings = new();

    /// <summary>Kiln updates the registered object in place when the file changes.</summary>
    internal static LedgerServerSettings Settings
    {
        get => Volatile.Read(ref _settings);
        set => Volatile.Write(ref _settings, value ?? new());
    }

    internal static int MaxBindings => Math.Clamp(Settings.MaxBindings, 1, MaxBindingsCap);
    internal static int ChestReach => Math.Clamp(Settings.ChestReach, MinChestReach, MaxChestReach);
    internal static int MaxBaseLinks => Math.Clamp(Settings.MaxBaseLinks, 0, MaxBaseLinksCap);
}
