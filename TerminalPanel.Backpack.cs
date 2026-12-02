using System.Globalization;
using Kiln;

namespace KilnStorageTerminal;

// Moves within the backpack (0.8.2): a backpack stack dragged onto another backpack slot moves there, merges onto the same item
// (up to its max stack) or swaps places with another item, as the game's own drag does. Shift-drag moves half the stack,
// Ctrl-drag asks for the amount; with a controller, A picks a stack up and A on another slot puts it there (B lets it go).
// The host makes the move with Kiln's Items.MoveWithin (Kiln 32.11 and newer), only while both slots hold what the reader
// saw, and answers with a fresh reading.
internal sealed partial class TerminalPanel
{
    internal enum BagMoveKind : byte { Move, Merge, Swap }

    /// <summary>A planned move within the backpack: <see cref="Count"/> of <see cref="From"/> (slot number
    /// <see cref="FromNumber"/>, the item <see cref="Name"/>) onto <see cref="To"/> (slot <see cref="ToNumber"/>, holding
    /// <see cref="ToName"/>, or empty).</summary>
    internal sealed record BagMove(BackpackRow From, BackpackRow To, int FromNumber, int ToNumber, int Count, BagMoveKind Kind,
        string Name, string ToName);

    // the backpack stack a controller carries (A picked it up), until A puts it down or B lets it go
    private BackpackRow? _carry;
    // the held icon's corner while it is over a backpack slot it would go to this frame (what that drop moves)
    private (bool Set, string? Label) _heldOver;

    internal const string EquippedStays = "Equipped in the game. The ledger leaves equipped items where they are.";
    internal const string BagMovesHelp = "Drag it onto another backpack slot to move it there, add it to a stack of the same item " +
        "or swap the two. Shift-drag moves half the stack, Ctrl-drag asks how many. With a controller, A picks it up and A on " +
        "another slot puts it there.";
    internal const string WholeStackSwaps = "Only a whole stack can swap places with another item.";

    /// <summary>Why the host cannot move items within the backpack, or null when it can.</summary>
    internal static string? MovesNote(BackpackMoveState state) => state switch
    {
        BackpackMoveState.Available => null,
        BackpackMoveState.Off => "Moving items within your backpack isn’t available on this host right now.",
        _ => $"Moving items within your backpack needs Kiln {BackpackMoves.KilnVersion} or newer on the host."
    };

    /// <summary>How many a drag moves within the backpack: the whole stack, or with Shift half of it (rounded up).</summary>
    internal static int BagDragCount(BackpackRow from, bool half) =>
        from.Count <= 0 ? 0 : half ? (from.Count + 1) / 2 : from.Count;

    /// <summary>
    /// What <paramref name="count"/> of <paramref name="from"/> dropped on <paramref name="to"/> does, as the game decides it:
    /// into an empty slot it moves, onto a stack of the same item it merges (up to <paramref name="stackLimit"/> when the
    /// reader knows it), onto another item or a piece of gear it swaps, the whole stack only. Null, with
    /// <paramref name="refusal"/> saying why for the player (none for a drop on itself), when it cannot go.
    /// </summary>
    internal static BagMove? PlanBagMove(BackpackRow from, BackpackRow to, int fromNumber, int toNumber, int count, int? stackLimit,
        string name, string toName, out string? refusal)
    {
        refusal = null;
        if (from.Item.IsNone || from.Count <= 0 || from.Slot == to.Slot) return null;
        if (from.Equipped || to.Equipped)
        {
            refusal = EquippedStays;
            return null;
        }
        if (!CanDeposit(from) || !to.Item.IsNone && !to.ItemEntity.IsNone && to.Stamp == 0)
        {
            refusal = "The host cannot check this piece of gear right now. Refresh the ledger.";
            return null;
        }
        count = Math.Clamp(count, 1, from.Count);
        BagMoveKind kind;
        if (to.Item.IsNone) kind = BagMoveKind.Move;
        else if (to.Item == from.Item && from.ItemEntity.IsNone && to.ItemEntity.IsNone && !Single(from) && !Single(to))
        {
            if (stackLimit is { } limit && to.Count >= limit)
            {
                refusal = $"The stack in slot {toNumber} is full.";
                return null;
            }
            kind = BagMoveKind.Merge;
        }
        else if (count < from.Count)
        {
            refusal = WholeStackSwaps;
            return null;
        }
        else kind = BagMoveKind.Swap;
        return new(from, to, fromNumber, toNumber, count, kind, name, toName);
    }

    private static bool Single(BackpackRow row) => (row.Flags & SlotFlags.Single) != 0;

    /// <summary>The request for a planned move: both slots as the reader saw them.</summary>
    internal static LedgerItemRequest BagMoveRequest(uint number, EntityId ledger, BagMove move) =>
        new(number, LedgerItemAction.Rearrange, ledger, move.From.Item, move.Count, move.From.Slot, move.From.ItemEntity,
            move.From.Stamp, move.From.Count, ToSlot: move.To.Slot, ToItem: move.To.Item, ToCount: move.To.Count,
            ToEntity: move.To.ItemEntity, ToStamp: move.To.Stamp);

    /// <summary>What a drop there would do, for the slot's tip and the held icon while dragging.</summary>
    internal static string BagDropTip(BagMove move) => move.Kind switch
    {
        BagMoveKind.Merge => $"Add {N(move.Count)} to this stack",
        BagMoveKind.Swap => $"Swap with {move.ToName}",
        _ => move.Count == move.From.Count ? $"Move to slot {move.ToNumber}" : $"Move {N(move.Count)} to slot {move.ToNumber}"
    };

    /// <summary>The player's message for a move's answer, and whether it is a warning.</summary>
    internal static (string Text, bool Warn) BagMoveMessage(BagMove move, StockStatus status, int moved) => status switch
    {
        StockStatus.BagMoved => (move.Kind switch
        {
            BagMoveKind.Merge => $"Added {N(Math.Max(moved, 1))} to the stack in slot {move.ToNumber}.",
            BagMoveKind.Swap => $"Swapped slots {move.FromNumber} and {move.ToNumber}.",
            _ => moved > 0 && moved < move.From.Count ? $"Moved {N(moved)} to slot {move.ToNumber}." : $"Moved to slot {move.ToNumber}."
        }, false),
        StockStatus.BagPartial => ($"Added {N(moved)} to the stack in slot {move.ToNumber}. It is full now; " +
            $"{N(Math.Max(0, move.From.Count - moved))} stayed in slot {move.FromNumber}.", false),
        StockStatus.BagNoRoom => (move.Kind == BagMoveKind.Merge ? $"The stack in slot {move.ToNumber} is full."
            : move.Count < move.From.Count ? WholeStackSwaps : "Those two slots can’t swap.", true),
        StockStatus.BagChanged => ("Your backpack changed before the move, so nothing moved. The ledger read it again: try once more.", true),
        StockStatus.BagRefused => ("The game kept those slots as they are (an equipped or selected item, such as a bow’s arrows or a " +
            "spell). The ledger read your backpack again.", true),
        StockStatus.BagMovesOff => (MovesNote(BackpackMoveState.Off)!, true),
        _ => ("", false)
    };

    private static string N(int count) => count.ToString("N0", CultureInfo.CurrentCulture);

    // Why a backpack stack cannot go into bound storage now while it can move within the backpack.
    private string TransfersOffNote => _backpack is { TransfersAvailable: false }
        ? "Transfers into bound storage are not available on this host right now."
        : "No bound chest is in reach to take it. Refresh the ledger, or come closer to your chests.";

    /// <summary>The host moves items within this reading's backpack now.</summary>
    private bool CanRearrange => _ready && !_stale && _pending is null && BagMatchesReading &&
        _backpack!.Moves == BackpackMoveState.Available;

    private int? StackLimitOf(ItemId item) => _bagStackLimits.TryGetValue(item, out var limit) ? limit : null;

    private BagMove? PlanBagMove(BackpackRow from, BackpackRow to, int count, out string? refusal)
    {
        if (MovesNote(_backpack?.Moves ?? BackpackMoveState.NeedsKiln) is { } off && from.Slot != to.Slot)
        {
            refusal = off;
            return null;
        }
        return PlanBagMove(from, to, SlotNumber(from), SlotNumber(to), count, StackLimitOf(from.Item), BagLabel(from), BagLabel(to),
            out refusal);
    }

    /// <summary>Sends <paramref name="count"/> of <paramref name="from"/> onto <paramref name="to"/>, or says why not.</summary>
    private void MoveInBag(BackpackRow from, BackpackRow to, int count)
    {
        _carry = null;
        if (!CanRearrange || !_backpack!.Rows.Contains(from) || !_backpack.Rows.Contains(to))
        {
            if (MovesNote(_backpack?.Moves ?? BackpackMoveState.NeedsKiln) is { } off) SetMessage(off, warning: true);
            return;
        }
        if (PlanBagMove(from, to, count, out var refusal) is not { } move)
        {
            if (refusal is not null) SetMessage(refusal, warning: true);
            return;
        }
        SendItem(BagMoveRequest(++_number, _ledger, move), move);
    }

    // A controller's A on a backpack slot: picks its stack up, puts a carried one down there, or lets it go on its own slot.
    private void CarryOrPlace(BackpackRow slot)
    {
        if (_carry is { } carried)
        {
            if (carried.Slot == slot.Slot) StopCarry();
            else MoveInBag(carried, slot, carried.Count);
            return;
        }
        if (slot.Item.IsNone) return;
        if (MovesNote(_backpack?.Moves ?? BackpackMoveState.NeedsKiln) is { } off)
        {
            SetMessage(off, warning: true);
            return;
        }
        if (slot.Equipped)
        {
            SetMessage(EquippedStays, warning: true);
            return;
        }
        if (!CanRearrange || !CanDeposit(slot)) return;
        _carry = slot;
        SetMessage($"Carrying {BagLabel(slot)}. Press A on another slot to put it there, B to let it go.");
    }

    private void StopCarry()
    {
        if (_carry is null) return;
        _carry = null;
        SetMessage("");
    }

    // A backpack slot under a held backpack stack, or the slot a controller would put a carried stack in: a gold edge and
    // what the drop does, a red edge and why not.
    private void DrawBagTarget(UiKit k, BackpackRow slot, BackpackRow held, int count, TerminalInventoryDrag.Area target, bool over,
        float x, float y1)
    {
        if (!over) return;
        var move = PlanBagMove(held, slot, count, out var refusal);
        DrawDragBorder(k, target, move is null ? UiToken.Bad : UiToken.Gold, over: true, UiLayer.Foreground);
        var text = move is { } m ? BagDropTip(m) : refusal;
        if (text is not null) k.Tip(x, y1 + k.U(4), text, _tipArea.X + _tipArea.Width);
        // (a Ctrl-drag's icon keeps "Split": the amount is asked for)
        if (_mouseDrag.Dragging is { Split: false } && move is not null)
            _heldOver = (true, SlotFlagsOf.ShowsCount(move.Count, held.Flags) ? N(move.Count) : null);
    }
}
