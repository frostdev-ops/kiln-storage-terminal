using System.Globalization;
using Kiln;

namespace KilnStorageTerminal;

// Split stack (Ctrl-click, Ctrl-drag, the top face button, the inspector's Split): a small framed screen over the ledger
// with the item in its slot, where it goes, the game's slider for the amount (its number takes a typed value), quick picks,
// and Move. The move is the same checked transfer as a drag.
internal sealed partial class TerminalPanel
{
    private UiScreen? _splitScreen;
    private readonly UiKit _splitKit = new();
    private StackSplit? _split;
    // the slider takes left / right (the Move hint's own keyboard legend is up / down)
    private static readonly UiHint[] SplitHints =
        [new(UiHintAction.Move, "Amount", "←+→"), new(UiHintAction.Confirm, "Choose"), new(UiHintAction.Back, "Cancel")];
    private static readonly string[] QuickPicks = ["One##ledger.split.pick", "Half##ledger.split.pick", "All##ledger.split.pick"];

    private sealed class StackSplit(TerminalInventoryDrag.Source source, BackpackRow? target, int limit, bool fromDrop)
    {
        internal TerminalInventoryDrag.Source Source { get; } = source;
        internal BackpackRow? Target { get; } = target;
        internal int Limit { get; } = limit;
        internal bool FromDrop { get; } = fromDrop;
        internal int Amount = (limit + 1) / 2;
    }

    /// <param name="icon">Where the item's icon is drawn when that is not the whole of <paramref name="rect"/> (a stored item's
    /// tile): a press there holds the icon where it was pressed, any other a quarter in from its corner.</param>
    private void HandleInventoryGesture(UiDraw ui, UiItem rect, TerminalInventoryDrag.Source source, TerminalInventoryDrag.Area? icon = null)
    {
        var area = TerminalInventoryDrag.Area.Of(rect);
        if (_mouseDrag.AwaitingModifiedClick)
        {
            switch (_mouseDrag.TakeClick(source, area.ClipTo(ui.Cursor)))
            {
                case TerminalInventoryDrag.Modifier.Ctrl:
                    OpenSplit(source);
                    return;
                case TerminalInventoryDrag.Modifier.Shift:
                    QuickMove(source);
                    return;
            }
        }
        if (rect.Focused && ui.KeyPressed(UiKey.GamepadY, claim: true))
        {
            OpenSplit(source);
            return;
        }
        if (!rect.Clicked) return;

        var mods = ui.HeldMods;
        var modifier = (mods & KeyMods.Ctrl) != 0 ? TerminalInventoryDrag.Modifier.Ctrl
            : (mods & KeyMods.Shift) != 0 ? TerminalInventoryDrag.Modifier.Shift : TerminalInventoryDrag.Modifier.None;
        _mouseDrag.Begin(source, area, modifier, icon);
    }

    private void QuickMove(TerminalInventoryDrag.Source source)
    {
        if (!CanMoveItem)
        {
            SetMessage(TransfersOffNote, warning: true);
            return;
        }
        if (source.Backpack is { } slot)
        {
            Deposit(slot, wholeStack: true, toEmpty: true);
            return;
        }

        // Backpack rows are in the same order as the displayed grid. Send the chosen empty
        // slot as a checked destination so a replacement stack is never merged into.
        var empty = Array.FindIndex(_backpack!.Rows, row => row.Item.IsNone);
        if (empty < 0)
            SetMessage("There’s no empty slot in your backpack.", warning: true);
        else
            Withdraw(source.Stock!, _backpack.Rows[empty], wholeStack: true);
    }

    internal static int SplitLimit(long count, bool fromDrop = false) =>
        count <= 0 ? 0 : (int)Math.Min(fromDrop ? count : count - 1, LedgerItemRequest.MaxQuantity);

    /// <summary>The slider's value as an amount to move: rounded to a whole item, at least one and at most
    /// <paramref name="limit"/> (a typed number outside the range is kept inside it).</summary>
    internal static int SplitAmount(float value, int limit) =>
        limit <= 0 ? 0 : float.IsFinite(value) ? (int)Math.Clamp(MathF.Round(value), 1, limit) : 1;

    /// <summary>Whether the slider's typed number should move the items now: its edit ended (<paramref name="submitted"/>)
    /// with Enter, not with a click elsewhere (a mouse button is down on the frame a click ends it).</summary>
    internal static bool TypedAndEntered(bool submitted, bool enter, bool mouseDown) => submitted && enter && !mouseDown;

    private void OpenSplit(TerminalInventoryDrag.Source source, BackpackRow? target = null, bool fromDrop = false)
    {
        _mouseDrag.Cancel();
        if (source.Backpack is { } from && target is { } to)
        {
            OpenBagSplit(source, from, to);
            return;
        }
        if (!CanMoveItem)
        {
            SetMessage(TransfersOffNote, warning: true);
            return;
        }
        int limit = SplitLimit(source.Stock?.Count ?? source.Backpack!.Value.Count, fromDrop);
        if (limit == 0)
        {
            SetMessage("At least two items are needed to split a stack.", warning: true);
            return;
        }
        if (target is { } slot)
        {
            if (!CanWithdrawHere(slot, source.Stock!.Id)) return;
            if (!_bagStackLimits.TryGetValue(source.Item, out int stackLimit) &&
                Client.IsHosting && Items.Available && Items.Get(source.Item) is { } item)
            {
                stackLimit = item.IsGear ? 1 : Math.Max(1, item.MaxStack);
            }
            if (stackLimit > 0) limit = Math.Min(limit, stackLimit - slot.Count);
            if (limit <= 0)
            {
                SetMessage("That backpack slot has no room for this item.", warning: true);
                return;
            }
        }
        _split = new(source, target, limit, fromDrop);
        if (_splitScreen is not null) _splitScreen.Title = fromDrop ? "Move items" : "Split stack";
        _splitScreen?.Open();
    }

    // Ctrl-drag within the backpack (0.8.2): how many of the stack go into an empty slot or onto the same item (as much as that
    // stack has room for, when the reader knows its max stack); onto another item only the whole stack goes, swapped.
    private void OpenBagSplit(TerminalInventoryDrag.Source source, BackpackRow from, BackpackRow to)
    {
        if (PlanBagMove(from, to, from.Count, out var refusal) is not { } whole)
        {
            if (refusal is not null) SetMessage(refusal, warning: true);
            return;
        }
        if (whole.Kind == BagMoveKind.Swap)
        {
            // one item is its whole stack: it swaps; part of a larger stack cannot
            if (from.Count == 1) MoveInBag(from, to, 1);
            else SetMessage(WholeStackSwaps, warning: true);
            return;
        }
        int limit = Math.Min(Math.Min(from.Count, LedgerItemRequest.MaxQuantity),
            whole.Kind == BagMoveKind.Merge && StackLimitOf(from.Item) is { } most ? most - to.Count : int.MaxValue);
        if (limit <= 1)
        {
            MoveInBag(from, to, Math.Max(1, limit));
            return;
        }
        _split = new(source, to, limit, fromDrop: true);
        if (_splitScreen is not null) _splitScreen.Title = "Move items";
        _splitScreen?.Open();
    }

    private void CloseSplit()
    {
        _split = null;
        _splitScreen?.Close();
    }

    private void DrawSplit(UiDraw ui)
    {
        lock (_gate)
        {
            if (_split is not { } split || _disposed || _screen?.IsOpen != true ||
                !(split.Source.Backpack is not null && split.Target is not null ? CanRearrange : CanMoveItem) ||
                _readingNumber != split.Source.Reading ||
                (split.Target is { } target && !_backpack!.Rows.Contains(target)))
            {
                CloseSplit();
                return;
            }

            bool cancel = Interlocked.Exchange(ref _faceBackPressed, 0) != 0;
            if (IsTopScreen(_splitScreen) &&
                (cancel || ui.KeyPressed(UiKey.GamepadBack) || ui.KeyPressed(UiKey.Escape, claim: true)))
            {
                CloseSplit();
                return;
            }
            if (!UiWidgets.Available)
            {
                CloseSplit();
                return;
            }
            DrawSplitControls(ui, _splitKit.Begin(ui), split);
        }
    }

    private void DrawSplitControls(UiDraw ui, UiKit k, StackSplit split)
    {
        var area = k.ContentArea;
        var stripH = k.U(k.Tokens.Metric(UiMetric.FooterHeight) * 0.7f);
        float x0 = area.X + k.U(10), x1 = area.X + area.Width - k.U(10), y = area.Y + k.U(6);
        var stock = split.Source.Stock;
        var bag = split.Source.Backpack;

        // the item in its slot, its name and where it goes
        var side = k.U(84);
        LedgerLook.Slot(k, x0, y, x0 + side, y + side, hovered: false);
        LedgerLook.Item(k, split.Source.Face, x0 + side * 0.1f, y + side * 0.1f, side * 0.8f);
        LedgerLook.Count(k, x0 + side - k.U(3), y + side - k.U(3), side - k.U(8), stock?.Count ?? bag!.Value.Count);
        float tx = x0 + side + k.U(22);
        var name = stock?.Name ?? BagLabel(bag!.Value);
        var nameH = k.LineHeight(GameTextStyle.UiSubsection) * k.TextGrow;
        var where = split.Target is { } target ? $"To backpack slot {SlotNumber(target)}"
            : stock is null ? "To bound storage"
            : "To your backpack";
        var textTop = y + (side - nameH - k.LineHeight(GameTextStyle.UiControl, 21) * k.TextGrow) / 2;
        k.Text(tx, textTop, k.Fit(name, GameTextStyle.UiSubsection, 0, x1 - tx), GameTextStyle.UiSubsection, 0, UiToken.Ink);
        k.Text(tx, textTop + nameH, where, GameTextStyle.UiControl, 21, UiToken.Sub);
        y += side + k.U(6);

        // the amount: the game's slider (its number takes a typed value) and quick picks
        y = k.Divider(x0, x1, y, "Amount", $"1–{split.Limit.ToString("N0", CultureInfo.CurrentCulture)}");
        var ch = k.U(k.Tokens.Metric(UiMetric.ControlHeight));
        ui.PlaceNextWidget(x0, y + k.U(8), x1, y + k.U(8) + ch);
        float value = split.Amount;
        if (ui.ValueSlider("##ledger.split.amount", ref value, 1, split.Limit, 1, "%.0f",
                new UiWidgetOptions { DefaultFocus = true, Width = (x1 - x0) / k.Scale }))
            split.Amount = SplitAmount(value, split.Limit);
        // A typed number moves at once only when Enter ended the edit, as 0.7's quantity field did. The slider also answers
        // Submitted when a click elsewhere ends the edit (Cancel, a quick pick, the window): that only keeps the number.
        bool submitted = TypedAndEntered(ui.LastWidget.Submitted, ui.KeyPressed(UiKey.Enter),
            ui.ButtonHeld(UiMouseButton.Left) || ui.ButtonHeld(UiMouseButton.Right));
        y += k.U(8) + ch + k.U(14);
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight) * 0.8f);
        float px = x0, gap = k.U(10);
        for (int i = 0; i < QuickPicks.Length; i++)
        {
            int amount = i == 0 ? 1 : i == 1 ? (split.Limit + 1) / 2 : split.Limit;
            var w = LedgerLook.ButtonWidth(k, QuickPicks[i], 110);
            ui.PlaceNextWidget(px, y, px + w, y + bh);
            if (ui.ActionButton(QuickPicks[i], UiButtonKind.Secondary,
                    new UiWidgetOptions { Compact = true, Selected = split.Amount == amount }))
                split.Amount = amount;
            px += w + gap;
        }

        // the foot: Move (gold) and Cancel, over the hint bar
        var bottom = area.Y + area.Height - stripH - k.U(12);
        var fullH = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        string move = $"Move {split.Amount.ToString("N0", CultureInfo.CurrentCulture)}###ledger.split.move";
        var (a0, a1, b0, b1) = LedgerLook.TwoButtons(k, x0, x1, move, "Cancel");
        ui.PlaceNextWidget(a0, bottom - fullH, a1, bottom);
        bool go = ui.ActionButton(move, UiButtonKind.Primary) || submitted;
        ui.PlaceNextWidget(b0, bottom - fullH, b1, bottom);
        if (ui.ActionButton("Cancel##ledger.split.cancel", UiButtonKind.Secondary))
        {
            CloseSplit();
            return;
        }
        ui.PlaceNextWidget(area.X, area.Y + area.Height - stripH, area.X + area.Width, area.Y + area.Height);
        if (ui.HintBar(SplitHints) == 2)
        {
            CloseSplit();
            return;
        }

        if (!go || !IsTopScreen(_splitScreen)) return;
        var amountToMove = SplitAmount(split.Amount, split.Limit);
        CloseSplit();
        if (bag is { } slot && split.Target is { } to)
            MoveInBag(slot, to, amountToMove);
        else if (bag is { } slot2)
            Deposit(slot2, exact: amountToMove);
        else
            Withdraw(stock!, split.Target, exact: amountToMove);
    }
}
