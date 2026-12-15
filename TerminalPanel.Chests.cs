using System.Globalization;
using Kiln;

namespace KilnStorageTerminal;

// The Chests tab: the ledger's network as Kiln's list rows (the ledger's own row first, then each bound chest with its
// state in words), its inspector (the network: chests, reach, relays, the range guides, the motes, Ledger Pages, Unbind
// all; a chest: its stacks with a take per stack (0.8.1), its state, its nickname, Quick stack, Take all, Unbind), and Find
// chests' list of unbound chests in reach.
internal sealed partial class TerminalPanel
{
    private readonly UiScrollList _chestRows = new() { Selected = 0 };
    // A picked chest's stacks (0.8.1) and when to read them (ChestViewState): dropped whenever the pick or the tab changes.
    private readonly ChestViewState _chestView = new();
    // The host answers one reading per 350 ms; a chest's own reading waits longer than that after the last one, and for
    // the pick to settle (the d-pad passes rows on its way).
    internal const long ChestReadGapMs = 450, ChestReadSettleMs = 200;
    // Rename (0.8.1): the bound chest whose ledger nickname is being edited (none: no edit), the text box's text, and when
    // the text box last took Esc / B (that press is not a second Back).
    private Guid _renaming;
    private string _nickname = "";
    private bool _focusRename;
    private long _renameCancelledAt = long.MinValue / 2;
    private const long RenameCancelGraceMs = 300;
    // The rows before the chests: the ledger's network, its range, and its cross-base links.
    private const int OwnRows = 3;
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

    /// <summary>The bound chests whose own name, ledger nickname, or remote base name matches the search (all of them for none).</summary>
    internal static BindingRow[] ChestRows(BindingRow[] all, string filter)
    {
        var term = filter.Trim();
        return term.Length == 0 ? all : Array.FindAll(all, row =>
            (row.Name ?? "").Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
            (row.Nickname ?? "").Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
            (row.BaseName ?? "").Contains(term, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>A bound chest's second line in the list: its binding, after the chest's own name when it has a nickname,
    /// plus its remote base name for cross-base bindings.</summary>
    internal static string ChestSubtitle(BindingRow chest)
    {
        var line = chest.Access switch
        {
            BindingAccess.Missing => chest.CrossBase ? "Not loaded or removed" : "Picked up or destroyed",
            BindingAccess.NoAccess => "Base access required",
            BindingAccess.BaseMissing => "Flame Altar base missing",
            _ => chest.Paid ? "One Ledger Page" : "Bound before Ledger Pages"
        };
        if (chest.Nicknamed && !string.IsNullOrEmpty(chest.Name)) line = $"{chest.Name} · {line}";
        return chest.CrossBase ? $"{chest.BaseName} · {line}" : line;
    }

    /// <summary>One stack of a picked chest as its view shows it: its name and count, made with the reading (off the draw
    /// lock), not in every frame.</summary>
    internal sealed record ChestCell(ChestSlotRow Row, string Name)
    {
        internal string CountText { get; } = Row.Count.ToString("N0", CultureInfo.CurrentCulture);
        internal string Tip => $"{Name} · {CountText}";
    }

    /// <summary>A picked chest's stacks (0.8.1), from the reading <paramref name="Reading"/>: one cell per slot of the chest in
    /// its order (null: empty; none at all when they did not fit the host's message size, <paramref name="TooLarge"/>).</summary>
    internal sealed record ChestContents(Guid Binding, uint Reading, int Slots, ChestCell?[] Cells, int Filled, bool TooLarge)
    {
        internal static ChestContents Of(ChestView view, uint reading, Func<ItemId, string>? name = null)
        {
            var cells = new ChestCell?[view.TooLarge ? 0 : view.Slots];
            foreach (var row in view.Rows)
                if (row.Position < cells.Length) cells[row.Position] = new(row, (name ?? ItemName)(row.Face));
            return new(view.Binding, reading, view.Slots, cells, view.Rows.Length, view.TooLarge);
        }
    }

    /// <summary>Whether the Chests tab should read the picked chest's stacks now: a chest in reach is picked
    /// (<paramref name="chosen"/>), the last reading carried no stacks for it (<paramref name="shown"/>) and did not ask for
    /// them (<paramref name="asked"/>: a reading that came back without them is not repeated), the ledger is idle, the host's
    /// reading limit has passed since the last reading and the pick has settled.</summary>
    internal static bool ChestReadDue(Guid chosen, Guid shown, Guid asked, bool idle, long now, long lastRead, long chosenAt) =>
        chosen != Guid.Empty && shown != chosen && asked != chosen && idle &&
        now - lastRead >= ChestReadGapMs && now - chosenAt >= ChestReadSettleMs;

    /// <summary>The bound chest whose stacks a reading asks for: the one picked on the Chests tab, while it is in reach.</summary>
    private Guid ViewedChest() =>
        _tab == ChestsTab && !_showNearby && !_showLinkTargets && _chosenChest != Guid.Empty &&
        _chosenChest != RangeRow && _chosenChest != CrossBaseRow &&
        Array.Exists(_bindings, row => row.Id == _chosenChest && row.Present) ? _chosenChest : Guid.Empty;

    /// <summary>The picked chest's stacks, when the last reading carried them for it and the Chests tab shows it.</summary>
    private ChestContents? ShownChest() => _tab == ChestsTab && !_showNearby && !_showLinkTargets ? _chestView.For(_chosenChest) : null;

    private void AutoReadChest()
    {
        if (_chestView.Due(ViewedChest(),
                _ready && _pending is null && !_stale && _confirm is null && _splitScreen?.IsOpen != true && HasTopScreen(),
                Environment.TickCount64))
            Send(LedgerAction.Read);
    }

    private void Choose(Guid chest)
    {
        _chosenChest = chest;
        _confirm = null;
        // a chest picked again is read again before its stacks show (another player may have changed it meanwhile)
        _chestView.PickChanged(Environment.TickCount64);
        if (_renaming != chest) StopRename();
    }

    // A take from a picked chest's stack: the reading it shows is the current one and nothing else is on its way.
    private bool CanTakeFromChest(ChestContents view) =>
        _ready && !_stale && _pending is null && view.Reading == _readingNumber && BagMatchesReading &&
        _backpack!.TransfersAvailable && _splitScreen?.IsOpen != true;

    private void TakeFromChest(ChestContents view, ChestCell cell, bool stack)
    {
        if (!CanTakeFromChest(view)) return;
        UiGameLook.PlaySound(UiSound.Click);
        SendItem(new(++_number, LedgerItemAction.TakeFromChest, _ledger, cell.Row.Item, stack ? 0 : 1,
            SeenCount: cell.Row.Count, Binding: view.Binding, ChestSlot: cell.Row.Slot));
    }

    private void StartRename(BindingRow chest)
    {
        _renaming = chest.Id;
        _nickname = chest.Nickname ?? "";
        _focusRename = true;
        _confirm = null;
    }

    private void StopRename()
    {
        _renaming = Guid.Empty;
        _nickname = "";
        _focusRename = false;
    }

    private void SaveRename(BindingRow chest)
    {
        if (LedgerNames.Nickname(_nickname) is not { } nickname)
        {
            SetMessage("That name can’t be kept: it is too long or holds a control character.", warning: true);
            return;
        }
        if (nickname == (chest.Nickname ?? ""))
        {
            StopRename();
            return;
        }
        Send(LedgerAction.Rename, binding: chest.Id, nickname: nickname);
    }

    internal static NearbyRow[] NearbyRows(NearbyRow[] all, string filter)
    {
        var term = filter.Trim();
        return term.Length == 0 ? all : Array.FindAll(all, row =>
            row.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
            (row.BaseName ?? "").Contains(term, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>A bound chest's state in words and its tone: the words always come with the colour.</summary>
    internal static (string Words, UiTone Tone) ChestState(BindingRow chest) => ChestStateFor(chest.Access);

    private static (string Words, UiTone Tone) ChestStateFor(BindingAccess state) => state switch
    {
        BindingAccess.InReach => ("In reach", UiTone.Ok),
        BindingAccess.OutOfReach => ("Out of reach", UiTone.Warn),
        BindingAccess.NoAccess => ("No access", UiTone.Warn),
        BindingAccess.BaseMissing => ("Base missing", UiTone.Bad),
        BindingAccess.Missing => ("Missing", UiTone.Bad),
        _ => ("Out of reach", UiTone.Warn)
    };

    private static string Metres(ushort tenths) => (tenths / 10.0).ToString("0.#", CultureInfo.CurrentCulture) + " m";

    // ---- the book ----

    private void DrawChestsBook(UiDraw ui, UiKit k, UiRect book, UiRect search, UiRect list, UiRect foot)
    {
        _mouseDrag.Cancel();
        if (_showLinkTargets)
        {
            DrawLinkTargetsBook(ui, k, book, search, list, foot);
            return;
        }
        if (_showNearby)
        {
            DrawNearbyBook(ui, k, book, search, list, foot);
            return;
        }
        int present = _bindings.Count(row => row.Present), missing = _bindings.Count(row => row.Missing);
        if (BindingsOmitted) k.BookHead(book, "Bound chests", "Reading too large", UiTone.Warn);
        else if (missing > 0) k.BookHead(book, "Bound chests", $"{missing:N0} missing", UiTone.Bad);
        else k.BookHead(book, "Bound chests", _bindings.Length == 0 ? "None yet" : $"{present:N0} of {_bindings.Length:N0} in reach");
        ChestSearch(ui, k, search);
        var rows = ChestRows(_bindings, _chestFilter);

        // the picked row from the binding it shows (rows move when a reading changes them)
        int picked = _chosenChest == Guid.Empty ? 0 : _chosenChest == RangeRow ? 1 : _chosenChest == CrossBaseRow ? 2
            : Array.FindIndex(rows, row => row.Id == _chosenChest) is var at and >= 0 ? at + OwnRows : 0;
        if (picked == 0 && _chosenChest != Guid.Empty) Choose(Guid.Empty);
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
                var row = i == 0 ? LedgerRow() : i == 1 ? RangeRowContent() : i == 2 ? CrossBaseRowContent() : ChestRow(rows[i - OwnRows]);
                if (ui.ListRow("##ledger.chest" + i, row, new UiWidgetOptions { Selected = i == _chestRows.Selected })) _chestRows.Selected = i;
            }
            _chestRows.End();
        }
        ui.EndChild();
        var sel = _chestRows.Selected;
        var chosen = sel == 1 ? RangeRow : sel == 2 ? CrossBaseRow : sel < OwnRows || sel - OwnRows >= rows.Length ? Guid.Empty : rows[sel - OwnRows].Id;
        if (chosen != _chosenChest) Choose(chosen);

        var mid = k.BookFoot(foot, BindingsOmitted ? "Bindings hidden" : $"{Plural(_bindings.Length, "binding", "bindings")} of {_limit:N0}");
        RefreshButton(k, foot, mid);
        AutoReadChest();
    }

    private bool FindChestsReady => _canBind && _pending is null && !_stale && !BindingsOmitted && _bindings.Length < _limit;

    private UiRowContent RangeRowContent() => new()
    {
        Title = "Ledger range", Subtitle = $"{_reach} m chest reach · {Plural(_relays, "relay hop", "relay hops")} · guides {RangeGuides().Words.ToLower(CultureInfo.CurrentCulture)}",
        Icon = UiGameLook.ArtAt(LedgerLook.ReachIcon)?.Image, Chevron = true
    };

    private UiRowContent LedgerRow()
    {
        var line = BindingsOmitted ? "Reading too large" : $"{_bindings.Count(row => row.Present):N0} of {Plural(_bindings.Length, "chest", "chests")} in reach";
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
            Title = chest.Shown, Subtitle = ChestSubtitle(chest),
            Badge = words, Tone = tone, Icon = UiGameLook.ArtAt(LedgerLook.ChestIcon)?.Image
        };
    }

    private void ChestSearch(UiDraw ui, UiKit k, UiRect s)
    {
        ui.PlaceNextWidget(s.X, s.Y, s.X + s.Width, s.Y + s.Height);
        var placeholder = _showNearby ? "Search chests by name or base" : "Search chests by name, nickname or base";
        if (ui.SearchField("##ledger.chests.search", ref _chestFilter, placeholder,
                new UiWidgetOptions { NoFindKeys = true }))
            _chestRows.ScrollToTop();
    }

    private void DrawNearbyBook(UiDraw ui, UiKit k, UiRect book, UiRect search, UiRect list, UiRect foot)
    {
        k.BookHead(book, "Chests in reach", _nearby.Length == 0 ? "None found" : _otherPages ? $"{_nearby.Length:N0} on this page" : $"{_nearby.Length:N0} found");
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
                            Title = _otherPages ? "All chests on this page" : "All chests in reach",
                            Subtitle = BindAllLine(), Icon = LedgerIcon(), Chevron = true
                        }
                        : new UiRowContent
                        {
                            Title = rows[i - 1].Name,
                            Subtitle = string.IsNullOrEmpty(rows[i - 1].BaseName)
                                ? $"{Metres(rows[i - 1].Distance)} from the ledger"
                                : rows[i - 1].Distance == ushort.MaxValue
                                    ? $"{rows[i - 1].BaseName} · Distant base"
                                    : $"{rows[i - 1].BaseName} · {Metres(rows[i - 1].Distance)}",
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
        if (LedgerLook.FootButton(k, left - k.U(12), mid, _otherPages ? "Next page##ledger.rescan" : "Scan again##ledger.rescan", _pending is null && _canBind, out _))
            Send(LedgerAction.ScanNearby);
    }

    private int BindableChests => Math.Min(_bindingRoom, Math.Min(BindablePages, _nearby.Length));

    private string BindAllLine()
    {
        int able = BindableChests;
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
        if (_chosenChest == CrossBaseRow)
        {
            CrossBaseInspector(ui, k, info);
            return;
        }
        var chest = _chosenChest == Guid.Empty ? (BindingRow?)null : Array.Find(_bindings, row => row.Id == _chosenChest);
        if (chest is { Id: var id } found && id != Guid.Empty) BoundChestInspector(ui, k, info, found);
        else NetworkInspector(ui, k, info);
    }

    // The ledger's network: its chests, Ledger Pages and Unbind all (its reach has the next row).
    private void NetworkInspector(UiDraw ui, UiKit k, UiRect info)
    {
        if (BindingsOmitted)
        {
            k.EmptyState(info, "The binding list exceeds the host’s message limit.",
                "Remove an unused cross-base link or ask the host to raise the message limit, then refresh.");
            return;
        }
        float x0 = info.X + k.U(35), x1 = info.X + info.Width - k.U(35);
        int present = _bindings.Count(row => row.Present), missing = _bindings.Count(row => row.Missing);
        var heading = _bindings.Length == 0 ? "No chests bound" : $"{present:N0} of {Plural(_bindings.Length, "chest", "chests")} in reach";
        var top = LedgerLook.InspectorHead(k, info, LedgerIcon(), "Ledger network", heading);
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
        ReadOnlySpan<BindingAccess> unavailable = [BindingAccess.NoAccess, BindingAccess.BaseMissing, BindingAccess.OutOfReach];
        foreach (var state in unavailable)
        {
            int count = _bindings.Count(row => row.Access == state);
            if (count > 0) y = k.Pair(bx0, bx1, y, ChestStateFor(state).Words,
                count.ToString("N0", CultureInfo.CurrentCulture), state == BindingAccess.BaseMissing ? UiToken.Bad : UiToken.Warn);
        }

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
        var top = k.InspectorTop(info, LedgerLook.ChestIcon, "Bound chest", chest.Shown);
        var bottom = k.InspectorFootBottom(info);
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        bool actionable = _pending is null && !_stale;
        var asking = _confirm is { } c && c.Chest == chest.Id ? c.Action : (LedgerAction?)null;
        var (words, tone) = ChestState(chest);
        if (_renaming == chest.Id && (!_canBind || asking is not null)) StopRename();
        var (bx0, bx1, y) = LedgerLook.BeginBody(k, "##ledger.chest", x0, x1, top, bottom - bh - k.U(16));
        y += k.Paragraph(bx0, y, bx1 - bx0, chest.Access switch
            {
                BindingAccess.Missing when chest.CrossBase => "The outpost chest may be unloaded. Visit the base and refresh before unbinding it.",
                BindingAccess.Missing => "It was picked up or destroyed. Unbind it to get its Ledger Page back.",
                BindingAccess.NoAccess => "You do not have access to this chest’s base right now. Its items are hidden from your reading.",
                BindingAccess.BaseMissing => "This chest’s Flame Altar base is missing. Restore the base or unbind the chest to get its Ledger Page back.",
                BindingAccess.InReach => "In reach: its items are part of the ledger’s stock.",
                _ => "Out of the ledger’s reach. Reconnect a Flame Relay or cross-base link to read it again, or unbind it."
            },
            GameTextStyle.UiBody, 24, UiToken.Sub, lineGap: 1.36f) + k.U(UiKit.SectionGapUnits);
        y = DrawChestContents(ui, k, bx0, bx1, y, chest, info.X + info.Width) + k.U(UiKit.SectionGapUnits);
        y = k.Divider(bx0, bx1, y, "Binding");
        y = k.Pair(bx0, bx1, y, "State", words, tone switch { UiTone.Ok => UiToken.Ok, UiTone.Warn => UiToken.Warn, _ => UiToken.Bad });
        if (chest.CrossBase) y = k.Pair(bx0, bx1, y, "Base", chest.BaseName);
        y = k.Pair(bx0, bx1, y, "Ledger Page", chest.Paid ? "Kept in the ledger" : "Bound before Ledger Pages");
        // a nickname is the ledger's own: the chest keeps its name in the game
        if (chest.Nicknamed && !string.IsNullOrEmpty(chest.Name)) y = k.Pair(bx0, bx1, y, "Name in the game", chest.Name);
        if (asking is { } action)
        {
            bool taking = action == LedgerAction.TakeChest;
            y += k.U(14) + k.Paragraph(bx0, y + k.U(14), bx1 - bx0, taking ? "Move all items that fit into your backpack?"
                    : chest.Paid ? "Remove this binding and return its Ledger Page to your backpack?"
                    : "Remove this binding? It was free, so no page returns.",
                GameTextStyle.UiBody, 21, UiToken.Warn);
        }
        else if (_canBind && _renaming == chest.Id) y = DrawRename(ui, k, bx0, bx1, y + k.U(16), chest, actionable);
        else if (_canBind)
        {
            if (LedgerLook.BodyButton(k, bx0, bx1, y + k.U(16), "Rename##ledger.rename", UiButtonKind.Secondary, actionable && (!chest.CrossBase || chest.Present), out var r))
                StartRename(chest);
            _ = ui.InfoTip("Give this chest a name of its own in the ledger. The chest keeps its name in the game.");
            if (LedgerLook.BodyButton(k, bx0, bx1, r + k.U(10), "Unbind##ledger.unbind", UiButtonKind.DestructivePlain, actionable, out var b))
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

    // The chest's stacks (0.8.1): its slots in the game's order, empty ones too, as the backpack's slots are drawn. A click
    // (A, Enter) takes one item to the backpack, Shift-click or the left face button the whole stack. Answers the bottom.
    private float DrawChestContents(UiDraw ui, UiKit k, float x0, float x1, float y, BindingRow chest, float right)
    {
        float Note(float top, string text, UiToken ink) =>
            top + k.Paragraph(x0, top, x1 - x0, text, GameTextStyle.UiBody, 21, ink, lineGap: 1.3f);

        if (!chest.Present)
            return Note(k.Divider(x0, x1, y, "Contents"), chest.Access switch
            {
                BindingAccess.Missing => "The ledger can’t find this chest right now.",
                BindingAccess.NoAccess => "Base access required: the ledger hides this chest’s contents.",
                BindingAccess.BaseMissing => "The chest’s Flame Altar base is missing.",
                _ => "Out of reach: the ledger can’t read this chest."
            }, UiToken.Sub);
        if (ShownChest() is not { } view)
        {
            var waiting = _stale ? "Refresh the ledger to read this chest."
                : _pending is not null || _chestView.Asked != chest.Id ? "Reading the chest…"
                : "The ledger couldn’t read this chest. Refresh to try again.";
            return Note(k.Divider(x0, x1, y, "Contents"), waiting, UiToken.Sub);
        }
        if (view.TooLarge)
            return Note(k.Divider(x0, x1, y, "Contents", Plural(view.Slots, "slot", "slots")),
                "This chest holds more stacks than one reading can carry on this host. Open the chest in the game to see them.",
                UiToken.Warn);

        y = k.Divider(x0, x1, y, "Contents", view.Filled == 0 ? $"Empty · {Plural(view.Slots, "slot", "slots")}"
            : $"{view.Filled:N0} of {Plural(view.Slots, "slot", "slots")}");
        var grid = BagGrid(k, x1 - x0);
        bool can = CanTakeFromChest(view) && HasTopScreen();
        for (int i = 0; i < view.Cells.Length; i++)
            DrawChestSlot(ui, k, view, view.Cells[i], i, x0 + i % grid.Columns * (grid.CellW + grid.Gap), y + i / grid.Columns * grid.Pitch,
                grid.CellW, can, right);
        y += grid.Height(grid.Rows(view.Cells.Length)) + k.U(10);
        if (_backpack is { TransfersAvailable: false } && BagMatchesReading)
            return Note(y, "Transfers are not available on this host right now.", UiToken.Warn);
        if (_stale) return Note(y, "Refresh the ledger to take from this chest.", UiToken.Warn);
        var pad = UiWidgets.Input.Device == UiInputDevice.Gamepad;
        return y + k.Paragraph(x0, y, x1 - x0, pad ? "A takes one item to your backpack, the left face button the whole stack."
                : "Click a stack to take one item to your backpack, Shift-click to take the whole stack.",
            GameTextStyle.UiSecondary, 18, UiToken.Muted, lineGap: 1.3f);
    }

    private void DrawChestSlot(UiDraw ui, UiKit k, ChestContents view, ChestCell? cell, int index, float x, float y, float side,
        bool can, float right)
    {
        float x1 = x + side, y1 = y + side;
        using var id = ui.Id($"chest-slot-{index}");
        var (clicked, rect) = k.Hit("##chest-slot", x, y, x1, y1);
        if (rect.Focused && HasTopScreen() && ui.KeyPressed(UiKey.GamepadX, claim: true))
        {
            if (cell is not null && can) TakeFromChest(view, cell, stack: true);
        }
        else if (clicked && cell is not null && can) TakeFromChest(view, cell, stack: (ui.HeldMods & KeyMods.Shift) != 0);
        if (!rect.Visible) return;
        LedgerLook.Slot(k, x, y, x1, y1, rect.Hovered);
        if (cell is not null)
        {
            var inset = side * 0.1f;
            LedgerLook.Item(k, cell.Row.Face, x + inset, y + inset, side - 2 * inset);
            if (SlotFlagsOf.ShowsCount(cell.Row.Count, cell.Row.Flags)) LedgerLook.Count(k, x1 - k.U(3), y1 - k.U(3), side - k.U(8), cell.Row.Count);
        }
        if (rect.Focused) k.Focus(x, y, x1, y1);
        if (cell is not null && (rect.Hovered || rect.Focused && k.NavVisible))
            LedgerLook.ItemTip(k, SlotTip($"Chest slot {index + 1}", cell.Name, cell.Row.Face, cell.Row.Count, cell.Row.Flags, cell.Row.Look),
                x, y, x1, y1, _tipArea);
    }

    // Rename (0.8.1): the nickname's text box with the chest's own name as its placeholder, Save and Cancel. Enter saves,
    // Esc or B cancels; an empty name shows the chest's own name again. Answers the bottom.
    private float DrawRename(UiDraw ui, UiKit k, float x0, float x1, float y, BindingRow chest, bool actionable)
    {
        var ch = k.U(k.Tokens.Metric(UiMetric.ControlHeight));
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        ui.PlaceNextWidget(x0, y, x1, y + ch);
        if (_focusRename && HasTopScreen())
        {
            ui.FocusKeyboardHere();
            _focusRename = false;
        }
        ui.TextBox("##ledger.nickname", ref _nickname, chest.Name ?? "", LedgerNames.MaxNicknameBytes);
        var box = ui.LastWidget;
        if (box.Cancelled)
        {
            StopRename();
            _renameCancelledAt = Environment.TickCount64;
            return Math.Max(box.MaxY, y + ch);
        }
        bool save = box.Submitted;
        y = Math.Max(box.MaxY, y + ch) + k.U(8);
        y += k.Paragraph(x0, y, x1 - x0, "Only the ledger shows this name; the chest keeps its own in the game. Leave it empty to show the chest’s own name.",
            GameTextStyle.UiSecondary, 18, UiToken.Muted, lineGap: 1.3f) + k.U(12);
        var (a0, a1, b0, b1) = LedgerLook.TwoButtons(k, x0, x1, "Save", "Cancel");
        ui.PlaceNextWidget(a0, y, a1, y + bh);
        save |= ui.ActionButton("Save##ledger.rename.save", UiButtonKind.Primary, new UiWidgetOptions { Disabled = !actionable });
        ui.PlaceNextWidget(b0, y, b1, y + bh);
        if (ui.ActionButton("Cancel##ledger.rename.cancel", UiButtonKind.Secondary)) StopRename();
        else if (save && actionable) SaveRename(chest);
        return y + bh;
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
            if (!string.IsNullOrEmpty(chest.BaseName)) y = k.Pair(bx0, bx1, y, "Base", chest.BaseName);
            y = k.Pair(bx0, bx1, y, "From the ledger", chest.Distance == ushort.MaxValue ? "Distant base" : Metres(chest.Distance));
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

        var head = LedgerLook.InspectorHead(k, info, LedgerIcon(), "Chests in reach",
            _nearby.Length == 0 ? "None unbound" : Plural(_nearby.Length, "unbound chest", "unbound chests"));
        var (ox0, ox1, oy) = LedgerLook.BeginBody(k, "##ledger.nearby.info", x0, x1, head, bottom - bh - k.U(16));
        oy += k.Paragraph(ox0, oy, ox1 - ox0, pageLine, GameTextStyle.UiBody, 24, pages > 0 ? UiToken.Sub : UiToken.Warn, lineGap: 1.36f);
        int able = BindableChests;
        if (_nearby.Length > 1 && able < _nearby.Length)
            oy += k.U(12) + k.Paragraph(ox0, oy + k.U(12), ox1 - ox0, "Chests are bound in order until you run out of binding slots or Ledger Pages.",
                GameTextStyle.UiSecondary, 18, UiToken.Muted);
        LedgerLook.EndBody(k, ox0, ox1, oy + k.U(6));
        if (_nearby.Length > 1)
        {
            var label = able >= _nearby.Length ? $"Bind all {_nearby.Length:N0}" : $"Bind {able:N0} of {_nearby.Length:N0}";
            var (a0, a1, b0, b1) = LedgerLook.TwoButtons(k, x0, x1, label, "Back");
            ui.PlaceNextWidget(a0, bottom - bh, a1, bottom);
            if (ui.ActionButton(label + "###ledger.bindall", UiButtonKind.Primary, new UiWidgetOptions { Disabled = !(idle && _canBind && able > 0) }))
                Send(LedgerAction.BindAllNearby);
            _ = ui.InfoTip("Bind chests on this page in order, including any hidden by search. Each costs one Ledger Page.");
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
