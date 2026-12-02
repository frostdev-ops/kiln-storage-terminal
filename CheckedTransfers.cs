using Kiln;

namespace KilnStorageTerminal;

// Kiln's checked inventory moves (Items.MoveChecked, since 0.2.0-dev.31.30): every Kiln this mod loads on (0.2.0-dev.32.9 or
// newer) has them, called directly. Whether they work right now is the host's (Items.CheckedMovesAvailable, read live).
internal static class CheckedTransfers
{
    internal static bool Available => Items.CheckedMovesAvailable;

    internal static Task<MoveResult> Move(EntityId from, InventorySlot expected, EntityId to, int count,
        InventorySlot? destination = null)
    {
        if (Available)
            return Items.MoveChecked(from, expected, to, count, destination);

        return Task.FromResult(new MoveResult(ItemsStatus.Unavailable, MoveKind.Stack, from, to, count, 0, 0, [],
            "Kiln's checked inventory moves are not available on this host right now.", 0, false, 0, false));
    }
}
