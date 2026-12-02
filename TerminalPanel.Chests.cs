using System.Globalization;
using Kiln;

namespace KilnStorageTerminal;

// The Chests tab: the ledger's network as Kiln's list rows (the ledger's own row first, then each bound chest with its
// state in words), its inspector (the network: chests, reach, relays, the range guides, the motes, Ledger Pages, Unbind
// all; a chest: its state, Quick stack, Take all, Unbind), and Find chests' list of unbound chests in reach.
internal sealed partial class TerminalPanel
{
    private readonly UiScrollList _chestRows = new() { Selected = 0 };
    // The rows before the chests: the ledger's network, then its range (reach, relays, the range guides, the motes).
    private const int OwnRows = 2;
    internal static readonly Guid RangeRow = new("f1a3e000-0000-4000-8000-00000000a11e");
    // The picked row: a binding's id (none: the ledger's own row; RangeRow: the range row), or a nearby chest (none: the
    // overview row).
    private Guid _chosenChest;
    private EntityId _chosenNearby;
    private string _chestFilter = "";
    private bool _focusChestRow = true;
    private bool _focusConfirm;
    // The ledger's own picture for its rows: looked up once (ModIcons.Of reads the mod's folder), its image asked for each frame.
    private ModIcon? _ledgerIcon;

    private UiImage? LedgerIcon() => ModIcons.Image(_ledgerIcon ??= ModIcons.Of(LedgerLook.ModId));

    private void ResetChests()
    {
        _chosenChest = Guid.Empty;
        _chosenNearby = default;
        _chestRows.Selected = 0;
        _chestRows.ScrollToTop();
        _focusChestRow = true;
        _focusConfirm = false;
    }

    /// <summary>The bound chests whose names match the search (all of them for none).</summary>
    internal static BindingRow[] ChestRows(BindingRow[] all, string filter)
    {
        var term = filter.Trim();
        return term.Length == 0 ? all : Array.FindAll(all, row => row.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase));
    }

    internal static NearbyRow[] NearbyRows(NearbyRow[] all, string filter)
    {
        var term = filter.Trim();
        return term.Length == 0 ? all : Array.FindAll(all, row => row.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>A bound chest's state in words and its tone: the words always come with the colour.</summary>
    internal static (string Words, UiTone Tone) ChestState(BindingRow chest) =>
        chest.Missing ? ("Missing", UiTone.Bad) : chest.Present ? ("In reach", UiTone.Ok) : ("Out of reach", UiTone.Warn);

    private static string Metres(ushort tenths) => (tenths / 10.0).ToString("0.#", CultureInfo.CurrentCulture) + " m";

    // ---- the book ----

    private void DrawChestsBook(UiDraw ui, UiKit k, UiRect book, UiRect search, UiRect list, UiRect foot)
    {
        _mouseDrag.Cancel();
        if (_showNearby)
        {
            DrawNearbyBook(ui, k, book, search, list, foot);
            return;
        }
        int present = _bindings.Count(row => row.Present), missing = _bindings.Count(row => row.Missing);
        if (missing > 0) k.BookHead(book, "Bound chests", $"{missing:N0} missing", UiTone.Bad);
        else k.BookHead(book, "Bound chests", _bindings.Length == 0 ? "None yet" : $"{present:N0} of {_bindings.Length:N0} in reach");
        ChestSearch(ui, k, search);
        var rows = ChestRows(_bindings, _chestFilter);

        // the picked row from the binding it shows (rows move when a reading changes them)
        int picked = _chosenChest == Guid.Empty ? 0 : _chosenChest == RangeRow ? 1
            : Array.FindIndex(rows, row => row.Id == _chosenChest) is var at and >= 0 ? at + OwnRows : 0;
        if (picked == 0) _chosenChest = Guid.Empty;
        _chestRows.Selected = picked;
        k.At(list.X, list.Y);
        if (ui.BeginChild("##ledger.chests", list.Width, list.Height, UiChildFlags.NavFlattened,
                UiWindowFlags.NoBackground | UiWindowFlags.NoScrollbar | UiWindowFlags.NoScrollWithMouse) &&
            _chestRows.Begin(ui, "ledger.chests", rows.Length + OwnRows, k.Tokens.Metric(UiMetric.LibraryRow)))
        {
            foreach (var i in _chestRows.Visible)
            {
                if (_focusChestRow && i == _chestRows.Selected && HasTopScreen())
                {
                    ui.FocusKeyboardHere();
                    _focusChestRow = false;
                }
                var row = i == 0 ? LedgerRow() : i == 1 ? RangeRowContent() : ChestRow(rows[i - OwnRows]);
                if (ui.ListRow("##ledger.chest" + i, row, new UiWidgetOptions { Selected = i == _chestRows.Selected })) _chestRows.Selected = i;
            }
            _chestRows.End();
        }
        ui.EndChild();
        var sel = _chestRows.Selected;
        var chosen = sel == 1 ? RangeRow : sel < OwnRows || sel - OwnRows >= rows.Length ? Guid.Empty : rows[sel - OwnRows].Id;
        if (chosen != _chosenChest)
        {
            _chosenChest = chosen;
            _confirm = null;
        }

        var mid = k.BookFoot(foot, $"{Plural(_bindings.Length, "binding", "bindings")} of {_limit:N0}");
        RefreshButton(k, foot, mid);
    }

    private bool FindChestsReady => _canBind && _pending is null && !_stale && _bindings.Length < _limit;

    private UiRowContent RangeRowContent() => new()
    {
        Title = "Ledger range", Subtitle = $"{_reach} m chest reach · {Plural(_relays, "relay", "relays")} · guides {RangeGuides().Words.ToLower(CultureInfo.CurrentCulture)}",
        Icon = UiGameLook.ArtAt(LedgerLook.ReachIcon)?.Image, Chevron = true
    };

    private UiRowContent LedgerRow()
    {
        var line = $"{_bindings.Count(row => row.Present):N0} of {Plural(_bindings.Length, "chest", "chests")} in reach";
        if (_canBind) line += " · " + Plural(BindablePages, "Ledger Page", "Ledger Pages");
        return new UiRowContent
        {
            Title = "Flamebound Ledger", Subtitle = line, Icon = LedgerIcon(), Chevron = true
        };
    }

    private static UiRowContent ChestRow(BindingRow chest)
    {
        var (words, tone) = ChestState(chest);
        return new UiRowContent
        {
            Title = chest.Name,
            Subtitle = chest.Missing ? "Picked up or destroyed" : chest.Paid ? "One Ledger Page" : "Bound before Ledger Pages",
            Badge = words, Tone = tone, Icon = UiGameLook.ArtAt(LedgerLook.ChestIcon)?.Image
        };
    }

    private void ChestSearch(UiDraw ui, UiKit k, UiRect s)
    {
        ui.PlaceNextWidget(s.X, s.Y, s.X + s.Width, s.Y + s.Height);
        if (ui.SearchField("##ledger.chests.search", ref _chestFilter, "Search chests by name", new UiWidgetOptions { NoFindKeys = true }))
            _chestRows.ScrollToTop();
    }

    private void DrawNearbyBook(UiDraw ui, UiKit k, UiRect book, UiRect search, UiRect list, UiRect foot)
    {
        k.BookHead(book, "Chests in reach", _nearby.Length == 0 ? "None found" : $"{_nearby.Length:N0} found");
        ChestSearch(ui, k, search);
        var rows = NearbyRows(_nearby, _chestFilter);
        int picked = _chosenNearby.IsNone ? 0 : Array.FindIndex(rows, row => row.Entity == _chosenNearby) + 1;
        if (picked == 0) _chosenNearby = default;
        _chestRows.Selected = picked;
        k.At(list.X, list.Y);
        if (ui.BeginChild("##ledger.nearby", list.Width, list.Height, UiChildFlags.NavFlattened,
                UiWindowFlags.NoBackground | UiWindowFlags.NoScrollbar | UiWindowFlags.NoScrollWithMouse))
        {
            if (_nearby.Length == 0)
            {
                if (k.EmptyState(list, "No unbound chests in reach.", "Connect a Flame Relay to carry the ledger’s reach further.",
                        "Scan again##ledger.rescan.empty", new UiWidgetOptions { Disabled = _pending is not null || !_canBind }))
                    Send(LedgerAction.ScanNearby);
            }
            else if (_chestRows.Begin(ui, "ledger.nearby", rows.Length + 1, k.Tokens.Metric(UiMetric.LibraryRow)))
            {
                foreach (var i in _chestRows.Visible)
                {
                    if (_focusChestRow && i == _chestRows.Selected && HasTopScreen())
                    {
                        ui.FocusKeyboardHere();
                        _focusChestRow = false;
                    }
                    var row = i == 0
                        ? new UiRowContent
                        {
                            Title = "All chests in reach", Subtitle = BindAllLine(), Icon = LedgerIcon(), Chevron = true
                        }
                        : new UiRowContent
                        {
                            Title = rows[i - 1].Name, Subtitle = $"{Metres(rows[i - 1].Distance)} from the ledger",
                            Icon = UiGameLook.ArtAt(LedgerLook.ChestIcon)?.Image, Chevron = true
                        };
                    if (ui.ListRow("##ledger.nearby" + i, row, new UiWidgetOptions { Selected = i == _chestRows.Selected })) _chestRows.Selected = i;
                }
                _chestRows.End();
            }
        }
        ui.EndChild();
        _chosenNearby = _chestRows.Selected <= 0 || _chestRows.Selected > rows.Length ? default : rows[_chestRows.Selected - 1].Entity;

        var mid = k.BookFoot(foot, Plural(BindablePages, "Ledger Page to bind with", "Ledger Pages to bind with"));
        if (LedgerLook.FootButton(k, foot.X + foot.Width, mid, "Back##ledger.nearby.back", _pending is null, out var left)) CloseNearby();
        if (LedgerLook.FootButton(k, left - k.U(12), mid, "Scan again##ledger.rescan", _pending is null && _canBind, out _))
            Send(LedgerAction.ScanNearby);
    }

    private string BindAllLine()
    {
        int able = Math.Min(BindablePages, _nearby.Length);
        return able >= _nearby.Length ? $"Bind all {_nearby.Length:N0}, one Ledger Page each"
            : able == 0 ? "No Ledger Pages to bind with" : $"Bind {able:N0} of {_nearby.Length:N0} with your Ledger Pages";
    }

    // ---- the inspector ----

    private void ChestsInspector(UiDraw ui, UiKit k, UiRect info)
    {
        if (_chosenChest == RangeRow)
        {
            RangeInspector(ui, k, info);
            return;
        }
        var chest = _chosenChest == Guid.Empty ? (BindingRow?)null : Array.Find(_bindings, row => row.Id == _chosenChest);
        if (chest is { Id: var id } found && id != Guid.Empty) BoundChestInspector(ui, k, info, found);
        else NetworkInspector(ui, k, info);
    }

    // The ledger's network: its chests, Ledger Pages and Unbind all (its reach has the next row).
    private void NetworkInspector(UiDraw ui, UiKit k, UiRect info)
    {
        float x0 = info.X + k.U(35), x1 = info.X + info.Width - k.U(35);
        int present = _bindings.Count(row => row.Present), missing = _bindings.Count(row => row.Missing);
        var heading = _bindings.Length == 0 ? "No chests bound" : $"{present:N0} of {Plural(_bindings.Length, "chest", "chests")} in reach";
        var top = LedgerLook.InspectorHead(k, info, LedgerLook.Picture.Ledger, "Ledger network", heading);
        var bottom = k.InspectorFootBottom(info);
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        var idle = _pending is null;
        var (bx0, bx1, y) = LedgerLook.BeginBody(k, "##ledger.network", x0, x1, top, bottom - bh - k.U(16));
        y += k.Paragraph(bx0, y, bx1 - bx0, _bindings.Length == 0
                ? $"The Flame reads chests within {_reach} m of this ledger or of a connected Flame Relay. Find the chests in reach to bind them."
                : "A Flame Relay carries the ledger’s reach to the chests around it. A chest out of reach keeps its binding.",
            GameTextStyle.UiBody, 24, UiToken.Sub, lineGap: 1.36f) + k.U(UiKit.SectionGapUnits);

        y = k.Divider(bx0, bx1, y, "Chests", $"limit {_limit:N0}");
        y = k.Pair(bx0, bx1, y, "Bound", $"{_bindings.Length:N0} of {_limit:N0}");
        y = k.Pair(bx0, bx1, y, "In reach", present.ToString("N0", CultureInfo.CurrentCulture), present > 0 ? UiToken.Ok : UiToken.Ink);
        if (missing > 0) y = k.Pair(bx0, bx1, y, "Missing", missing.ToString("N0", CultureInfo.CurrentCulture), UiToken.Bad);
        if (_bindings.Length > present + missing) y = k.Pair(bx0, bx1, y, "Out of reach", (_bindings.Length - present - missing).ToString("N0", CultureInfo.CurrentCulture), UiToken.Warn);

        if (_canBind)
        {
            y = k.Divider(bx0, bx1, y + k.U(6), "Ledger Pages");
            y = k.Pair(bx0, bx1, y, "In your backpack", _pages.Carried.ToString("N0", CultureInfo.CurrentCulture));
            if (_pages.Spare > 0) y = k.Pair(bx0, bx1, y, "Spare in the ledger", _pages.Spare.ToString("N0", CultureInfo.CurrentCulture));
            y += k.U(10) + k.Paragraph(bx0, y + k.U(10), bx1 - bx0,
                "Binding a chest uses one Ledger Page; unbinding returns it. Craft pages from Paper and Wax at the Alchemist.",
                GameTextStyle.UiSecondary, 18, UiToken.Muted, lineGap: 1.3f);
            if (_pages.Spare > 0 || _pages.Stored > 0)
            {
                if (LedgerLook.BodyButton(k, bx0, bx1, y + k.U(14), "Take back##ledger.takeback", UiButtonKind.Secondary, idle && !_stale, out var b))
                    Send(LedgerAction.TakeBack);
                _ = ui.InfoTip("Return spare Ledger Pages and anything else kept in the ledger to your backpack. Pages for bound chests stay.");
                y = b;
            }
            if (_bindings.Length > 0) y = DrawUnbindAll(ui, k, bx0, bx1, y + k.U(10), idle && !_stale);
        }
        LedgerLook.EndBody(k, bx0, bx1, y + k.U(6));

        // the foot: Find chests (gold) for a player who may bind
        if (!_canBind) return;
        var w = LedgerLook.ButtonWidth(k, "Find chests", 170);
        ui.PlaceNextWidget(x1 - w, bottom - bh, x1, bottom);
        if (ui.ActionButton("Find chests##ledger.find", UiButtonKind.Primary, new UiWidgetOptions { Disabled = !FindChestsReady }))
            Send(LedgerAction.ScanNearby);
        _ = ui.InfoTip(_bindings.Length >= _limit ? "This ledger has reached its binding limit."
            : "List the unbound chests in reach, to bind them.");
    }

    // Two presses: the first arms it, showing what it does and a draining bar; a second within the window sends it.
    private float DrawUnbindAll(UiDraw ui, UiKit k, float x0, float x1, float y, bool actionable)
    {
        long now = Environment.TickCount64;
        bool armed = _confirm is { Action: LedgerAction.UnbindAll } && now - _confirmAt < UnbindAllWindowMs;
        if (!armed)
        {
            if (_confirm is { Action: LedgerAction.UnbindAll }) _confirm = null;
            if (LedgerLook.BodyButton(k, x0, x1, y, "Unbind all###ledger.unbindall", UiButtonKind.DestructivePlain, actionable, out var b))
            {
                _confirm = (Guid.Empty, LedgerAction.UnbindAll);
                _confirmAt = now;
            }
            _ = ui.InfoTip("Remove every binding of this ledger and get their Ledger Pages back. It asks once more first.");
            return b;
        }

        int chests = _bindings.Length, pages = _bindings.Count(row => row.Paid);
        y += k.Paragraph(x0, y, x1 - x0, UnbindAllQuestion(chests, pages), GameTextStyle.UiBody, 21, UiToken.Warn) + k.U(12);
        bool ready = actionable && now - _confirmAt >= UnbindAllArmMs;
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        string confirm = $"Unbind all {chests:N0}###ledger.unbindall";
        var (a0, a1, b0, b1) = LedgerLook.TwoButtons(k, x0, x1, confirm, "Cancel");
        ui.PlaceNextWidget(a0, y, a1, y + bh);
        bool confirmed = ui.ActionButton(confirm, UiButtonKind.Destructive, new UiWidgetOptions { Disabled = !ready });
        var button = ui.LastWidget;
        // The bar drains over the window; it fills in while the second press is not taken yet.
        float share = ready ? 1 - (now - _confirmAt) / (float)UnbindAllWindowMs : (now - _confirmAt) / (float)UnbindAllArmMs;
        float bar = Math.Max(2, k.U(3));
        k.Rect(button.MinX, button.MaxY - bar, button.MinX + (button.MaxX - button.MinX) * Math.Clamp(share, 0, 1), button.MaxY,
            k.TokenColor(ready ? UiToken.Warn : UiToken.Trim));
        if (confirmed && ready) Send(LedgerAction.UnbindAll);
        ui.PlaceNextWidget(b0, y, b1, y + bh);
        if (ui.ActionButton("Cancel##ledger.unbindall.cancel", UiButtonKind.Secondary)) _confirm = null;
        return y + bh;
    }

    internal static string UnbindAllQuestion(int chests, int pages) =>
        (chests == 1 ? "Unbind the one bound chest?" : $"Unbind all {chests:N0} chests?") + pages switch
        {
            0 => " They were bound before Ledger Pages, so no page returns.",
            1 => " Its Ledger Page returns to your backpack.",
            _ => $" Their {pages:N0} Ledger Pages return to your backpack."
        };

    private int BindablePages => _pages.Carried + _pages.Spare;

    private void BoundChestInspector(UiDraw ui, UiKit k, UiRect info, BindingRow chest)
    {
        float x0 = info.X + k.U(35), x1 = info.X + info.Width - k.U(35);
        var top = k.InspectorTop(info, LedgerLook.ChestIcon, "Bound chest", chest.Name);
        var bottom = k.InspectorFootBottom(info);
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        bool actionable = _pending is null && !_stale;
        var asking = _confirm is { } c && c.Chest == chest.Id ? c.Action : (LedgerAction?)null;
        var (words, tone) = ChestState(chest);
        var (bx0, bx1, y) = LedgerLook.BeginBody(k, "##ledger.chest", x0, x1, top, bottom - bh - k.U(16));
        y += k.Paragraph(bx0, y, bx1 - bx0, chest.Missing
                ? "It was picked up or destroyed. Unbind it to get its Ledger Page back."
                : chest.Present ? "In reach: its items are part of the ledger’s stock."
                : "Out of the ledger’s reach. Reconnect a Flame Relay path to read it again, or unbind it.",
            GameTextStyle.UiBody, 24, UiToken.Sub, lineGap: 1.36f) + k.U(UiKit.SectionGapUnits);
        y = k.Divider(bx0, bx1, y, "Binding");
        y = k.Pair(bx0, bx1, y, "State", words, tone switch { UiTone.Ok => UiToken.Ok, UiTone.Warn => UiToken.Warn, _ => UiToken.Bad });
        y = k.Pair(bx0, bx1, y, "Ledger Page", chest.Paid ? "Kept in the ledger" : "Bound before Ledger Pages");
        if (asking is { } action)
        {
            bool taking = action == LedgerAction.TakeChest;
            y += k.U(14) + k.Paragraph(bx0, y + k.U(14), bx1 - bx0, taking ? "Move all items that fit into your backpack?"
                    : chest.Paid ? "Remove this binding and return its Ledger Page to your backpack?"
                    : "Remove this binding? It was free, so no page returns.",
                GameTextStyle.UiBody, 21, UiToken.Warn);
        }
        else if (_canBind)
        {
            if (LedgerLook.BodyButton(k, bx0, bx1, y + k.U(16), "Unbind##ledger.unbind", UiButtonKind.DestructivePlain, actionable, out var b))
            {
                _confirm = (chest.Id, LedgerAction.Unbind);
                _focusConfirm = true;
            }
            _ = ui.InfoTip(chest.Paid ? "Remove the binding. Its Ledger Page returns to your backpack." : "Remove the binding.");
            y = b;
        }
        LedgerLook.EndBody(k, bx0, bx1, y + k.U(6));

        if (asking is { } asked)
        {
            bool taking = asked == LedgerAction.TakeChest;
            string yes = taking ? "Take all items" : "Unbind chest";
            var (a0, a1, b0, b1) = LedgerLook.TwoButtons(k, x0, x1, yes, "Cancel");
            ui.PlaceNextWidget(a0, bottom - bh, a1, bottom);
            if (ui.ActionButton(yes + "##ledger.confirm", taking ? UiButtonKind.Primary : UiButtonKind.Destructive,
                    new UiWidgetOptions { Disabled = !actionable }))
                Send(asked, binding: chest.Id);
            // the safe choice takes the focus when the question appears
            if (_focusConfirm && HasTopScreen())
            {
                ui.FocusKeyboardHere();
                _focusConfirm = false;
            }
            ui.PlaceNextWidget(b0, bottom - bh, b1, bottom);
            if (ui.ActionButton("Cancel##ledger.confirm.cancel", UiButtonKind.Secondary)) _confirm = null;
            return;
        }
        if (!chest.Present) return;
        var (q0, q1, t0, t1) = LedgerLook.TwoButtons(k, x0, x1, "Quick stack", "Take all");
        ui.PlaceNextWidget(q0, bottom - bh, q1, bottom);
        if (ui.ActionButton("Quick stack##ledger.quickstack", UiButtonKind.Primary, new UiWidgetOptions { Disabled = !actionable }))
            Send(LedgerAction.QuickStack, binding: chest.Id);
        _ = ui.InfoTip("Deposit the backpack items that can stack with items in this chest.");
        ui.PlaceNextWidget(t0, bottom - bh, t1, bottom);
        if (ui.ActionButton("Take all##ledger.takeall", UiButtonKind.Secondary, new UiWidgetOptions { Disabled = !actionable }))
        {
            _confirm = (chest.Id, LedgerAction.TakeChest);
            _focusConfirm = true;
        }
        _ = ui.InfoTip("Move everything that fits from this chest to your backpack. It asks first.");
    }

    // Find chests: the overview row (Bind all) or one unbound chest (Bind chest).
    private void NearbyInspector(UiDraw ui, UiKit k, UiRect info)
    {
        float x0 = info.X + k.U(35), x1 = info.X + info.Width - k.U(35);
        var bottom = k.InspectorFootBottom(info);
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        bool idle = _pending is null;
        int pages = BindablePages;
        var candidate = _chosenNearby.IsNone ? (NearbyRow?)null : Array.Find(_nearby, row => row.Entity == _chosenNearby);
        var pageLine = pages > 0
            ? $"Each binding uses one Ledger Page. You have {pages:N0} to bind with."
            : "Each binding uses one Ledger Page. Craft pages from Paper and Wax at the Alchemist.";
        if (candidate is { Entity.IsNone: false } chest)
        {
            var top = k.InspectorTop(info, LedgerLook.ChestIcon, "Unbound chest", chest.Name);
            var (bx0, bx1, y) = LedgerLook.BeginBody(k, "##ledger.candidate", x0, x1, top, bottom - bh - k.U(16));
            y += k.Paragraph(bx0, y, bx1 - bx0, pageLine, GameTextStyle.UiBody, 24, pages > 0 ? UiToken.Sub : UiToken.Warn, lineGap: 1.36f)
                + k.U(UiKit.SectionGapUnits);
            y = k.Divider(bx0, bx1, y, "Where");
            y = k.Pair(bx0, bx1, y, "From the ledger", Metres(chest.Distance));
            y = k.Pair(bx0, bx1, y, "Chest reach", $"{_reach} m");
            LedgerLook.EndBody(k, bx0, bx1, y + k.U(6));
            var (a0, a1, b0, b1) = LedgerLook.TwoButtons(k, x0, x1, "Bind chest", "Back");
            ui.PlaceNextWidget(a0, bottom - bh, a1, bottom);
            if (ui.ActionButton("Bind chest##ledger.bind", UiButtonKind.Primary,
                    new UiWidgetOptions { Disabled = !(idle && _canBind && pages > 0) }))
                Send(LedgerAction.BindNearby, chest.Entity);
            ui.PlaceNextWidget(b0, bottom - bh, b1, bottom);
            if (ui.ActionButton("Back##ledger.nearby.back.info", UiButtonKind.Secondary)) CloseNearby();
            return;
        }

        var head = LedgerLook.InspectorHead(k, info, LedgerLook.Picture.Ledger, "Chests in reach",
            _nearby.Length == 0 ? "None unbound" : Plural(_nearby.Length, "unbound chest", "unbound chests"));
        var (ox0, ox1, oy) = LedgerLook.BeginBody(k, "##ledger.nearby.info", x0, x1, head, bottom - bh - k.U(16));
        oy += k.Paragraph(ox0, oy, ox1 - ox0, pageLine, GameTextStyle.UiBody, 24, pages > 0 ? UiToken.Sub : UiToken.Warn, lineGap: 1.36f);
        int able = Math.Min(pages, _nearby.Length);
        if (_nearby.Length > 1 && able < _nearby.Length)
            oy += k.U(12) + k.Paragraph(ox0, oy + k.U(12), ox1 - ox0, "Chests are bound in the order listed while your Ledger Pages last.",
                GameTextStyle.UiSecondary, 18, UiToken.Muted);
        LedgerLook.EndBody(k, ox0, ox1, oy + k.U(6));
        if (_nearby.Length > 1)
        {
            var label = able >= _nearby.Length ? $"Bind all {_nearby.Length:N0}" : $"Bind {able:N0} of {_nearby.Length:N0}";
            var (a0, a1, b0, b1) = LedgerLook.TwoButtons(k, x0, x1, label, "Back");
            ui.PlaceNextWidget(a0, bottom - bh, a1, bottom);
            if (ui.ActionButton(label + "###ledger.bindall", UiButtonKind.Primary, new UiWidgetOptions { Disabled = !(idle && _canBind && able > 0) }))
                Send(LedgerAction.BindAllNearby);
            _ = ui.InfoTip("Bind every chest found in reach (a search leaves none out), one Ledger Page each.");
            ui.PlaceNextWidget(b0, bottom - bh, b1, bottom);
        }
        else
        {
            var w = LedgerLook.ButtonWidth(k, "Back", 170);
            ui.PlaceNextWidget(x1 - w, bottom - bh, x1, bottom);
        }
        if (ui.ActionButton("Back##ledger.nearby.back.overview", UiButtonKind.Secondary)) CloseNearby();
    }
}
