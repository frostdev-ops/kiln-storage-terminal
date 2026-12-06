using System.Reflection;
using Kiln;

namespace KilnStorageTerminal;

/// <summary>
/// Kiln's moves within one owner's inventories (<c>Items.MoveWithin</c> and <c>Items.MovesWithinAvailable</c>, since Kiln
/// 0.2.0-dev.32.11): a backpack stack to another backpack slot, merged onto the same item or swapped with another, as the
/// game's own drag does (0.8.2). Both are bound once by reflection, as when the mod built against Kiln 0.2.0-dev.32.9, which had
/// neither; since 0.9.0 it needs Kiln 0.2.0-dev.32.24, which has both, and an older Kiln still leaves the moves inside the
/// backpack off (<see cref="Installed"/> false) while the rest of the ledger works as before.
/// </summary>
internal static class BackpackMoves
{
    /// <summary>The Kiln that ships the moves, for the players' notes.</summary>
    internal const string KilnVersion = "0.2.0-dev.32.11";

    internal delegate Task<MoveResult> MoveWithinCall(EntityId owner, InventorySlot expected, InventorySlot destination, int count,
        MoveOptions options);

    private static readonly (MoveWithinCall? Move, Func<bool>? Ready) Bound = Bind(typeof(Items));

    /// <summary>Kiln 32.11's <c>MoveWithin(EntityId, InventorySlot, InventorySlot, int, MoveOptions)</c> and
    /// <c>MovesWithinAvailable</c> on <paramref name="items"/> (Kiln's <see cref="Items"/>), both or neither.</summary>
    internal static (MoveWithinCall? Move, Func<bool>? Ready) Bind(Type items)
    {
        try
        {
            var move = items.GetMethod("MoveWithin", BindingFlags.Public | BindingFlags.Static,
                [typeof(EntityId), typeof(InventorySlot), typeof(InventorySlot), typeof(int), typeof(MoveOptions)]);
            var ready = items.GetProperty("MovesWithinAvailable", BindingFlags.Public | BindingFlags.Static)?.GetMethod;
            if (move is null || move.ReturnType != typeof(Task<MoveResult>) || ready is null || ready.ReturnType != typeof(bool))
                return (null, null);
            return (move.CreateDelegate<MoveWithinCall>(), ready.CreateDelegate<Func<bool>>());
        }
        catch (Exception e) when (e is ArgumentException or AmbiguousMatchException or MissingMethodException)
        {
            return (null, null);
        }
    }

    /// <summary>This host's Kiln has the moves (<see cref="KilnVersion"/> or newer), whether or not they work right now.</summary>
    internal static bool Installed => Bound.Move is not null;

    /// <summary>The moves work right now (Kiln's own answer, read live; false on an older Kiln).</summary>
    internal static bool Available
    {
        get
        {
            try { return Bound.Ready?.Invoke() == true; }
            catch (KilnUnavailableException) { return false; }
        }
    }

    /// <summary>What the host tells a reader about moves inside the backpack.</summary>
    internal static BackpackMoveState State => !Installed ? BackpackMoveState.NeedsKiln
        : Available ? BackpackMoveState.Available : BackpackMoveState.Off;

    /// <summary><paramref name="count"/> of <paramref name="expected"/> into <paramref name="destination"/>, both slots of
    /// <paramref name="owner"/> as a read listed them. Tick thread.</summary>
    internal static Task<MoveResult> Move(EntityId owner, InventorySlot expected, InventorySlot destination, int count)
    {
        if (Bound.Move is { } move && Available) return move(owner, expected, destination, count, MoveOptions.None);
        return Task.FromResult(new MoveResult(ItemsStatus.Unavailable, MoveKind.Stack, owner, owner, count, 0, 0, [],
            Installed ? "Kiln's moves within one inventory are not available on this host right now."
                : $"Moving items within the backpack needs Kiln {KilnVersion} or newer on the host.", 0, false, 0, false));
    }
}

/// <summary>Whether the host can move items within the reader's backpack (0.8.2), sent with each backpack reading.</summary>
internal enum BackpackMoveState : byte
{
    /// <summary>The host's Kiln is older than <see cref="BackpackMoves.KilnVersion"/>.</summary>
    NeedsKiln,
    /// <summary>The host's Kiln has them, but they are off right now (its item moves are not running).</summary>
    Off,
    Available
}
