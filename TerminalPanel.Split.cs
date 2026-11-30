using System.Globalization;
using Kiln;

namespace KilnStorageTerminal;

internal sealed partial class TerminalPanel
{
    private const string TransferShortcuts = "\nShift-drag: move a full stack\nShift-click: move to an empty slot\nCtrl-click or Ctrl-drag: choose amount";
    private UiScreen? _splitScreen;
    private UiTheme? _splitTheme;
    private StackSplit? _split;

    private sealed class StackSplit(TerminalInventoryDrag.Source source, BackpackRow? target, int limit, bool fromDrop)
    {
        internal TerminalInventoryDrag.Source Source { get; } = source;
        internal BackpackRow? Target { get; } = target;
        internal int Limit { get; } = limit;
        internal bool FromDrop { get; } = fromDrop;
        internal int Slider = (limit + 1) / 2;
        internal string Text = ((limit + 1) / 2).ToString(CultureInfo.InvariantCulture);
    }

    private void HandleInventoryGesture(UiDraw ui, UiItem rect, TerminalInventoryDrag.Source source)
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
        _mouseDrag.Begin(source, area, modifier);
    }

    private void QuickMove(TerminalInventoryDrag.Source source)
    {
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

    internal static bool TrySplitAmount(string text, int limit, out int amount) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out amount) &&
        amount > 0 && amount <= limit;

    private void OpenSplit(TerminalInventoryDrag.Source source, BackpackRow? target = null, bool fromDrop = false)
    {
        _mouseDrag.Cancel();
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
                !CanMoveItem || _readingNumber != split.Source.Reading ||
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

            float scale = Math.Min(ui.Scale, Math.Min(ui.Width / 550, ui.Height / 550));
            float width = 365 * scale, height = 250 * scale;
            ui.SetCursor((ui.Width - width) / 2, (ui.Height - height) / 2);
            using var bodyFont = ui.FontSize(16 * scale / ui.Scale);
            using var bg = ui.PushColor(UiColorSlot.ChildBg, Slate);
            using var padding = ui.PushVar(UiStyleVar.WindowPadding, 16 * scale, 13 * scale);
            using var spacing = ui.PushVar(UiStyleVar.ItemSpacing, 8 * scale, 7 * scale);
            if (ui.BeginChild("split-amount", width, height, UiChildFlags.Border | UiChildFlags.NavFlattened))
                DrawSplitControls(ui, split, scale);
            ui.EndChild();
        }
    }

    private void DrawSplitControls(UiDraw ui, StackSplit split, float scale)
    {
        using (ui.Font(UiFont.GameBold)) ui.Text(Gold, split.FromDrop ? "Move items" : "Split stack");
        var stock = split.Source.Stock;
        var bag = split.Source.Backpack;
        ui.ItemIconTrimmed(split.Source.Face, 40 * scale);
        ui.SameLine();
        DrawInventoryCaption(ui, stock?.Name ?? BagLabel(bag!.Value));
        ui.TextDisabled(stock is null ? "Move to bound storage"
            : split.Target is { } target ? $"Move to backpack slot {Array.IndexOf(_backpack!.Rows, target) + 1}"
            : "Move to backpack");
        ui.Separator();

        ui.NextItemWidth(-1);
        if (ui.Slider("##split-slider", ref split.Slider, 1, split.Limit))
            split.Text = split.Slider.ToString(CultureInfo.InvariantCulture);
        ui.DefaultFocus();
        bool entered = ui.TextField("##split-quantity", ref split.Text, 16, UiTextFieldFlags.EnterReturns,
            width: 95 * scale);
        var valid = TrySplitAmount(split.Text, split.Limit, out int amount);
        if (valid) split.Slider = amount;
        ui.SameLine();
        ui.Text(valid ? Pale : Warning, $"Quantity (1–{split.Limit:N0})");

        bool move = ActionButton(ui, "Move", valid) || (valid && ui.HasBlockWidgets && entered);
        ui.SameLine();
        if (ui.Button("Cancel"))
        {
            CloseSplit();
            return;
        }
        if (!move || !IsTopScreen(_splitScreen)) return;
        CloseSplit();
        if (bag is { } slot)
            Deposit(slot, exact: amount);
        else
            Withdraw(stock!, split.Target, exact: amount);
    }
}
