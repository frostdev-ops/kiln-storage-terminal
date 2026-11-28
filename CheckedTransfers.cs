using Kiln;

namespace KilnStorageTerminal;

// Items.MoveChecked and Items.CheckedMovesAvailable ship in Kiln 0.2.0-dev.31.30, after the MDK this mod builds against
// (in 31.x they carry [Experimental("KILNX033")], which only affects direct calls). Bind them once by reflection; on
// clients and older hosts the terminal stays read-only for single-item moves.
internal static class CheckedTransfers
{
    private delegate Task<MoveResult> MoveStack(EntityId from, InventorySlot expected, EntityId to,
        int count, InventorySlot? destination);

    private static readonly MoveStack? Submit = typeof(Items).GetMethod("MoveChecked",
        [typeof(EntityId), typeof(InventorySlot), typeof(EntityId), typeof(int), typeof(InventorySlot)])
        ?.CreateDelegate<MoveStack>();
    private static readonly Func<bool>? IsReady = typeof(Items).GetProperty("CheckedMovesAvailable")
        ?.GetMethod?.CreateDelegate<Func<bool>>();

    // This Kiln has checked moves (0.2.0-dev.31.30 or newer), whether or not they work right now.
    internal static bool Installed => Submit != null && IsReady != null;

    internal static bool Available => Submit != null && IsReady?.Invoke() == true;

    internal static Task<MoveResult> Move(EntityId from, InventorySlot expected, EntityId to, int count,
        InventorySlot? destination = null)
    {
        if (Submit != null && Available)
            return Submit(from, expected, to, count, destination);

        return Task.FromResult(new MoveResult(ItemsStatus.Unavailable, MoveKind.Stack, from, to, count, 0, 0, [],
            Installed ? "Kiln's checked inventory moves are not available on this host right now."
                : "The host needs Kiln 0.2.0-dev.31.30 or newer for terminal transfers.", 0, false, 0, false));
    }
}
