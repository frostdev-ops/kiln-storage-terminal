using System.Globalization;
using Kiln;

namespace KilnStorageTerminal;

// The Items tab: the stock of the bound chests over the backpack's slots, the search line (a search box, the order, the view,
// the letter search for a controller), drag and drop between them, and the inspector of what is picked. Moves go through the
// host's checked moves (LedgerItemTransfers), as in 0.7. Since 0.8.2 the stock shows as tiles (icon, name, count), icons (the
// game's slots, the name in the tip) or a list (compact rows), each player's choice; the backpack keeps the game's eight
// columns in every view. Tips and the inspector say what the game's item view says: rarity, level, the line under the name,
// tags and the description.
internal sealed partial class TerminalPanel
{
    private const int SortByName = 0, SortByCount = 1;
    private static readonly IReadOnlyList<string> Sorts = ["By name", "Most first"];
    /// <summary>The view picker's choices, in <see cref="LedgerItemsView"/>'s order.</summary>
    internal static readonly IReadOnlyList<string> ViewNames = ["Tiles", "Icons", "List"];
    // The host may deliver the two messages for a reading in either order.
    private uint? _readingNumber;
    private BackpackSnapshot? _backpack;
    private BackpackSnapshot? _nextBag;
    private readonly BackpackAssembler _bags = new();
    private readonly Dictionary<ItemId, string> _bagNames = [];
    private readonly Dictionary<ItemId, int> _bagStackLimits = [];
    private BackpackRow? _selectedBag;
    private int _bagFilled;
    // The inspector shows the backpack slot picked last rather than the stored item.
    private bool _inspectBag;
    private readonly TerminalInventoryDrag _mouseDrag = new();
    private bool _wholeStack;
    private bool _searchKeys;
    private bool _focusSearchKeys;
    private string? _jumpTo;
    private string[] _letters = [];
    private (int First, int Last) _stockShown = (-1, -1);
    // the stored items' view when the mod gives no settings (tests, an offline render)
    private LedgerItemsView _itemsView = LedgerItemsView.Tiles;
    private readonly LedgerItemTexts _texts = new();
    private readonly LedgerGameView _gameView = new();
    // where tips may go: the screen's content area this frame
    private UiRect _tipArea;

    /// <summary>How the stored items show (0.8.2): the player's choice, kept in the client config.</summary>
    internal LedgerItemsView ItemsView => views?.ItemsView ?? _itemsView;

    /// <summary>Shows the stored items as <paramref name="view"/> and keeps it; the picked item (else the first in view)
    /// stays in view.</summary>
    internal void SetItemsView(LedgerItemsView view)
    {
        if (!Enum.IsDefined(view) || view == ItemsView) return;
        if (views is { } settings) settings.SetItemsView(view);
        else _itemsView = view;
        _stockScroll.Reveal(_selected?.Id);
    }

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
        _carry = null;
        _inspectBag = false;
        _wholeStack = _searchKeys = _focusSearchKeys = false;
        _jumpTo = null;
        _letters = [];
        _sort = SortByName;
        _stockShown = (-1, -1);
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
        _bagFilled = 0;
        foreach (var row in snapshot.Rows)
        {
            if (!row.Item.IsNone) _bagFilled++;
            if (row.Item.IsNone || _bagNames.ContainsKey(row.Item)) continue;
            _bagNames[row.Item] = ItemName(row.Face);
            // A joined client has no item catalog. Let its host decide capacity.
            if (Client.IsHosting && Items.Available && Items.Get(row.Item) is { } item)
                _bagStackLimits[row.Item] = item.IsGear ? 1 : Math.Max(1, item.MaxStack);
        }
        if (_selectedBag is { } selected) _selectedBag = RefreshBagSelection(selected, snapshot.Rows);
        if (_carry is { } carried) _carry = RefreshBagSelection(carried, snapshot.Rows);
    }

    internal static BackpackRow? RefreshBagSelection(BackpackRow selected, BackpackRow[] rows)
    {
        foreach (var row in rows)
            if (row.Slot == selected.Slot && row.Item == selected.Item && row.ItemEntity == selected.ItemEntity &&
                row.Stamp == selected.Stamp) return row;
        return null;
    }

    private void SelectStock(NamedStock item)
    {
        _selected = item;
        _inspectBag = false;
    }

    private void SelectBag(BackpackRow slot)
    {
        _selectedBag = slot;
        _inspectBag = true;
    }

    // An equipped item (0.8.1) stays where it is: shown in its slot, never moved by the ledger.
    internal static bool CanDeposit(BackpackRow slot) =>
        !slot.Item.IsNone && slot.Count > 0 && !slot.Equipped && (slot.ItemEntity.IsNone || slot.Stamp != 0);

    internal static bool Accepts(BackpackRow slot, uint item, int? stackLimit = null) =>
        slot.Item.IsNone || (slot.Item.Value == item && slot.ItemEntity.IsNone && !slot.Equipped &&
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

    // ---- the book ----

    private void DrawItemsBook(UiDraw ui, UiKit k, UiRect book, UiRect search, UiRect list, UiRect foot)
    {
        if (HasTopScreen() && !_searchKeys)
        {
            if (ui.KeyPressed(UiKey.GamepadLB, claim: true)) _jumpTo = "stock";
            if (ui.KeyPressed(UiKey.GamepadRB, claim: true)) _jumpTo = "bag";
        }
        string? counter = _oversized ? null : _filtered.Length == _items.Length ? Plural(_items.Length, "stack", "stacks")
            : $"{_filtered.Length:N0} of {_items.Length:N0}";
        k.BookHead(book, _searchKeys ? "Search by letter" : "Stored items", counter);
        DrawSearchLine(ui, k, search);
        string? range = null;
        if (_searchKeys)
        {
            _mouseDrag.Cancel();
            DrawSearchKeys(ui, k, list);
        }
        else
        {
            DrawInventory(ui, k, list);
            if (_stockShown.First >= 0 && !_oversized)
                range = $"{_stockShown.First + 1:N0}–{_stockShown.Last + 1:N0} of {_filtered.Length:N0}";
        }
        var mid = k.BookFoot(foot, range);
        RefreshButton(k, foot, mid);
    }

    // The search line: the search box, the order, and the letter search for a controller.
    private void DrawSearchLine(UiDraw ui, UiKit k, UiRect s)
    {
        float gap = k.U(12), sortW = k.U(196), viewW = k.U(150), keysW = LedgerLook.ButtonWidth(k, "Results", 130);
        float fieldRight = s.X + s.Width - sortW - viewW - keysW - 3 * gap;
        // Ctrl+F, or the hint, focuses the box (the kit's own find keys stay off: Y splits a focused stack)
        if (HasTopScreen() && (_focusSearch || (ui.HeldMods & KeyMods.Ctrl) != 0 && ui.KeyPressed(UiKey.F))) ui.FocusKeyboardHere();
        _focusSearch = false;
        ui.PlaceNextWidget(s.X, s.Y, fieldRight, s.Y + s.Height);
        if (ui.SearchField("##ledger.search", ref _filter, "Search the ledger", new UiWidgetOptions { NoFindKeys = true })) FilterItems();
        ui.PlaceNextWidget(fieldRight + gap, s.Y, fieldRight + gap + sortW, s.Y + s.Height);
        var sort = _sort;
        if (ui.Dropdown("##ledger.sort", ref _sort, Sorts) && sort != _sort) FilterItems();
        float vx = fieldRight + 2 * gap + sortW;
        ui.PlaceNextWidget(vx, s.Y, vx + viewW, s.Y + s.Height);
        int view = (int)ItemsView;
        if (ui.Dropdown("##ledger.view", ref view, ViewNames) && view != (int)ItemsView) SetItemsView((LedgerItemsView)view);
        _ = ui.InfoTip("How the stored items show: Tiles, Icons or List. Kept for the next time you open a ledger.");
        ui.PlaceNextWidget(s.X + s.Width - keysW, s.Y, s.X + s.Width, s.Y + s.Height);
        if (ui.ActionButton(_searchKeys ? "Results###ledger.letters" : "Letters###ledger.letters", UiButtonKind.Secondary,
                new UiWidgetOptions { Compact = true }))
        {
            if (_searchKeys)
            {
                _searchKeys = false;
                _jumpTo = "stock";
            }
            else
            {
                _searchKeys = _focusSearchKeys = true;
                BuildLetters();
            }
        }
        _ = ui.InfoTip(_searchKeys ? "Back to the items that match." : "Search by choosing letters with a controller.");
    }

    /// <summary>The rows shown: those matching the search, in the order picked.</summary>
    internal static NamedStock[] View(NamedStock[] stock, string filter, int sort) => Sort(Search(stock, filter), sort);

    /// <summary>Stock arrives in name order; "Most first" puts the largest counts first (then by name).</summary>
    internal static NamedStock[] Sort(NamedStock[] rows, int sort) => sort != SortByCount ? rows
        : rows.OrderByDescending(row => row.Count).ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(row => row.Id).ToArray();

    private void FilterItems()
    {
        _filtered = View(_items, _filter, _sort);
        if (_selected is { } item) _selected = Array.Find(_filtered, r => r.Id == item.Id);
        _stockScroll.ResetTop();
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

    // The letter search: what is typed, the results, and a key for each letter that continues a name.
    private void DrawSearchKeys(UiDraw ui, UiKit k, UiRect list)
    {
        float x0 = list.X + k.U(6), x1 = list.X + list.Width - k.U(14), y = list.Y + k.U(4);
        y += k.Paragraph(x0, y, x1 - x0, _filter.Length == 0 ? "Choose letters to filter the ledger." : _filter,
            GameTextStyle.UiSubsection, 0, _filter.Length == 0 ? UiToken.Sub : UiToken.Ink, maxLines: 2) + k.U(16);
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight) * 0.8f);
        string done = $"Show {Plural(_filtered.Length, "result", "results")}###ledger.letters.done", delete = "Delete letter###ledger.letters.delete",
            clear = "Clear###ledger.letters.clear";
        float bx = x0, gap = k.U(12);
        float Place(string label)
        {
            var w = LedgerLook.ButtonWidth(k, label);
            ui.PlaceNextWidget(bx, y, bx + w, y + bh);
            bx += w + gap;
            return w;
        }
        Place(done);
        if (ui.ActionButton(done, UiButtonKind.Primary, new UiWidgetOptions { Compact = true }))
        {
            _searchKeys = false;
            _jumpTo = "stock";
            return;
        }
        Place(delete);
        if (ui.ActionButton(delete, UiButtonKind.Secondary, new UiWidgetOptions { Compact = true, Disabled = _filter.Length == 0 }))
        {
            var starts = StringInfo.ParseCombiningCharacters(_filter);
            _filter = _filter[..starts[^1]];
            FilterItems();
        }
        Place(clear);
        if (ui.ActionButton(clear, UiButtonKind.Secondary, new UiWidgetOptions { Compact = true, Disabled = _filter.Length == 0 }))
        {
            _filter = "";
            FilterItems();
        }
        y += bh + k.U(18);

        k.At(list.X, y);
        if (ui.BeginChild("##ledger.letters", list.Width, Math.Max(k.U(40), list.Y + list.Height - y), UiChildFlags.NavFlattened,
                UiWindowFlags.NoBackground | UiWindowFlags.NoScrollbar))
        {
            var c = ui.Cursor;
            float side = k.U(64), keyGap = k.U(10), width = c.WindowWidth - k.U(14);
            int columns = Math.Max(1, (int)((width + keyGap) / (side + keyGap)));
            float top = c.WindowY - c.ScrollY + k.U(4), left = c.WindowX + k.U(4);
            var keys = _letters;
            if (keys.Length == 0)
                k.Paragraph(left, top, width, "No letter continues a name. Delete a letter or clear the search.", GameTextStyle.UiBody, 21, UiToken.Sub);
            for (int i = 0; i < keys.Length; i++)
            {
                float kx = left + i % columns * (side + keyGap), ky = top + i / columns * (side + keyGap);
                var letter = keys[i];
                var (clicked, item) = k.Hit("##ledger.letter." + i, kx, ky, kx + side, ky + side, focusNow: i == 0 && _focusSearchKeys && HasTopScreen());
                var fill = k.Tile(kx, ky, kx + side, ky + side, false, item);
                var label = letter == " " ? "Space" : letter.ToUpper(CultureInfo.CurrentCulture);
                var size = letter == " " ? 18f : 28f;
                var (_, lh) = k.Measure(label, GameTextStyle.UiSubsection, size);
                k.Text(kx + side / 2, ky + (side - lh) / 2, label, GameTextStyle.UiSubsection, size, fill ? UiToken.FocusInk : UiToken.Ink, TextAlign.Center);
                if (!clicked) continue;
                UiGameLook.PlaySound(UiSound.Click);
                _filter += letter;
                FilterItems();
            }
            if (keys.Length > 0) _focusSearchKeys = false;
            var rows = (keys.Length + columns - 1) / columns;
            LedgerLook.EndBody(k, c.WindowX, c.WindowX + width, top + rows * (side + keyGap));
        }
        else ui.EndChild();
    }

    // ---- the stock and the backpack ----

    /// <summary>A grid's cells: columns, a cell's size and the row pitch, in pixels. <paramref name="square"/>: cells at most
    /// <paramref name="cell"/> wide and as tall (slots); else at least that wide and <paramref name="height"/> tall (tiles).</summary>
    internal readonly record struct Grid(int Columns, float CellW, float CellH, float Gap)
    {
        internal float Pitch => CellH + Gap;
        internal int Rows(int count) => count <= 0 ? 0 : (count + Columns - 1) / Columns;
        internal float Height(int rows) => rows <= 0 ? 0 : rows * Pitch - Gap;

        internal static Grid Of(float width, float cell, float height, float gap, bool square)
        {
            width = Math.Max(1, width);
            int columns = Math.Max(1, square ? (int)MathF.Ceiling((width + gap) / (cell + gap)) : (int)MathF.Floor((width + gap) / (cell + gap)));
            float w = Math.Max(1, MathF.Floor((width + gap) / columns - gap));
            return new(columns, w, square ? w : height, gap);
        }

        /// <summary>The game's own inventory grid (0.8.1): eight columns, each 8-slot page of the backpack or a chest one row,
        /// so a slot sits where the game's inventory screen shows it; square cells at most <paramref name="cell"/> wide,
        /// smaller where the width needs it.</summary>
        internal static Grid Pages(float width, float cell, float gap)
        {
            float w = Math.Max(1, MathF.Floor(Math.Min(cell, (Math.Max(1, width) + gap) / PageSlots - gap)));
            return new(PageSlots, w, w, gap);
        }
    }

    /// <summary>The slots of one inventory page, the game's row.</summary>
    internal const int PageSlots = 8;

    private static Grid StockGrid(UiKit k, float width, LedgerItemsView view) => StockGridOf(view, width, k.U(1),
        k.LineHeight(GameTextStyle.UiListName, 22) * k.TextGrow, k.LineHeight(GameTextStyle.UiControl, 19) * k.TextGrow);

    /// <summary>The stored items' grid in a view (0.8.2), <paramref name="u"/> pixels a unit, the name's and the count's line
    /// heights: Tiles as in 0.8.0 (at least 270 units wide, two lines of text tall), Icons the game's square slots (at most
    /// 64 units), List compact rows (at least 360 units wide, one line tall).</summary>
    internal static Grid StockGridOf(LedgerItemsView view, float width, float u, float nameH, float countH) => view switch
    {
        LedgerItemsView.Icons => Grid.Of(width, 64 * u, 0, 8 * u, square: true),
        LedgerItemsView.List => Grid.Of(width, 360 * u, Math.Max(44 * u, Math.Max(nameH, countH) + 14 * u), 4 * u, square: false),
        _ => Grid.Of(width, 270 * u, Math.Max(20 * u + nameH + countH, 74 * u), 8 * u, square: false)
    };

    /// <summary>Where a stored item's icon is drawn in its cell (x, y) in a view: a tile's well, an icon's whole slot, a list
    /// row's small slot at its left. A drag holds the item by this icon.</summary>
    internal static TerminalInventoryDrag.Area StockIcon(LedgerItemsView view, float x, float y, Grid g, float u)
    {
        switch (view)
        {
            case LedgerItemsView.Icons:
                return new(x, y, x + g.CellW, y + g.CellH);
            case LedgerItemsView.List:
                float side = Math.Max(1, g.CellH - 10 * u), lx = x + 6 * u, ly = y + (g.CellH - side) / 2;
                return new(lx, ly, lx + side, ly + side);
            default:
                return StockWell(x, y, g.CellH, 9 * u, 3 * u, 58 * u);
        }
    }

    private static Grid BagGrid(UiKit k, float width) => Grid.Pages(width, k.U(58), k.U(6));

    // The stock's tiles over the backpack's slots: the backpack takes the rows it needs, up to three (or half the list), and
    // scrolls past them; the stock keeps the rest.
    private void DrawInventory(UiDraw ui, UiKit k, UiRect list)
    {
        float rail = k.U(14);
        var bag = _backpack is { Readable: true } b ? b : null;
        var bagGrid = BagGrid(k, list.Width - rail);
        int bagRows = bag is null ? 0 : bagGrid.Rows(bag.Rows.Length);
        float headH = k.U(16) + k.LineHeight(GameTextStyle.UiCaption, 16) + k.U(14);
        // whole rows only: at most three, and no more than fit in half the list
        int fit = (int)MathF.Floor((Math.Max(k.U(48), list.Height * 0.5f - headH) - k.U(6) + bagGrid.Gap) / bagGrid.Pitch);
        float bagH = bagRows == 0 ? k.U(48) : bagGrid.Height(Math.Clamp(Math.Min(bagRows, fit), 1, 3)) + k.U(6);
        float stockH = Math.Max(k.U(90), list.Height - headH - bagH);

        // the stored items
        k.At(list.X, list.Y);
        var noBar = UiWindowFlags.NoBackground | UiWindowFlags.NoScrollbar;
        if (ui.BeginChild("##ledger.stock", list.Width, stockH, UiChildFlags.NavFlattened, noBar))
            DrawStock(ui, k, new UiRect(list.X, list.Y, list.Width, stockH));
        ui.EndChild();
        DrawStorageDropZone(ui, k, ui.LastItem);

        // the backpack
        var y = k.Divider(list.X + k.U(6), list.X + list.Width - rail, list.Y + stockH, "Backpack", BagNote());
        k.At(list.X, y);
        if (ui.BeginChild("##ledger.bag", list.Width, Math.Max(k.U(40), list.Y + list.Height - y), UiChildFlags.NavFlattened, noBar))
            DrawBackpack(ui, k, bagGrid);
        ui.EndChild();
    }

    private string BagNote()
    {
        if (_backpack is not { } bag) return "Waiting for your backpack";
        if (!bag.Readable) return "Unavailable";
        if (!BagMatchesReading)
            return Environment.TickCount64 - _sentAt >= 8000 ? "Refresh incomplete: refresh again" : "Refreshing…";
        if (!bag.TransfersAvailable) return "Transfers are not available on this host right now";
        return $"{_bagFilled:N0} / {bag.Rows.Length:N0} slots";
    }

    private void DrawStock(UiDraw ui, UiKit k, UiRect area)
    {
        _stockShown = (-1, -1);
        if (_oversized)
        {
            if (BindingsOmitted)
                k.EmptyState(area, "The binding list exceeds the host’s message limit.",
                    "Remove an unused cross-base link or ask the host to raise the message limit, then refresh.");
            else k.EmptyState(area, "There are too many item types to show in one reading.", "Unbind a chest to narrow the list.");
            return;
        }
        if (_filtered.Length == 0)
        {
            DrawStockEmpty(k, area);
            return;
        }
        var c = ui.Cursor;
        var view = ItemsView;
        var grid = StockGrid(k, c.WindowWidth - k.U(14), view);
        _stockShown = DrawGrid(ui, k, _filtered.Length, grid, "stock", _stockScroll, i => _filtered[i].Id,
            (i, x, y, jump) => DrawStockCell(ui, k, _filtered[i], x, y, grid, jump, view));
    }

    private void DrawStockEmpty(UiKit k, UiRect area)
    {
        if (_filter.Trim().Length != 0)
        {
            if (k.EmptyState(area, $"Nothing in the ledger matches “{_filter.Trim()}”.", "Try another word, or clear the search.",
                    "Clear search##ledger.clear"))
            {
                _filter = "";
                FilterItems();
            }
            return;
        }
        if (_bindings.Length == 0)
        {
            if (k.EmptyState(area, "Bind a chest to add its contents.", "Find the chests in reach on the Chests tab. Each binding uses one Ledger Page.",
                    _canBind ? "Find chests##ledger.find.empty" : null, new UiWidgetOptions { Disabled = _pending is not null || _stale }))
            {
                _tab = ChestsTab;
                Send(LedgerAction.ScanNearby);
            }
            return;
        }
        if (_bindings.Any(chest => chest.Present)) k.EmptyState(area, "The chests in reach are empty.", "Deposit from your backpack below.");
        else if (_bindings.All(chest => chest.Missing))
            k.EmptyState(area, "The bound chests are missing.", "Unbind them on the Chests tab to get their Ledger Pages back.");
        else k.EmptyState(area, "The bound chests are out of reach.", "Reconnect a Flame Relay path, then refresh.");
    }

    private void DrawBackpack(UiDraw ui, UiKit k, Grid grid)
    {
        var c = ui.Cursor;
        float x = c.WindowX + k.U(6), y = c.WindowY + k.U(6), w = c.WindowWidth - k.U(26);
        if (_backpack is not { } bag)
        {
            k.Paragraph(x, y, w, "Waiting for your backpack’s slots. Refresh if they do not appear.", GameTextStyle.UiBody, 21, UiToken.Sub);
            return;
        }
        if (!bag.Readable)
        {
            k.Paragraph(x, y, w, "Your backpack could not be read. Refresh to read it again.", GameTextStyle.UiBody, 21, UiToken.Warn);
            return;
        }
        if (bag.Rows.Length == 0) return;
        var viewport = ui.Cursor;
        DrawGrid(ui, k, bag.Rows.Length, grid, "bag", _bagScroll, index => bag.Rows[index].Slot.Value,
            (index, sx, sy, jump) => DrawBagSlot(ui, k, bag.Rows[index], index, viewport, sx, sy, grid.CellW, jump));
    }

    // A virtualised grid in the current child region: the first visible cell's key keeps the view when rows change
    // (TerminalGridScroll), the shoulder buttons' jump lands on the first row in view, the kit's rail beside it. Answers the
    // first and last cells fully in view.
    private (int First, int Last) DrawGrid(UiDraw ui, UiKit k, int count, Grid g, string pane, TerminalGridScroll scroll,
        Func<int, ulong> keyAt, Action<int, float, float, bool> drawCell)
    {
        var origin = ui.Cursor;
        if (count <= 0 || origin.WindowHeight <= 0) return (-1, -1);
        float pitch = g.Pitch;
        int rows = g.Rows(count);
        var target = scroll.ScrollTarget(count, g.Columns, pitch, keyAt, origin.ScrollY, origin.WindowHeight, g.CellH);
        var scrollMax = Math.Max(0, g.Height(rows) - origin.WindowHeight);
        var visibleScroll = Math.Clamp(target ?? origin.ScrollY, 0, scrollMax);
        if (Math.Abs(visibleScroll - origin.ScrollY) >= .5f)
        {
            // ScrollHere targets the previous item's top minus item spacing.
            using var noSpacing = ui.PushVar(UiStyleVar.ItemSpacing, 0, 0);
            ui.SetCursor(origin.X, origin.Y + visibleScroll);
            ui.Space(0, 0);
            ui.ScrollHere(0);
            ui.SetCursor(origin.X, origin.Y);
        }
        scroll.Remember(count, g.Columns, pitch, visibleScroll, keyAt);

        // A pending scroll applies to the drawing at once; the region adopts it next frame.
        float top = origin.ScreenY + origin.ScrollY - visibleScroll, left = origin.ScreenX;
        int topRow = (int)MathF.Floor(visibleScroll / pitch);
        int first = Math.Clamp(topRow - 1, 0, rows - 1);
        int end = Math.Min(rows, (int)MathF.Ceiling((visibleScroll + origin.WindowHeight) / pitch) + 1);
        int jumpRow = Math.Clamp(topRow, first, end - 1);
        for (int row = first; row < end; row++)
        {
            for (int column = 0; column < g.Columns; column++)
            {
                int index = row * g.Columns + column;
                if (index >= count) break;
                bool jump = _jumpTo == pane && row == jumpRow && column == 0 && HasTopScreen();
                if (jump) _jumpTo = null;
                drawCell(index, left + column * (g.CellW + g.Gap), top + row * pitch, jump);
            }
        }
        ui.SetCursor(origin.X, origin.Y + g.Height(rows) - 1);
        ui.Space(1, 1);
        k.ScrollRail(origin.WindowX + origin.WindowWidth - k.U(8), origin.WindowY + k.U(4), origin.WindowY + origin.WindowHeight - k.U(4),
            visibleScroll, scrollMax);
        int firstFull = Math.Min(count - 1, (int)MathF.Ceiling(visibleScroll / pitch - 0.001f) * g.Columns);
        int lastRow = (int)MathF.Floor((visibleScroll + origin.WindowHeight + g.Gap) / pitch) - 1;
        int lastFull = Math.Min(count - 1, (lastRow + 1) * g.Columns - 1);
        return lastFull < firstFull ? (firstFull, firstFull) : (firstFull, lastFull);
    }

    // One stored item in the view the player picked: its hit area, picking, the drag and its gestures as in every view, then
    // its look (a tile, an icon, a list row) and the tip.
    private void DrawStockCell(UiDraw ui, UiKit k, NamedStock item, float x, float y, Grid g, bool jump, LedgerItemsView view)
    {
        float x1 = x + g.CellW, y1 = y + g.CellH;
        using var id = ui.Id(item.Key);
        var (clicked, rect) = k.Hit("##stock", x, y, x1, y1, focusNow: jump);
        bool chosen = _selected?.Id == item.Id;
        if (clicked && _mouseDrag.Dragging is null)
        {
            SelectStock(item);
            UiGameLook.PlaySound(UiSound.Click);  // the kit's Hit plays hover and focus; a pick clicks like Kiln's rows
        }
        // the d-pad picks as it moves, as Kiln's lists do
        else if (rect.Focused && k.NavVisible && (!chosen || _inspectBag)) SelectStock(item);
        var icon = StockIcon(view, x, y, g, k.U(1));
        HandleStockSlot(ui, item, rect, icon);
        if (!rect.Visible) return;

        switch (view)
        {
            case LedgerItemsView.Icons:
                LedgerLook.Slot(k, x, y, x1, y1, rect.Hovered && _mouseDrag.Dragging is null, chosen);
                LedgerLook.Item(k, item.Icon, x + g.CellW * 0.1f, y + g.CellH * 0.1f, g.CellW * 0.8f);
                if (SlotFlagsOf.ShowsCount(item.Count, item.Single ? SlotFlags.Single : SlotFlags.None))
                    LedgerLook.Count(k, x1 - k.U(3), y1 - k.U(3), g.CellW - k.U(8), item.Count);
                if (rect.Focused) k.Focus(x, y, x1, y1);
                break;
            case LedgerItemsView.List:
                DrawStockRow(k, item, x, y, x1, g, chosen, rect, icon);
                break;
            default:
                DrawStockTile(k, item, x, y, x1, g, chosen, rect, icon);
                break;
        }
        // the tip on the pointer; with a controller only where the name is not shown (the inspector has the picked one)
        if (_mouseDrag.Dragging is null && (rect.Hovered || view == LedgerItemsView.Icons && rect.Focused && k.NavVisible))
            LedgerLook.ItemTip(k, StockTip(item), x, y, x1, y1, _tipArea);
        if (_mouseDrag.Dragging?.Stock?.Id == item.Id) DimLifted(k, x, y, x1, y1);
    }

    // Tiles (0.8.0): the icon in its well, the name and the count beside it.
    private static void DrawStockTile(UiKit k, NamedStock item, float x, float y, float x1, Grid g, bool chosen, UiItem rect,
        TerminalInventoryDrag.Area icon)
    {
        var fill = k.Tile(x, y, x1, y + g.CellH, chosen, rect);
        float wx = icon.Left, wy = icon.Top, well = icon.Right - icon.Left;
        LedgerLook.Slot(k, wx, wy, wx + well, wy + well, hovered: false);
        LedgerLook.Item(k, item.Icon, wx + well * 0.08f, wy + well * 0.08f, well * 0.84f);
        float tx = wx + well + k.U(14), right = x1 - k.U(14);
        float nameH = k.LineHeight(GameTextStyle.UiListName, 22) * k.TextGrow, countH = k.LineHeight(GameTextStyle.UiControl, 19) * k.TextGrow;
        float ty = y + (g.CellH - nameH - countH) / 2;
        k.Text(tx, ty, k.Fit(item.Name, GameTextStyle.UiListName, 22, Math.Max(k.U(20), right - tx)), GameTextStyle.UiListName, 22,
            fill ? UiToken.FocusInk : UiToken.Ink);
        k.Text(tx, ty + nameH, item.CountText, GameTextStyle.UiControl, 19, fill ? UiToken.FocusSub : UiToken.CaptionGold);
    }

    // List (0.8.2): a compact row, a small slot with the icon, the name, the count at the right.
    private static void DrawStockRow(UiKit k, NamedStock item, float x, float y, float x1, Grid g, bool chosen, UiItem rect,
        TerminalInventoryDrag.Area icon)
    {
        var fill = k.Tile(x, y, x1, y + g.CellH, chosen, rect);
        float side = icon.Right - icon.Left;
        LedgerLook.Slot(k, icon.Left, icon.Top, icon.Right, icon.Bottom, hovered: false);
        LedgerLook.Item(k, item.Icon, icon.Left + side * 0.08f, icon.Top + side * 0.08f, side * 0.84f);
        float right = x1 - k.U(12), countW = k.Measure(item.CountText, GameTextStyle.UiControl, 19).Width;
        float nameH = k.LineHeight(GameTextStyle.UiListName, 20) * k.TextGrow, countH = k.LineHeight(GameTextStyle.UiControl, 19) * k.TextGrow;
        float tx = icon.Right + k.U(12);
        k.Text(right, y + (g.CellH - countH) / 2, item.CountText, GameTextStyle.UiControl, 19,
            fill ? UiToken.FocusSub : UiToken.CaptionGold, TextAlign.Right);
        k.Text(tx, y + (g.CellH - nameH) / 2, k.Fit(item.Name, GameTextStyle.UiListName, 20, Math.Max(k.U(20), right - countW - k.U(14) - tx)),
            GameTextStyle.UiListName, 20, fill ? UiToken.FocusInk : UiToken.Ink);
    }

    // ---- tips and the inspector's facts (0.8.2) ----

    private ItemTipText StockTip(NamedStock item)
    {
        var (caption, description) = _texts.Of(item.Icon, Environment.TickCount64);
        return ItemDetails.Tip(item.Name, item.Look, caption, description, ItemDetails.CountLine(item.Count, single: false, "in the ledger"),
            several: item.Single && item.Count > 1);
    }

    /// <summary>A slot's tip (the backpack's, a chest's): "Slot 12 · 20" under the name; an equipped piece says it stays.</summary>
    private ItemTipText SlotTip(string where, string name, ItemId face, int count, SlotFlags flags, ItemLook look)
    {
        var (caption, description) = _texts.Of(face, Environment.TickCount64);
        bool equipped = (flags & SlotFlags.Equipped) != 0;
        var tip = ItemDetails.Tip(name, look, caption, description, SlotFlagsOf.ShowsCount(count, flags) ? $"{where} · {count:N0}" : where,
            equipped);
        return equipped ? tip with { Tags = tip.Tags + ": the ledger leaves it in place" } : tip;
    }

    /// <summary>The game-like facts at the top of an item's inspector: the line under its name, rarity and level, tags, the
    /// game's description and, when the player looked at it in the game's inventory this session, what that view said.
    /// Answers the bottom.</summary>
    private float ItemFacts(UiKit k, float x0, float x1, float y, ItemId item, ItemId face, string name, ItemLook look, bool several,
        bool equipped = false)
    {
        var now = Environment.TickCount64;
        var (caption, description) = _texts.Of(face, now);
        float w = x1 - x0, grow = k.TextGrow;
        if (ItemDetails.TypeLine(caption, look) is { } type)
        {
            k.Text(x0, y, k.Fit(type, GameTextStyle.UiBody, 22, w), GameTextStyle.UiBody, 22, UiToken.Sub);
            y += k.LineHeight(GameTextStyle.UiBody, 22) * grow + k.U(4);
        }
        if (ItemDetails.Meta(look, several) is { } meta)
        {
            float lh = k.LineHeight(GameTextStyle.UiControl, 20) * grow, tx = x0;
            if (look.RarityOf is { } rarity)
            {
                LedgerLook.RarityMark(k, x0 + k.U(6), y + lh / 2, k.U(12), rarity);
                tx += k.U(20);
            }
            k.Text(tx, y, k.Fit(meta, GameTextStyle.UiControl, 20, x1 - tx), GameTextStyle.UiControl, 20, UiToken.Ink);
            y += lh + k.U(4);
        }
        if (ItemDetails.Tags(caption, look, equipped) is { } tags)
        {
            k.Text(x0, y, k.Fit(tags, GameTextStyle.UiSecondary, 18, w), GameTextStyle.UiSecondary, 18, UiToken.Muted);
            y += k.LineHeight(GameTextStyle.UiSecondary, 18) * grow + k.U(4);
        }
        if (description is not null)
            y += k.U(6) + k.Paragraph(x0, y + k.U(6), w, description, GameTextStyle.UiBody, 21, UiToken.Ink, lineGap: 1.3f);
        var seen = _gameView.Lines(item, name, look, now);
        if (seen.Length > 0)
        {
            y = k.Divider(x0, x1, y + k.U(UiKit.SectionGapUnits), "Game item view", "as last seen");
            foreach (var line in seen)
                y += k.Paragraph(x0, y, w, line, GameTextStyle.UiSecondary, 18, UiToken.Sub, lineGap: 1.25f) + k.U(2);
        }
        return y + k.U(UiKit.SectionGapUnits);
    }

    /// <summary>The icon well of a stored item's tile at (x, y): at most 58 units square, centred down the tile's left.</summary>
    internal static TerminalInventoryDrag.Area StockWell(UiKit k, float x, float y, Grid g) =>
        StockWell(x, y, g.CellH, k.U(9), k.U(3), k.U(58));

    internal static TerminalInventoryDrag.Area StockWell(float x, float y, float cellH, float pad, float nudge, float most)
    {
        float well = Math.Min(most, cellH - 2 * pad);
        float wx = x + pad + nudge, wy = y + (cellH - well) / 2;
        return new(wx, wy, wx + well, wy + well);
    }

    private void HandleStockSlot(UiDraw ui, NamedStock item, UiItem rect, TerminalInventoryDrag.Area icon)
    {
        if (!rect.Visible || !(rect.Focused || rect.Clicked || _mouseDrag.AwaitingModifiedClick) || !CanMoveItem ||
            !HasTopScreen() || _readingNumber is not { } reading) return;
        if (rect.Focused && ui.KeyPressed(UiKey.GamepadX, claim: true))
        {
            Withdraw(item);
            return;
        }
        HandleInventoryGesture(ui, rect, new(reading, _wholeStack, item, null), icon);
    }

    private void DrawStorageDropZone(UiDraw ui, UiKit k, UiItem contents)
    {
        if (!contents.Visible || _mouseDrag.Dragging is not { Backpack: { } slot } source) return;
        var target = TerminalInventoryDrag.Area.Of(contents);
        var over = _mouseDrag.IsOver(target);
        DrawDragBorder(k, target, CanMoveItem ? UiToken.Gold : UiToken.Bad, over, UiLayer.Foreground);
        if (!_mouseDrag.TryDrop(target)) return;
        // a drag that only moves within the backpack (bound storage cannot take items now)
        if (!CanMoveItem) SetMessage(TransfersOffNote, warning: true);
        else if (source.Split) OpenSplit(source, fromDrop: true);
        else Deposit(slot, source.WholeStack);
    }

    private void DrawBagSlot(UiDraw ui, UiKit k, BackpackRow slot, int index, UiCursor viewport, float x, float y, float side, bool jump)
    {
        float x1 = x + side, y1 = y + side;
        using var id = ui.Id($"bag-{slot.Slot.Value}");
        var (clicked, rect) = k.Hit("##bag-slot", x, y, x1, y1, focusNow: jump);
        bool chosen = _selectedBag?.Slot == slot.Slot;
        if (clicked && _mouseDrag.Dragging is null)
        {
            SelectBag(slot);
            UiGameLook.PlaySound(UiSound.Click);
            // a controller's A picks the stack up, or puts a carried one down here (0.8.2)
            if (k.NavVisible && HasTopScreen()) CarryOrPlace(slot);
        }
        if (rect.Focused)
        {
            if (k.NavVisible && (!chosen || !_inspectBag)) SelectBag(slot);
            if (HasTopScreen() && ui.KeyPressed(UiKey.GamepadX, claim: true))
            {
                if (slot.Equipped) SetMessage(EquippedNote, warning: true);
                else if (!slot.Item.IsNone) Deposit(slot);
                else if (_selected != null) Withdraw(_selected, slot);
            }
        }
        if (!rect.Visible) return;
        if ((rect.Focused || rect.Clicked || _mouseDrag.AwaitingModifiedClick) && (CanMoveItem || CanRearrange) &&
            CanDeposit(slot) && HasTopScreen() && _readingNumber is { } reading)
            HandleInventoryGesture(ui, rect, new(reading, _wholeStack, null, slot));

        LedgerLook.Slot(k, x, y, x1, y1, rect.Hovered && _mouseDrag.Dragging is null, chosen);
        if (!slot.Item.IsNone)
        {
            var inset = side * 0.1f;
            LedgerLook.Item(k, slot.Face, x + inset, y + inset, side - 2 * inset);
            if (SlotFlagsOf.ShowsCount(slot.Count, slot.Flags)) LedgerLook.Count(k, x1 - k.U(3), y1 - k.U(3), side - k.U(8), slot.Count);
            // an equipped item stays in its place, dimmed as the ledger's own moves leave it alone
            if (slot.Equipped) DimLifted(k, x, y, x1, y1);
        }
        if (rect.Focused) k.Focus(x, y, x1, y1);

        if (_mouseDrag.Dragging is { Stock: { } from } source)
        {
            var target = TerminalInventoryDrag.Area.Of(rect).ClipTo(viewport);
            var over = _mouseDrag.IsOver(target);
            if (CanWithdrawHere(slot, from.Id))
            {
                if (over) DrawDragBorder(k, target, UiToken.Gold, over: true);
                if (_mouseDrag.TryDrop(target))
                {
                    if (source.Split) OpenSplit(source, slot, fromDrop: true);
                    else Withdraw(from, slot, source.WholeStack);
                }
            }
            else if (over)
            {
                DrawDragBorder(k, target, UiToken.Bad, over: true);
                if (_mouseDrag.TryDrop(target)) SetMessage("That backpack slot cannot take this item.", warning: true);
            }
        }
        // a backpack stack onto another backpack slot: moved, merged or swapped (0.8.2)
        else if (_mouseDrag.Dragging is { Backpack: { } held } bagDrag && held.Slot != slot.Slot)
        {
            var target = TerminalInventoryDrag.Area.Of(rect).ClipTo(viewport);
            // a Ctrl-drag asks for part of the stack: shown as part (only a whole stack swaps)
            int count = bagDrag.Split ? Math.Max(1, held.Count - 1) : BagDragCount(held, bagDrag.Half);
            DrawBagTarget(k, slot, held, count, target, _mouseDrag.IsOver(target), x, y1);
            if (_mouseDrag.TryDrop(target))
            {
                if (bagDrag.Split) OpenSplit(bagDrag, slot, fromDrop: true);
                else MoveInBag(held, slot, count);
            }
        }
        // a stack a controller carries: dimmed where it is, and where it would go on the focused slot
        if (_carry is { } carried)
        {
            if (carried.Slot == slot.Slot) DimLifted(k, x, y, x1, y1);
            else if (rect.Focused) DrawBagTarget(k, slot, carried, carried.Count, new(x, y, x1, y1), over: true, x, y1);
        }
        if ((rect.Hovered || rect.Focused && k.NavVisible) && _mouseDrag.Dragging is null && _carry is null)
        {
            if (slot.Item.IsNone) k.Tip(x, y1 + k.U(4), $"Slot {index + 1}: Empty slot", viewport.WindowX + viewport.WindowWidth);
            else LedgerLook.ItemTip(k, SlotTip($"Slot {index + 1}", BagLabel(slot), slot.Face, slot.Count, slot.Flags, slot.Look),
                x, y, x1, y1, _tipArea);
        }
        if (_mouseDrag.Dragging?.Backpack?.Slot == slot.Slot) DimLifted(k, x, y, x1, y1);
    }

    private const string EquippedNote = "Equipped in the game. The ledger leaves equipped items where they are; unequip it to store it.";

    private string BagLabel(BackpackRow row) =>
        row.Item.IsNone ? "Empty slot" : _bagNames.TryGetValue(row.Item, out var name) ? name : ItemName(row.Face);

    private int SlotNumber(BackpackRow row) => _backpack is { } bag ? Array.IndexOf(bag.Rows, row) + 1 : 0;

    private static void DimLifted(UiKit k, float x0, float y0, float x1, float y1) =>
        k.Rect(x0, y0, x1, y1, k.TokenColor(UiToken.PanelDark, 0.65f));

    private static void DrawDragBorder(UiKit k, TerminalInventoryDrag.Area target, UiToken token, bool over, UiLayer layer = UiLayer.Window)
    {
        if (target.Right <= target.Left || target.Bottom <= target.Top) return;
        float pad = k.U(2);
        k.Draw.DrawRect(layer, target.Left + pad, target.Top + pad, target.Right - pad, target.Bottom - pad,
            k.TokenColor(token, over ? 1 : 0.5f), 0, k.U(over ? 2.5f : 1.5f));
    }

    // The item held by a mouse drag, over both grids: a sibling of the page that takes no input, drawn last.
    private void DrawMouseDragPreview(UiDraw ui, UiKit k, UiCursor screen)
    {
        if (_mouseDrag.Released || _mouseDrag.Dragging is not { } source || screen.AvailWidth <= 0 || screen.AvailHeight <= 0) return;
        // KILN_UI_WINDOW_NO_INPUTS is public in kiln_ui.h but unnamed in UiWindowFlags.
        const UiWindowFlags noInputs = (UiWindowFlags)((1 << 9) | (1 << 16) | (1 << 17));
        ui.SetCursor(screen.X, screen.Y);
        using var padding = ui.PushVar(UiStyleVar.WindowPadding, 0, 0);
        using var border = ui.PushVar(UiStyleVar.ChildBorderSize, 0);
        if (ui.BeginChild("##ledger.held", screen.AvailWidth, screen.AvailHeight, UiChildFlags.None,
                noInputs | UiWindowFlags.NoBackground | UiWindowFlags.NoScrollbar | UiWindowFlags.NoScrollWithMouse))
        {
            var view = ui.Cursor;
            var viewport = new TerminalInventoryDrag.Area(view.ScreenX, view.ScreenY,
                view.ScreenX + view.AvailWidth, view.ScreenY + view.AvailHeight);
            if (_mouseDrag.PreviewBounds(viewport) is { } icon)
            {
                float side = icon.Right - icon.Left, inset = side * 0.1f;
                LedgerLook.Slot(k, icon.Left, icon.Top, icon.Right, icon.Bottom, hovered: true, chosen: true);
                LedgerLook.Item(k, source.Face, icon.Left + inset, icon.Top + inset, side - 2 * inset);
                // over a backpack slot it would go to: what that drop moves (0.8.2)
                if ((_heldOver.Set ? _heldOver.Label : source.AmountLabel) is { } amount)
                    LedgerLook.Label(k, icon.Right - k.U(3), icon.Bottom - k.U(3), amount);
            }
        }
        ui.EndChild();
    }

    // ---- the inspector ----

    private void ItemsInspector(UiDraw ui, UiKit k, UiRect info)
    {
        if (_ready && _inspectBag && _selectedBag is { } slot) BagInspector(ui, k, info, slot);
        else if (_ready && !_inspectBag && _selected is { } item) StockInspector(ui, k, info, item);
        else LedgerInspector(ui, k, info);
    }

    // Nothing picked: the ledger itself.
    private void LedgerInspector(UiDraw ui, UiKit k, UiRect info)
    {
        float x0 = info.X + k.U(35), x1 = info.X + info.Width - k.U(35);
        var heading = !_ready ? _pending is not null ? "Reading the Flame…" : "Not read yet"
            : _items.Length == 0 ? "Nothing stored" : $"{Plural(_total, "item", "items")} stored";
        var top = LedgerLook.InspectorHead(k, info, LedgerIcon(), "Flamebound Ledger", heading);
        var bottom = k.InspectorFootBottom(info);
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        var (bx0, bx1, y) = LedgerLook.BeginBody(k, "##ledger.overview", x0, x1, top, bottom - bh - k.U(16));
        if (!_ready)
        {
            y += k.Paragraph(bx0, y, bx1 - bx0, "The ledger lists what its bound chests hold, in one place, and moves items between them and your backpack.",
                GameTextStyle.UiBody, 24, UiToken.Sub, lineGap: 1.36f);
        }
        else
        {
            y += k.Paragraph(bx0, y, bx1 - bx0, "Everything in the bound chests in reach. Pick an item to see it, or drag it onto a backpack slot.",
                GameTextStyle.UiBody, 24, UiToken.Sub, lineGap: 1.36f) + k.U(UiKit.SectionGapUnits);
            y = k.Divider(bx0, bx1, y, "In reach");
            y = k.Pair(bx0, bx1, y, "Item types", _items.Length.ToString("N0", CultureInfo.CurrentCulture));
            y = k.Pair(bx0, bx1, y, "Items", _total.ToString("N0", CultureInfo.CurrentCulture));
            y = k.Pair(bx0, bx1, y, "Chests in reach", $"{_bindings.Count(row => row.Present):N0} of {_bindings.Length:N0}");
            y = AmountToggle(ui, k, bx0, bx1, y);
        }
        LedgerLook.EndBody(k, bx0, bx1, y);
        if (!_ready) return;  // the book's empty state and its foot read the ledger
        var rw = LedgerLook.ButtonWidth(k, "Show range", 170);
        RangeButton(ui, x1 - rw, bottom - bh, x1, bottom, UiButtonKind.Secondary);
    }

    private float AmountToggle(UiDraw ui, UiKit k, float x0, float x1, float y)
    {
        k.At(x0, y + k.U(14));
        ui.Toggle("Move whole stacks##ledger.amount", ref _wholeStack);
        _ = ui.InfoTip("On: a drag, a transfer button or the left face button moves a whole stack. Off: one item.");
        return Math.Max(ui.LastWidget.MaxY, y + k.U(14)) + k.U(8);
    }

    private void StockInspector(UiDraw ui, UiKit k, UiRect info, NamedStock item)
    {
        float x0 = info.X + k.U(35), x1 = info.X + info.Width - k.U(35);
        var top = LedgerLook.InspectorHead(k, info, Ui.ItemImage(item.Icon), "Stored item", item.Name, item.Look.RarityOf);
        var bottom = k.InspectorFootBottom(info);
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        var (bx0, bx1, y) = LedgerLook.BeginBody(k, "##ledger.stockinfo", x0, x1, top, bottom - bh - k.U(16));
        y = ItemFacts(k, bx0, bx1, y, new(item.Id), item.Icon, item.Name, item.Look, several: item.Single && item.Count > 1);
        y += k.Paragraph(bx0, y, bx1 - bx0, "Kept across your bound chests. Withdraw it to the first backpack slot that fits, or drag it onto one.",
            GameTextStyle.UiBody, 24, UiToken.Sub, lineGap: 1.36f) + k.U(UiKit.SectionGapUnits);
        y = k.Divider(bx0, bx1, y, "In your chests");
        y = k.Pair(bx0, bx1, y, "Total", item.Count.ToString("N0", CultureInfo.CurrentCulture));
        if (_selectedBag is { } slot) y = k.Pair(bx0, bx1, y, "Backpack slot", $"{SlotNumber(slot)} · {BagLabel(slot)}");
        y = AmountToggle(ui, k, bx0, bx1, y);
        if (_selectedBag is { } target && CanWithdrawHere(target, item.Id))
        {
            if (LedgerLook.BodyButton(k, bx0, bx1, y + k.U(6), $"Withdraw into slot {SlotNumber(target)}###ledger.here",
                    UiButtonKind.Secondary, CanMoveItem, out var b))
                Withdraw(item, target);
            y = b + k.U(8);
        }
        y += k.U(10) + k.Paragraph(bx0, y + k.U(10), bx1 - bx0,
            "Shift-drag moves a whole stack, Shift-click moves it to an empty slot, Ctrl-click or Ctrl-drag asks for the amount.",
            GameTextStyle.UiSecondary, 18, UiToken.Muted, lineGap: 1.3f);
        LedgerLook.EndBody(k, bx0, bx1, y);

        var (a0, a1, b0, b1) = LedgerLook.TwoButtons(k, x0, x1, "Withdraw", "Split");
        ui.PlaceNextWidget(a0, bottom - bh, a1, bottom);
        if (ui.ActionButton("Withdraw##ledger.withdraw", UiButtonKind.Primary, new UiWidgetOptions { Disabled = !CanMoveItem })) Withdraw(item);
        _ = ui.InfoTip("Move it to a backpack slot that fits: one item, or a stack with Move whole stacks.");
        ui.PlaceNextWidget(b0, bottom - bh, b1, bottom);
        if (ui.ActionButton("Split##ledger.split.stock", UiButtonKind.Secondary,
                new UiWidgetOptions { Disabled = !CanMoveItem || SplitLimit(item.Count) == 0 }) && _readingNumber is { } reading)
            OpenSplit(new(reading, _wholeStack, item, null));
        _ = ui.InfoTip("Choose how many to withdraw.");
    }

    // A null picture asks UiKit for its emblem; ItemImage(default) is an image of the missing-item placeholder.
    internal static ItemId? BagInspectorFace(BackpackRow slot) => slot.Item.IsNone ? null : slot.Face;

    private void BagInspector(UiDraw ui, UiKit k, UiRect info, BackpackRow slot)
    {
        float x0 = info.X + k.U(35), x1 = info.X + info.Width - k.U(35);
        var empty = slot.Item.IsNone;
        var picture = BagInspectorFace(slot) is { } face ? Ui.ItemImage(face) : null;
        var top = LedgerLook.InspectorHead(k, info, picture, $"Backpack · slot {SlotNumber(slot)}", BagLabel(slot), slot.Look.RarityOf);
        var bottom = k.InspectorFootBottom(info);
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        var (bx0, bx1, y) = LedgerLook.BeginBody(k, "##ledger.baginfo", x0, x1, top, bottom - bh - k.U(16));
        if (!empty) y = ItemFacts(k, bx0, bx1, y, slot.Item, slot.Face, BagLabel(slot), slot.Look, several: false, slot.Equipped);
        y += k.Paragraph(bx0, y, bx1 - bx0, empty
                ? "Drop a stored item here, or pick one in the ledger and withdraw it into this slot."
                : slot.Equipped ? EquippedNote
                : "Deposit it into the bound chests: onto matching stacks first, then into a chest that already holds it.",
            GameTextStyle.UiBody, 24, UiToken.Sub, lineGap: 1.36f) + k.U(UiKit.SectionGapUnits);
        if (!empty)
        {
            y = k.Divider(bx0, bx1, y, "In your backpack");
            y = k.Pair(bx0, bx1, y, "Count", slot.Count.ToString("N0", CultureInfo.CurrentCulture));
            // moving it within the backpack (0.8.2), or why the host cannot
            if (!slot.Equipped)
                y += k.U(6) + k.Paragraph(bx0, y + k.U(6), bx1 - bx0, MovesNote(_backpack?.Moves ?? BackpackMoveState.NeedsKiln) ??
                    BagMovesHelp, GameTextStyle.UiSecondary, 18, UiToken.Muted, lineGap: 1.3f) + k.U(4);
        }
        var stock = _selected;
        bool here = stock is not null && CanWithdrawHere(slot, stock.Id);
        // the stored item a withdrawal here would take, by name in a pair (cut to fit), so the buttons keep short words
        if (stock is not null && (empty || here)) y = k.Pair(bx0, bx1, y, "Picked in the ledger", stock.Name);
        y = AmountToggle(ui, k, bx0, bx1, y);
        if (!empty && here)
        {
            if (LedgerLook.BodyButton(k, bx0, bx1, y + k.U(6), "Withdraw into this slot###ledger.here", UiButtonKind.Secondary, CanMoveItem, out var b))
                Withdraw(stock!, slot);
            _ = ui.InfoTip("Add the picked stored item to this stack.");
            y = b + k.U(8);
        }
        LedgerLook.EndBody(k, bx0, bx1, y);

        if (empty)
        {
            const string label = "Withdraw here###ledger.here.foot";
            var w = Math.Min(LedgerLook.ButtonWidth(k, label, 170), x1 - x0);
            ui.PlaceNextWidget(x1 - w, bottom - bh, x1, bottom);
            if (ui.ActionButton(label, UiButtonKind.Primary, new UiWidgetOptions { Disabled = !CanMoveItem || !here }) && stock is not null)
                Withdraw(stock, slot);
            _ = ui.InfoTip(stock is null ? "Pick a stored item first." : "Move the picked stored item into this slot.");
            return;
        }
        var (a0, a1, b0, b1) = LedgerLook.TwoButtons(k, x0, x1, "Deposit", "Split");
        ui.PlaceNextWidget(a0, bottom - bh, a1, bottom);
        if (ui.ActionButton("Deposit##ledger.deposit", UiButtonKind.Primary, new UiWidgetOptions { Disabled = !CanMoveItem || !CanDeposit(slot) }))
            Deposit(slot);
        _ = ui.InfoTip("Move it into a bound chest: one item, or the stack with Move whole stacks.");
        ui.PlaceNextWidget(b0, bottom - bh, b1, bottom);
        if (ui.ActionButton("Split##ledger.split.bag", UiButtonKind.Secondary,
                new UiWidgetOptions { Disabled = !CanMoveItem || !CanDeposit(slot) || SplitLimit(slot.Count) == 0 }) && _readingNumber is { } reading)
            OpenSplit(new(reading, _wholeStack, null, slot));
        _ = ui.InfoTip("Choose how many to deposit.");
    }
}
