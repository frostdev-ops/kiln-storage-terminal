using Kiln;

namespace KilnStorageTerminal;

// Ledger Pages pay for chest bindings. A paid page is never destroyed or created by the mod: binding moves one
// page from the binder's backpack into the ledger's own inventory slot, unbinding moves it back. The pages in the
// ledger are the truth. Each binding's Paid flag says which bindings may take one back, and a binding made
// before pages (0.5.0) stays free and returns nothing.
//
// Kiln completes a move one sim step after the game commits it, so the binding record is written in the step the
// result arrives. The order of each change keeps every interruption (crash, restart, disconnect, refused move) in
// one recoverable state: a spare page in the ledger, which pays for the next binding or can be taken back.
//   bind:   move the page in, then write the paid binding.
//   unbind: remove the binding, then move the page out.
internal static class LedgerPages
{
    internal const string Item = "kiln-storage-terminal.ledger-page";

    /// <summary>What the ledger's own inventory holds. <see cref="Slot"/> is the slot new pages enter, none when
    /// another item occupies it. <see cref="Room"/> is the free stack space there.</summary>
    internal readonly record struct Custody(int Held, int Paid, int Room, int Stored, SlotId Slot)
    {
        internal int Spare => Math.Max(0, Held - Paid);
        internal bool Blocked => Slot.IsNone;
    }

    internal readonly record struct BindPlan(int Bind, int FromSpare, int Take, int ShortOfPages, int ShortOfRoom);

    internal static bool IsPage(InventorySlot slot, ItemId page) =>
        !page.IsNone && !slot.IsEmpty && slot.Count > 0 && slot.Item == page && !slot.IsGear && slot.ItemEntity.IsNone;

    internal static int PaidCount(LedgerCirculation.LedgerBindings? bindings) =>
        bindings?.Chests.Count(link => link.Paid) ?? 0;

    internal static int Carried(IEnumerable<InventorySlot> backpack, ItemId page) =>
        backpack.Where(slot => IsPage(slot, page)).Sum(slot => slot.Count);

    // A refunded page needs a matching stack with room or an empty backpack slot.
    internal static bool HasRoom(IEnumerable<InventorySlot> backpack, ItemId page, int stackSize) =>
        backpack.Any(slot => slot.Category == InventoryCategory.Generic && !slot.IsEquipped &&
            (slot.IsEmpty || IsPage(slot, page) && slot.Count < stackSize));

    // How many pages the backpack can take: empty slots hold a full stack, page stacks their free space.
    internal static long Room(IEnumerable<InventorySlot> backpack, ItemId page, int stackSize) =>
        backpack.Where(slot => slot.Category == InventoryCategory.Generic && !slot.IsEquipped)
            .Sum(slot => slot.IsEmpty ? stackSize : IsPage(slot, page) ? Math.Max(0, stackSize - slot.Count) : 0L);

    // The ledger has one usable slot (genericSlotCount 1). Pages in any of its slots count as held.
    internal static Custody Read(IReadOnlyList<InventorySlot> ledger, ItemId page, int stackSize, int paid)
    {
        var generic = ledger.Where(slot => slot.Category == InventoryCategory.Generic).ToList();
        int held = generic.Where(slot => IsPage(slot, page)).Sum(slot => slot.Count);
        int stored = generic.Count(slot => !slot.IsEmpty && slot.Count > 0 && !IsPage(slot, page));
        if (generic.Count == 0) return new(held, paid, 0, stored, default);
        var first = generic[0];
        if (first.IsEmpty || first.Count <= 0) return new(held, paid, stackSize, stored, first.Slot);
        return IsPage(first, page)
            ? new(held, paid, Math.Max(0, stackSize - first.Count), stored, first.Slot)
            : new(held, paid, 0, stored, default);
    }

    // Spare pages already in the ledger pay first, then pages from the backpack, as far as the ledger slot has room.
    internal static BindPlan PlanBind(int eligible, int carried, Custody custody)
    {
        eligible = Math.Max(0, eligible);
        int fromSpare = Math.Min(eligible, custody.Spare);
        int remaining = eligible - fromSpare;
        int affordable = Math.Min(remaining, Math.Max(0, carried));
        int take = custody.Blocked ? 0 : Math.Min(affordable, custody.Room);
        return new(fromSpare + take, fromSpare, take, remaining - affordable, affordable - take);
    }

    // Why a bind bound no chest. A page that reached the ledger, or a spare that was there, stays as a spare: the
    // chests changed. A move the game refused took no page: the player still has theirs.
    internal static StockStatus NothingBound(BindPlan plan, int moved, StockStatus? refused) =>
        moved > 0 || plan.FromSpare > 0 ? StockStatus.OpenOrdinaryChest
        : refused ?? (plan.ShortOfRoom > 0 ? StockStatus.PageSlot : StockStatus.NoPages);

    internal static PageRefund PlanUnbind(bool paid, Custody custody, bool backpackRoom) =>
        !paid ? PageRefund.Free
        : custody.Held <= 0 ? PageRefund.Missing
        : backpackRoom ? PageRefund.Returned
        : PageRefund.NoRoom;
}

/// <summary>What unbinding did with the binding's page.</summary>
internal enum PageRefund : byte
{
    None,
    /// <summary>The page moved to the unbinder's backpack.</summary>
    Returned,
    /// <summary>The binding was made before Ledger Pages and never paid.</summary>
    Free,
    /// <summary>The binding was paid, but no page was left in the ledger to return.</summary>
    Missing,
    /// <summary>The backpack filled while the page moved. It stays in the ledger as a spare page.</summary>
    Kept,
    /// <summary>Plan only: the unbind is refused because the page would not fit.</summary>
    NoRoom
}

internal readonly record struct PageCounts(int Carried, int Spare, int Stored);
