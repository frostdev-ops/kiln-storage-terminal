using System.Globalization;
using Kiln;

namespace KilnStorageTerminal;

internal sealed partial class TerminalPanel
{
    // The host may deliver the two messages for a reading in either order.
    private uint? _readingNumber;
    private BackpackSnapshot? _backpack;
    private BackpackSnapshot? _nextBag;
    private readonly BackpackAssembler _bags = new();
    private readonly Dictionary<ItemId, string> _bagNames = [];
    private readonly Dictionary<ItemId, int> _bagStackLimits = [];
    private BackpackRow? _selectedBag;
    private readonly TerminalInventoryDrag _mouseDrag = new();
    private bool _wholeStack;
    private bool _searchKeys;
    private bool _focusSearchKeys;
    private string? _jumpTo;
    private string _focusedStock = "";
    private string _focusedBag = "";
    private string[] _letters = [];

    private bool BagMatchesReading => _backpack is { } bag && bag.Number == _readingNumber;
    private bool CanMoveItem => _ready && !_stale && !_oversized && _pending is null &&
        BagMatchesReading && _backpack!.TransfersAvailable && Array.Exists(_bindings, b => b.Present);

    private void ResetInventory()
    {
        _readingNumber = null;
        _mouseDrag.Cancel();
        _backpack = _nextBag = null;
        _bags.Clear();
        _bagNames.Clear();
        _bagStackLimits.Clear();
        _selectedBag = null;
        _wholeStack = _searchKeys = _focusSearchKeys = false;
        _jumpTo = null;
        _focusedStock = _focusedBag = "";
        _letters = [];
    }

    public void Receive(BackpackSnapshot snapshot)
    {
        lock (_gate)
        {
            if (_disposed || !Client.InGame || _world != Client.ClientWorldSession) return;
            bool current = snapshot.Number == _readingNumber;
            bool incoming = _pending is { } pending && pending.Action != LedgerAction.ScanNearby &&
                snapshot.Number == pending.Number;
            if (!current && !incoming) return;
            // Keep reassembling the newest reading once its stock request has gone out.
            if (current && _pending is { } newer && newer.Action != LedgerAction.ScanNearby && newer.Number != snapshot.Number) return;
            if (_bags.Accept(snapshot) is not { } complete) return;
            if (current) ApplyBackpack(complete);
            else _nextBag = complete;
        }
    }

    private void AcceptReading(uint number)
    {
        _readingNumber = number;
        if (_nextBag is { } bag && bag.Number == number) ApplyBackpack(bag);
        _nextBag = null;
    }

    private void ApplyBackpack(BackpackSnapshot snapshot)
    {
        _backpack = snapshot;
        _bagScroll.ContentsChanged();
        _bagNames.Clear();
        _bagStackLimits.Clear();
        foreach (var row in snapshot.Rows)
        {
            if (row.Item.IsNone || _bagNames.ContainsKey(row.Item)) continue;
            _bagNames[row.Item] = Items.DisplayName(row.Item) ?? $"0x{row.Item.Value:x8}";
            // A joined client has no item catalog. Let its host decide capacity.
            if (Client.IsHosting && Items.Available && Items.Get(row.Item) is { } item)
                _bagStackLimits[row.Item] = item.IsGear ? 1 : Math.Max(1, item.MaxStack);
        }
        if (_selectedBag is { } selected) _selectedBag = RefreshBagSelection(selected, snapshot.Rows);
    }

    internal static BackpackRow? RefreshBagSelection(BackpackRow selected, BackpackRow[] rows)
    {
        foreach (var row in rows)
            if (row.Slot == selected.Slot && row.Item == selected.Item && row.ItemEntity == selected.ItemEntity &&
                row.Stamp == selected.Stamp) return row;
        return null;
    }

    private void SelectStock(NamedStock item) => _selected = item;

    private static bool CanDeposit(BackpackRow slot) =>
        !slot.Item.IsNone && slot.Count > 0 && (slot.ItemEntity.IsNone || slot.Stamp != 0);

    internal static bool Accepts(BackpackRow slot, uint item, int? stackLimit = null) =>
        slot.Item.IsNone || (slot.Item.Value == item && slot.ItemEntity.IsNone &&
            (stackLimit is null || slot.Count < stackLimit));

    private bool CanWithdrawHere(BackpackRow slot, uint item) =>
        Accepts(slot, item, _bagStackLimits.TryGetValue(new(item), out var limit) ? limit : null);

    private void Deposit(BackpackRow slot, bool? wholeStack = null, int? exact = null, bool toEmpty = false)
    {
        if (!CanMoveItem || !CanDeposit(slot) || !_backpack!.Rows.Contains(slot)) return;
        var quantity = exact ?? ((wholeStack ?? _wholeStack) ? Math.Min(slot.Count, LedgerItemRequest.MaxQuantity) : 1);
        SendItem(new(++_number, toEmpty ? LedgerItemAction.DepositToEmpty : LedgerItemAction.Deposit, _ledger, slot.Item, quantity,
            slot.Slot, slot.ItemEntity, slot.Stamp, slot.Count));
    }

    private void Withdraw(NamedStock item, BackpackRow? target = null, bool? wholeStack = null, int? exact = null)
    {
        if (!CanMoveItem || (target is { } slot && (!CanWithdrawHere(slot, item.Id) || !_backpack!.Rows.Contains(slot)))) return;
        SendItem(new(++_number, LedgerItemAction.Withdraw, _ledger, new(item.Id), exact ?? ((wholeStack ?? _wholeStack) ? 0 : 1),
            target?.Slot ?? default, SeenCount: target?.Count ?? 0));
    }

    private void DrawInventoryWorkspace(UiDraw ui, float scale)
    {
        if (_searchKeys)
        {
            _mouseDrag.Cancel();
            DrawSearchKeys(ui, scale);
            return;
        }

        if (HasTopScreen())
        {
            if (ui.KeyPressed(UiKey.GamepadLB, claim: true)) _jumpTo = "stock";
            if (ui.KeyPressed(UiKey.GamepadRB, claim: true)) _jumpTo = "bag";
        }
        if (ui.Button(_wholeStack ? "Amount: stack###amount" : "Amount: one###amount")) _wholeStack = !_wholeStack;
        ui.SameLine();
        if (ActionButton(ui, "Withdraw", CanMoveItem && _selected != null)) Withdraw(_selected!);
        if (_mouseDrag.Dragging is null) ui.Tooltip("Move the selected item type to a suitable backpack slot.");
        ui.SameLine();
        if (ActionButton(ui, "Deposit", CanMoveItem && _selectedBag is { } source && CanDeposit(source)))
            Deposit(_selectedBag!.Value);
        if (_mouseDrag.Dragging is null) ui.Tooltip("Move the selected backpack item into a bound chest.");
        DrawInventoryCaption(ui, "Shoulders: switch grids   ·   Left face: transfer   ·   Top face: split");

        var noScroll = UiWindowFlags.NoScrollbar | UiWindowFlags.NoScrollWithMouse;
        var avail = ui.Cursor.AvailHeight;
        if (ui.BeginChild("stored-contents", 0, Math.Max(1, avail * .56f), UiChildFlags.NavFlattened, noScroll))
            DrawContents(ui, scale);
        ui.EndChild();
        var contents = ui.LastItem;
        DrawStorageDropZone(ui, contents, scale);
        ui.Separator();
        if (ui.BeginChild("carried-contents", 0, 0, UiChildFlags.NavFlattened, noScroll))
            DrawBackpack(ui, scale);
        ui.EndChild();

    }

    private void HandleStockSlot(UiDraw ui, NamedStock item, UiItem rect)
    {
        if (rect.Focused) _focusedStock = item.Name;
        if (!rect.Visible || !(rect.Focused || rect.Clicked || _mouseDrag.AwaitingModifiedClick) || !CanMoveItem ||
            !HasTopScreen() || _readingNumber is not { } reading) return;
        if (rect.Focused && ui.KeyPressed(UiKey.GamepadX, claim: true))
        {
            Withdraw(item);
            return;
        }
        HandleInventoryGesture(ui, rect, new(reading, _wholeStack, item, null));
    }

    private void DrawStorageDropZone(UiDraw ui, UiItem contents, float scale)
    {
        if (!contents.Visible || _mouseDrag.Dragging is not { Backpack: { } slot } source) return;
        var target = TerminalInventoryDrag.Area.Of(contents);
        var over = _mouseDrag.IsOver(target);
        DrawDragBorder(ui, target, Gold, over, scale, UiLayer.Foreground);
        if (!_mouseDrag.TryDrop(target)) return;
        if (source.Split) OpenSplit(source, fromDrop: true);
        else Deposit(slot, source.WholeStack);
    }

    private void DrawMouseDragPreview(UiDraw ui, UiCursor screen, float scale)
    {
        if (_mouseDrag.Released || _mouseDrag.Dragging is not { } source || screen.AvailWidth <= 0 || screen.AvailHeight <= 0) return;

        // ItemIconTrimmed draws inside its window. This last sibling sits over BOTH scroll
        // panes. KILN_UI_WINDOW_NO_INPUTS is public in kiln_ui.h but unnamed in the .31 MDK.
        const UiWindowFlags noInputs = (UiWindowFlags)((1 << 9) | (1 << 16) | (1 << 17));
        ui.SetCursor(screen.X, screen.Y);
        using var padding = ui.PushVar(UiStyleVar.WindowPadding, 0, 0);
        using var border = ui.PushVar(UiStyleVar.ChildBorderSize, 0);
        if (ui.BeginChild("held-item-art", screen.AvailWidth, screen.AvailHeight, UiChildFlags.None,
                noInputs | UiWindowFlags.NoBackground | UiWindowFlags.NoScrollbar | UiWindowFlags.NoScrollWithMouse))
        {
            var view = ui.Cursor;
            var viewport = new TerminalInventoryDrag.Area(view.ScreenX, view.ScreenY,
                view.ScreenX + view.AvailWidth, view.ScreenY + view.AvailHeight);
            if (_mouseDrag.PreviewBounds(viewport) is { } icon)
            {
                float inset = 6 * scale;
                ui.SetCursor(view.X + icon.Left - view.ScreenX + inset, view.Y + icon.Top - view.ScreenY + inset);
                ui.ItemIconTrimmed(source.Item, Math.Max(1, icon.Right - icon.Left - 2 * inset));
                DrawQuantity(ui, icon, source.AmountLabel, scale);
            }
        }
        ui.EndChild();
    }

    private static void DimLiftedSlot(UiDraw ui, UiItem slot, float scale) =>
        ui.DrawRect(UiLayer.Window, slot.MinX + scale, slot.MinY + scale,
            slot.MaxX - scale, slot.MaxY - scale, Slate.WithAlpha(165), 3 * scale);

    private static void DrawDragBorder(UiDraw ui, TerminalInventoryDrag.Area target, Color color,
        bool over, float scale, UiLayer layer = UiLayer.Window)
    {
        if (target.Right <= target.Left || target.Bottom <= target.Top) return;
        float pad = 2 * scale;
        ui.DrawRect(layer, target.Left + pad, target.Top + pad, target.Right - pad,
            target.Bottom - pad, over ? color : color.WithAlpha(125), 3 * scale, (over ? 2.3f : 1.2f) * scale);
    }

    private void DrawBackpack(UiDraw ui, float scale)
    {
        using (ui.Font(UiFont.GameBold)) ui.Text(Gold, "Backpack");
        if (_backpack is not { } bag)
        {
            ui.TextWrapped("Waiting for backpack slots. Refresh if they do not appear.");
            return;
        }
        if (!bag.Readable)
        {
            ui.TextDisabled("Backpack unavailable. Refresh to read it again.");
            return;
        }
        ui.SameLine();
        ui.TextDisabled($"{bag.Rows.Count(s => !s.Item.IsNone)} / {bag.Rows.Length} slots");
        if (bag.Rows.Length == 0) return;

        if (ui.Cursor.AvailWidth > 190 * scale) ui.SameLine();
        if (ActionButton(ui, "Withdraw here", CanMoveItem && _selected != null &&
                _selectedBag is { } slot && CanWithdrawHere(slot, _selected.Id), small: true))
            Withdraw(_selected!, _selectedBag);
        if (_mouseDrag.Dragging is null) ui.Tooltip("Withdraw the selected stored item into the selected backpack slot.");
        var caption = !BagMatchesReading
            ? Environment.TickCount64 - _sentAt >= 8000 ? "Backpack refresh incomplete. Refresh to try again." : "Refreshing backpack…"
            : !bag.TransfersAvailable ? "Item transfers need Kiln 0.2.0-dev.31.30 or newer on the host."
            : _focusedBag.Length > 0 ? _focusedBag
            : _selectedBag is { } selected ? BagLabel(selected) : "Select a slot or drop an item onto it.";
        DrawInventoryCaption(ui, caption);
        _focusedBag = "";

        if (ui.BeginChild("backpack-grid", 0, 0, UiChildFlags.NavFlattened, UiWindowFlags.AlwaysVerticalScrollbar))
        {
            var viewport = ui.Cursor;
            DrawGrid(ui, scale, bag.Rows.Length, 52, "bag", _bagScroll, index => bag.Rows[index].Slot.Value,
                (index, x, y, side) => DrawBagSlot(ui, bag.Rows[index], index, viewport, x, y, side, scale));
        }
        ui.EndChild();
    }

    private string BagLabel(BackpackRow row) =>
        row.Item.IsNone ? "Empty slot" : _bagNames[row.Item];

    private void DrawBagSlot(UiDraw ui, BackpackRow slot, int index, UiCursor viewport, float x, float y,
        float side, float scale)
    {
        ui.SetCursor(x, y);
        using var id = ui.Id($"bag-{slot.Slot.Value}");
        using var fill = ui.PushColor(UiColorSlot.Button, _selectedBag?.Slot == slot.Slot ? Chosen : Slot);
        using var edge = ui.PushVar(UiStyleVar.FrameBorderSize, Math.Max(1, scale));
        if (ui.Button("##bag-slot", side, side) && _mouseDrag.Dragging is null) _selectedBag = slot;
        var rect = ui.LastItem;
        if (rect.Focused)
        {
            _focusedBag = $"Slot {index + 1}: {BagLabel(slot)}";
            if (HasTopScreen() && ui.KeyPressed(UiKey.GamepadX, claim: true))
            {
                if (!slot.Item.IsNone) Deposit(slot);
                else if (_selected != null) Withdraw(_selected, slot);
            }
        }
        if (!rect.Visible) return;
        if ((rect.Focused || rect.Clicked || _mouseDrag.AwaitingModifiedClick) && CanMoveItem && CanDeposit(slot) &&
            HasTopScreen() && _readingNumber is { } reading)
            HandleInventoryGesture(ui, rect, new(reading, _wholeStack, null, slot));

        if (_mouseDrag.Dragging is { Stock: { } from } source)
        {
            var target = TerminalInventoryDrag.Area.Of(rect).ClipTo(viewport);
            var over = _mouseDrag.IsOver(target);
            if (CanWithdrawHere(slot, from.Id))
            {
                if (over) DrawDragBorder(ui, target, Gold, over: true, scale);
                if (_mouseDrag.TryDrop(target))
                {
                    if (source.Split) OpenSplit(source, slot, fromDrop: true);
                    else Withdraw(from, slot, source.WholeStack);
                }
            }
            else if (over)
            {
                DrawDragBorder(ui, target, Warning, over: true, scale);
                if (_mouseDrag.TryDrop(target)) SetMessage("That backpack slot cannot take this item.", warning: true);
            }
        }
        if (rect.Hovered && _mouseDrag.Dragging is null)
            ui.Tooltip($"Slot {index + 1}: {BagLabel(slot)}" + (CanDeposit(slot) ? TransferShortcuts : ""));
        if (!slot.Item.IsNone) DrawSlotArt(ui, slot.Item, slot.Count, rect, x, y, side, scale);
        if (_mouseDrag.Dragging?.Backpack?.Slot == slot.Slot) DimLiftedSlot(ui, rect, scale);
    }

    private void DrawSearchBar(UiDraw ui, float scale)
    {
        float buttons = ui.MeasureText("Keys").Width + ui.MeasureText("Clear").Width + 56 * scale;
        ui.NextItemWidth(-buttons);
        if ((ui.HeldMods & KeyMods.Ctrl) != 0 && HasTopScreen() && ui.KeyPressed(UiKey.F)) ui.FocusKeyboardHere();
        var edited = ui.TextField("##search-ledger", ref _filter, 120);
        ui.SameLine();
        if (ui.Button("Keys"))
        {
            _searchKeys = _focusSearchKeys = true;
            BuildLetters();
        }
        if (_mouseDrag.Dragging is null) ui.Tooltip("Search by choosing letters with a controller.");
        ui.SameLine();
        if (ActionButton(ui, "Clear", _filter.Length > 0))
        {
            _filter = "";
            edited = true;
        }
        if (edited) FilterItems();
    }

    private void FilterItems()
    {
        _filtered = Search(_items, _filter);
        if (_selected is { } item) _selected = Array.Find(_filtered, r => r.Id == item.Id);
        _stockScroll.ResetTop();
        _focusedStock = "";
        if (_searchKeys) BuildLetters();
    }

    private void BuildLetters()
    {
        _letters = SearchLetters(_filtered, _filter);
    }

    // Offer only letters that can extend the current search somewhere in an actual localized item name.
    internal static string[] SearchLetters(NamedStock[] stock, string filter)
    {
        var letters = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        int remaining = 119 - System.Text.Encoding.UTF8.GetByteCount(filter);
        foreach (var item in stock)
        {
            var name = item.Name;
            for (var i = 0; i < name.Length;)
            {
                int length = StringInfo.GetNextTextElementLength(name.AsSpan(i));
                if (i >= filter.Length && name.AsSpan(i - filter.Length, filter.Length)
                    .Equals(filter, StringComparison.CurrentCultureIgnoreCase))
                {
                    var next = name.Substring(i, length);
                    if (System.Text.Encoding.UTF8.GetByteCount(next) <= remaining)
                        letters.Add(next);
                }
                i += length;
            }
        }
        return letters.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private void DrawSearchKeys(UiDraw ui, float scale)
    {
        using (ui.Font(UiFont.GameBold)) ui.Text(Gold, "Search item names");
        ui.TextWrapped(_filter.Length == 0 ? "Choose letters to filter the ledger." : _filter);
        if (_focusSearchKeys && HasTopScreen()) { ui.FocusKeyboardHere(); _focusSearchKeys = false; }
        if (ui.Button($"Show results ({_filtered.Length})###done"))
        {
            _searchKeys = false;
            _jumpTo = "stock";
            return;
        }
        ui.SameLine();
        if (ActionButton(ui, "Delete letter", _filter.Length > 0))
        {
            var starts = StringInfo.ParseCombiningCharacters(_filter);
            _filter = _filter[..starts[^1]];
            FilterItems();
        }
        ui.SameLine();
        if (ActionButton(ui, "Clear", _filter.Length > 0)) { _filter = ""; FilterItems(); }
        if (ui.BeginChild("search-letters", 0, 0, UiChildFlags.NavFlattened))
        {
            int columns = Math.Max(1, (int)(ui.Cursor.AvailWidth / (58 * scale)));
            var keys = _letters;
            for (int i = 0; i < keys.Length; i++)
            {
                if (i % columns != 0) ui.SameLine();
                using var id = ui.Id($"glyph-{i}");
                var letter = keys[i];
                if (ui.Button(letter == " " ? "Space" : letter.ToUpper(CultureInfo.CurrentCulture), 48 * scale))
                {
                    _filter += letter;
                    FilterItems();
                }
            }
        }
        ui.EndChild();
    }
}
