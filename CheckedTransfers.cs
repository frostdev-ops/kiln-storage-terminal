using Kiln;

namespace KilnStorageTerminal;

// Items.MoveChecked ships in Kiln 0.2.0-dev.31.30 (experimental in 31.x, so absent from the MDK's reference API).
// Bind it once by reflection; on clients and older hosts the terminal stays read-only for single-item moves.
internal static class CheckedTransfers
{
    private delegate Task<MoveResult> MoveStack(EntityId from, InventorySlot expected, EntityId to,
        int count, InventorySlot? destination);

    private static readonly MoveStack? Submit = typeof(Items).GetMethod("MoveChecked",
        [typeof(EntityId), typeof(InventorySlot), typeof(EntityId), typeof(int), typeof(InventorySlot)])
        ?.CreateDelegate<MoveStack>();
    private static readonly Func<bool>? IsReady = typeof(Items).GetProperty("CheckedMovesAvailable")
        ?.GetMethod?.CreateDelegate<Func<bool>>();

    internal static bool Available => Submit != null && IsReady?.Invoke() == true;

    internal static Task<MoveResult> Move(EntityId from, InventorySlot expected, EntityId to, int count,
        InventorySlot? destination = null)
    {
        if (Submit != null && Available)
            return Submit(from, expected, to, count, destination);

        return Task.FromResult(new MoveResult(ItemsStatus.Unavailable, MoveKind.Stack, from, to, count, 0, 0, [],
            "The host needs Kiln 0.2.0-dev.31.30 or newer for terminal transfers.", 0, false, 0, false));
    }
}
