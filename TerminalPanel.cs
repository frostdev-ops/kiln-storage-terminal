using System.Collections.Concurrent;
using Kiln;

namespace KilnStorageTerminal;

// The ledger's screen (0.8.0): Kiln's game look and its UI kit (UiKit, mod API 0.2.37). A framed Ui.Screen holds the list
// "book" beside the framed inspector, as Kiln's own pages: the book's Items tab is the stock of the bound chests over the
// backpack (drag and drop between them through Kiln's checked moves), its Chests tab the ledger's network (bound chests,
// relays, Ledger Pages, the range guides; since 0.8.1 a picked chest's own stacks and its ledger nickname); the inspector
// shows what is picked; the window's foot has the ledger's last message and the hint bar. The state is as in 0.7; the host's
// protocol is channel version "10" since 0.8.2 (rows carry the item's look: category, rarity, level; "9" in 0.8.1: a reading
// can carry one chest's stacks, bindings carry nicknames). Since 0.8.2 the stored items show as tiles, icons or a list (each
// player's choice, kept in the client config: views), tips and the inspector read more like the game's item view, and a
// backpack stack moves, merges or swaps within the backpack (TerminalPanel.Backpack.cs).
internal sealed partial class TerminalPanel(Func<LedgerRequest, bool> request, Func<LedgerRangeRequest, bool> requestRange,
    Func<LedgerItemRequest, bool> transfer, Func<bool> particlesVisible, Action toggleParticles, LedgerViewSettings? views = null)
    : IDisposable
{
    private const int ItemsTab = 0, ChestsTab = 1;
    private static readonly IReadOnlyList<string> Tabs = ["Items", "Chests"];
    private readonly object _gate = new();
    private readonly UiKit _kit = new();
    private UiScreen? _screen;
    private KeyListener? _cancelKey;
    private static readonly uint CancelFace = KeyChord.Parse("Pad:B").VirtualKey;
    private int _faceBackPressed;
    private EntityId _ledger;
    private uint _world;
    private uint _number;
    private long _sentAt;
    // Nickname: a Rename's new name (empty: the chest's own name again). Bag: a move within the backpack (0.8.2).
    private sealed record Pending(uint Number, LedgerAction? Action, LedgerItemAction? ItemAction = null, string? Nickname = null,
        BagMove? Bag = null)
    {
        internal bool IsTransfer => ItemAction is not null || Action is LedgerAction.TakeChest or LedgerAction.QuickStack;
        internal bool IsWithdrawal => ItemAction is LedgerItemAction.Withdraw or LedgerItemAction.TakeFromChest ||
            Action is LedgerAction.TakeChest or LedgerAction.TakeBack;
        internal bool ChangesPages => Action is LedgerAction.BindNearby or LedgerAction.BindAllNearby or LedgerAction.Unbind or
            LedgerAction.UnbindAll or LedgerAction.TakeBack;
    }
    private Pending? _pending;
    private bool _disposed;
    private bool _openOnTick;
    private bool _ready;
    private bool _canBind;
    private bool _stale;
    private bool _oversized;
    private bool BindingsOmitted => _oversized && _bindings.Length == 0;
    private int _relays;
    private PageCounts _pages;
    private string _message = "";
    private bool _warn;
    private string _filter = "";
    private int _sort;
    private NamedStock[] _items = [];
    private NamedStock[] _filtered = [];
    private long _total;
    private BindingRow[] _bindings = [];
    private NearbyRow[] _nearby = [];
    private bool _showNearby;
    private bool _otherPages;
    private int _bindingRoom;
    private int _tab;
    private bool _focusSearch;
    private readonly TerminalGridScroll _stockScroll = new();
    private readonly TerminalGridScroll _bagScroll = new();
    private NamedStock? _selected;
    private (Guid Chest, LedgerAction Action)? _confirm;
    private long _confirmAt;
    // The host's rules, from its last reading.
    private int _limit = LedgerRules.DefaultBindings;
    private int _reach = LedgerRules.DefaultChestReach;
    // Unbind all asks for a second press within this window; a press in its first moments does not count.
    internal const long UnbindAllWindowMs = 6000;
    internal const long UnbindAllArmMs = 450;

    /// <summary>Whether the screens still draw for the world they were opened in: the client's world session and
    /// <see cref="Client.InGame"/> unless a test or an offline render of the screens gives its own.</summary>
    internal Func<bool>? WorldCheck { get; set; }

    private bool LiveWorld() => WorldCheck?.Invoke() ?? (_world == Client.ClientWorldSession && Client.InGame);

    /// <summary>A stock row: <see cref="Id"/> is the item moves use, <see cref="Face"/> (0: the item itself) the item the
    /// game shows for it, whose name and icon the ledger shows. <see cref="Single"/>: its stacks are single pieces (gear,
    /// tools, cans), drawn without a count where a slot would show one (0.8.1). <see cref="Look"/>: its category, highest
    /// rarity and level range, from the host (0.8.2).</summary>
    internal sealed record NamedStock(string Name, uint Id, long Count, uint Face = 0, bool Single = false, ItemLook Look = default)
    {
        internal string Key { get; } = $"0x{Id:x8}";
        /// <summary>The count as the tile shows it, made with the row (off the draw lock) rather than in every frame.</summary>
        internal string CountText { get; } = Count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
        internal ItemId Icon => new(Face == 0 ? Id : Face);
    }

    /// <summary>The name players see: the game's text on a client, else Kiln's name chain (never a debug name or a raw id;
    /// a search still finds a row by its id).</summary>
    internal static string ItemName(ItemId item)
    {
        try
        {
            if (Items.DisplayName(item) is { Length: > 0 } name) return name;
            if (Items.Get(item) is { DisplayName.Length: > 0 } info) return info.DisplayName;
        }
        catch (KilnUnavailableException) { }
        return UnknownItem;
    }

    internal const string UnknownItem = "Unknown item";

    public void Start()
    {
        Client.Tick += Tick;
        StartRange();
    }

    private void Tick(in TickInfo tick)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_world != Client.ClientWorldSession || !Client.InGame)
            {
                _world = Client.ClientWorldSession;
                _screen?.Close();
                _openOnTick = false;
                _ledger = default;
                ClearRange();
                ResetView();
                return;
            }
            TickRange(Environment.TickCount64);
            if (_pending is { } pending && Environment.TickCount64 - _sentAt >= (pending.IsTransfer ? 15000 : 8000))
                TimedOut(pending);
            if (!_openOnTick || !Ui.Available) return;
            if (_screen is null) CreateScreen();
            _openOnTick = false;
            _screen?.Open();
            if (_screen?.IsOpen == true) Send(LedgerAction.Read);
        }
    }

    private void CreateScreen()
    {
        // Kiln's game look (mod API 0.2.35+, the player's style, no theme of our own): the game's ornamented frame, the title
        // row with its close button, the world dimmed and blurred behind, the player's UI scale. Sized for 1080p; Kiln keeps it
        // inside the display at every Kiln size.
        _screen = Ui.Screen("Flamebound Ledger", Draw, new UiScreenOptions { ClassicLook = false, Width = 1560, Height = 860 });
        _splitScreen = Ui.Screen("Split stack", DrawSplit, new UiScreenOptions { ClassicLook = false, Width = 760, Height = 470 });
        // UiKey exposes the View/Back button. The right face button normally generates a
        // separate synthetic Escape, so consume its press only when this ledger has input.
        _cancelKey = KeyInput.Listen(HandleCancelFace, KeyListenFlags.Pad);
    }

    private bool HasTopScreen() => IsTopScreen(_screen);

    private static bool IsTopScreen(UiScreen? screen) => screen is { IsOpen: true } && !Ui.MenuOpen &&
        ReferenceEquals(Ui.OpenScreens.LastOrDefault(), screen);

    private bool HandleCancelFace(KeyPress key)
    {
        if (!key.Down || key.Repeat || !key.Captured || key.VirtualKey != CancelFace ||
            !(IsTopScreen(_splitScreen) || HasTopScreen())) return false;
        // This callback runs in the game's pad poll. Apply navigation on the UI frame.
        Interlocked.Exchange(ref _faceBackPressed, 1);
        return true;
    }

    /// <summary>Back steps out of the innermost view first: a carried backpack stack, a question, a rename, the letter search,
    /// the chests in reach or link targets; then the ledger closes.</summary>
    private bool BackSteps => _confirm is not null || _renaming != Guid.Empty || _searchKeys || _showNearby || _showLinkTargets || _carry is not null;

    private void Back(UiDraw ui)
    {
        _mouseDrag.Cancel();
        if (_carry is not null) StopCarry();
        else if (_confirm is not null) _confirm = null;
        else if (_renaming != Guid.Empty) StopRename();
        else if (_searchKeys)
        {
            _searchKeys = _focusSearchKeys = false;
            _jumpTo = "stock";
        }
        else if (_showLinkTargets) CloseLinkTargets();
        else if (_showNearby) CloseNearby();
        else ui.CloseScreen();
    }

    public void Open(EntityId ledger)
    {
        lock (_gate)
        {
            if (_disposed || !Client.InGame || ledger.IsNone) return;
            _screen?.Close();
            if (_world != Client.ClientWorldSession || _ledger != ledger) ClearRange();
            _pendingRange = null;
            _world = Client.ClientWorldSession;
            _ledger = ledger;
            ResetView();
            _openOnTick = true;
        }
    }

    private void ResetView()
    {
        CloseSplit();
        Interlocked.Exchange(ref _faceBackPressed, 0);
        _ready = _canBind = _showNearby = _stale = _oversized = false;
        _otherPages = false;
        _bindingRoom = 0;
        _pending = null;
        _confirm = null;
        _limit = LedgerRules.DefaultBindings;
        _reach = LedgerRules.DefaultChestReach;
        _relays = 0;
        _pages = default;
        _selected = null;
        _message = _filter = _chestFilter = "";
        _warn = false;
        _items = _filtered = [];
        _total = 0;
        _tab = ItemsTab;
        ResetInventory();
        ResetChests();
        ResetCrossBase();
        // the stock's first tile takes the keyboard and controller focus when the first reading shows, as Kiln's lists do
        _jumpTo = "stock";
        _bindings = [];
        _nearby = [];
        _chestView.PickChanged(Environment.TickCount64);
        StopRename();
        _stockScroll.ResetTop();
        _bagScroll.ResetTop();
    }

    private void Send(LedgerAction action, EntityId chest = default, Guid binding = default, string nickname = "")
    {
        if (_pending is not null || _splitScreen?.IsOpen == true) return;
        // a reading on the Chests tab also reads the picked chest's stacks
        if (action == LedgerAction.Read && binding == Guid.Empty) binding = ViewedChest();
        var outgoing = new LedgerRequest(++_number, action, _ledger, chest, binding, Nickname: nickname);
        if (action == LedgerAction.Read) _chestView.Sent(binding, Environment.TickCount64);
        Dispatch(new(outgoing.Number, action, Nickname: action == LedgerAction.Rename ? nickname : null), () => request(outgoing));
    }

    private void SendItem(LedgerItemRequest outgoing, BagMove? bag = null)
    {
        if (_splitScreen?.IsOpen == true) return;
        Dispatch(new(outgoing.Number, null, outgoing.Action, Bag: bag), () => transfer(outgoing));
    }

    private void Dispatch(Pending command, Func<bool> transmit)
    {
        _pending = command;
        _mouseDrag.Cancel();
        _confirm = null;
        _sentAt = Environment.TickCount64;
        SetMessage("");
        uint session = _world;
        Client.Post(() =>
        {
            lock (_gate)
            {
                if (_disposed || session != Client.ClientWorldSession || _pending != command) return;
                if (_screen?.IsOpen != true)
                {
                    _pending = null;
                }
                else if (!transmit())
                {
                    _pending = null;
                    if (command.Action == LedgerAction.Read)
                    {
                        _stale = _ready;
                        CloseNearby();
                        CloseLinkTargets();
                    }
                    SetMessage("The ledger could not reach the host. Try again.", warning: true);
                }
            }
        });
    }

    private void SetMessage(string message, bool warning = false)
    {
        _message = message;
        _warn = warning;
    }

    private void TimedOut(Pending command)
    {
        _pending = null;
        if (command.Action is not (LedgerAction.ScanNearby or LedgerAction.ScanLinkTargets))
        {
            _stale = _ready;
            CloseNearby();
            CloseLinkTargets();
        }
        SetMessage(command.IsTransfer
            ? "Transfer result unknown. Check your backpack and refresh before trying again."
            : "The Flame fell silent. Try again.", warning: true);
        if (command.IsTransfer && _screen?.IsOpen != true) Hud.Toast(_message, ToastKind.Warning, 5);
    }

    private void CloseNearby()
    {
        if (_showNearby) _focusChestRow = true;
        _showNearby = false;
        _nearby = [];
        _chosenNearby = default;
    }

    public void Receive(StockSnapshot snapshot)
    {
        bool hasStock = StockSnapshot.HasRows(snapshot.Status) || snapshot.Status == StockStatus.TooLarge;
        NamedStock[]? named = null, shown = null;
        ChestContents? view = null;
        string filter = "";
        int sort = SortByName;
        long total = 0;
        if (hasStock)
        {
            lock (_gate)
            {
                if (!IsCurrentReading(snapshot.Number)) return;
                (filter, sort) = (_filter, _sort);
            }

            // Name resolution and sorting can touch all 4,096 rows. Keep the draw lock free until ready to apply: the view in
            // the search and order of now too (made again under the lock only if the player changed them meanwhile).
            named = snapshot.Rows.Select(row => new NamedStock(ItemName(row.Face), row.Item.Value, row.Count, row.Shown.Value, row.Single, row.Look))
                .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(row => row.Id).ToArray();
            view = snapshot.Chest is { } chest ? ChestContents.Of(chest, snapshot.Number) : null;
            shown = View(named, filter, sort);
            foreach (var row in named) total += row.Count;
        }

        lock (_gate)
        {
            if (!IsCurrentReading(snapshot.Number)) return;
            var pending = _pending!;
            _pending = null;
            if (snapshot.Status is StockStatus.Nearby or StockStatus.LinkTargets or StockStatus.NoPages or StockStatus.PageRoom or StockStatus.PageSlot ||
                pending.ChangesPages && snapshot.Status is StockStatus.OpenOrdinaryChest or StockStatus.Full or StockStatus.MoveRefused)
                _pages = snapshot.Pages;
            _reach = snapshot.Reach;
            _baseLinkLimit = snapshot.BaseLinkLimit;
            if (snapshot.Status == StockStatus.LinkTargets)
            {
                _otherPages = snapshot.OtherPages;
                if (!_showLinkTargets) _linkFilter = "";
                _showLinkTargets = true;
                _showNearby = false;
                _chestView.PickChanged(Environment.TickCount64);
                _linkTargets = snapshot.LinkTargets;
                _baseLinks = snapshot.BaseLinks;
                _homeAuth = snapshot.HomeAuth;
                _preparedBase = snapshot.PreparedBase;
                _chosenLinkTarget = _linkTargets.Length > 0 ? _linkTargets[0].TargetId : Guid.Empty;
                _relays = snapshot.Relays;
                _tab = ChestsTab;
                _searchKeys = _focusSearchKeys = false;
                _focusChestRow = true;
                _chestRows.ScrollToTop();
                return;
            }
            if (snapshot.Status == StockStatus.Nearby)
            {
                _otherPages = snapshot.OtherPages;
                _bindingRoom = Math.Max(0, snapshot.Limit - snapshot.Bound);
                _showNearby = true;
                _showLinkTargets = false;
                // Back to the bound chests reads the picked one again
                _chestView.PickChanged(Environment.TickCount64);
                _nearby = snapshot.Candidates;
                _baseLinks = snapshot.BaseLinks;
                _homeAuth = snapshot.HomeAuth;
                _preparedBase = snapshot.PreparedBase;
                _chosenNearby = default;
                _relays = snapshot.Relays;
                _tab = ChestsTab;
                // the Items tab's letter search closes with it (Back would otherwise step out of the hidden view first)
                _searchKeys = _focusSearchKeys = false;
                _focusChestRow = true;
                _chestRows.ScrollToTop();
                return;
            }

            if (named is null)
            {
                Refused(pending, snapshot.Status, snapshot.Moved, snapshot.Skipped);
                return;
            }

            bool warn = snapshot.Status == StockStatus.NoMove;
            var bagMessage = pending.Bag is { } bagMove ? BagMoveMessage(bagMove, snapshot.Status, snapshot.Moved) : default;
            if (pending.Bag is not null) warn = bagMessage.Warn;
            var message = snapshot.Status switch
            {
                _ when pending.Bag is not null => bagMessage.Text,
                _ when pending.Action == LedgerAction.TakeBack => snapshot.Moved > 0
                    ? $"{snapshot.Moved:N0} {(snapshot.Moved == 1 ? "item" : "items")} returned from the ledger to your backpack."
                    : "Nothing was returned. Make room in your backpack and try again.",
                StockStatus.UnboundAll => UnbindAllMessage(snapshot.Bound, snapshot.Moved, snapshot.Skipped, ref warn),
                StockStatus.Renamed => string.IsNullOrEmpty(pending.Nickname)
                    ? "The ledger shows the chest’s own name again."
                    : $"Named “{pending.Nickname}” in the ledger. The chest keeps its own name in the game.",
                _ when snapshot.Moved > 0 => TransferMessage(pending, snapshot.Moved),
                StockStatus.Unbound => UnbindMessage(snapshot.Refund, ref warn),
                StockStatus.NoMove when pending.Action == LedgerAction.QuickStack =>
                    "No items deposited. The chest needs matching stacks with room.",
                StockStatus.NoMove when pending.ItemAction == LedgerItemAction.DepositToEmpty =>
                    "There’s no empty slot in the bound chests in reach.",
                StockStatus.NoMove when pending.ItemAction == LedgerItemAction.Deposit =>
                    "Nothing deposited. Refresh to check your slot and available chest space.",
                StockStatus.NoMove => "No items taken. The chest may be empty or your backpack full.",
                StockStatus.BaseAuthorized => "This Flame Altar base is authorized for your cross-base links.",
                StockStatus.LinkPrepared => string.IsNullOrEmpty(snapshot.PreparedBase)
                    ? "Target prepared for ten minutes. Choose Link another base at the ledger you want to read."
                    : $"{snapshot.PreparedBase} is first in Link another base for ten minutes. Open the ledger you want to read.",
                StockStatus.BaseLinked => "Cross-base link added.",
                StockStatus.BaseUnlinked => "Cross-base link removed.",
                _ when pending.Action is LedgerAction.BindNearby or LedgerAction.BindAllNearby =>
                    BindMessage(snapshot.Bound, snapshot.Skipped, ref warn),
                _ => ""
            };
            SetMessage(message, warning: warn);
            if (pending.IsTransfer && _screen?.IsOpen != true && message.Length > 0)
                Hud.Toast(message, warn ? ToastKind.Warning : snapshot.Moved > 0 ? ToastKind.Success : ToastKind.Info, 5);

            _ready = true;
            _canBind = snapshot.CanBind;
            _limit = snapshot.Limit;
            _baseLinkLimit = snapshot.BaseLinkLimit;
            _baseLinks = snapshot.BaseLinks;
            _homeAuth = snapshot.HomeAuth;
            _preparedBase = snapshot.PreparedBase;
            _pages = snapshot.Pages;
            AcceptReading(snapshot.Number);
            _stale = false;
            _oversized = snapshot.Status == StockStatus.TooLarge;
            CloseNearby();
            CloseLinkTargets();
            _relays = snapshot.Relays;
            _bindings = snapshot.Bindings;
            _chestView.Accept(view);
            if (snapshot.Status == StockStatus.Renamed) StopRename();
            _items = named;
            _total = total;
            _filtered = shown is not null && filter == _filter && sort == _sort ? shown : View(_items, _filter, _sort);
            _stockScroll.ContentsChanged();
            if (_selected is { Id: var selected }) _selected = Array.Find(_filtered, row => row.Id == selected);
            if (_searchKeys) BuildLetters();
        }
    }

    private static string BindMessage(int bound, int skipped, ref bool warn)
    {
        var text = bound == 1 ? "Chest bound for one Ledger Page."
            : $"{bound:N0} chests bound, one Ledger Page each.";
        if (skipped <= 0) return text;
        warn = true;
        return $"{text} {skipped:N0} {(skipped == 1 ? "chest was" : "chests were")} skipped. Check the binding limit, pages, reach and access.";
    }

    private static string UnbindMessage(PageRefund refund, ref bool warn)
    {
        warn = refund is PageRefund.Kept or PageRefund.Missing;
        return refund switch
        {
            PageRefund.Returned => "Chest unbound. Its Ledger Page is back in your backpack.",
            PageRefund.Free => "Chest unbound. It was bound before Ledger Pages, so no page returns.",
            PageRefund.Missing => "Chest unbound. The ledger held no page for it.",
            PageRefund.Kept => "Chest unbound. Your backpack filled up, so its page waits in the ledger. Use Take back.",
            _ => "Chest unbound."
        };
    }

    private static string UnbindAllMessage(int chests, int returned, int kept, ref bool warn)
    {
        if (chests <= 0) return "This ledger has no bound chests.";
        var text = chests == 1 ? "The chest is unbound." : $"All {chests:N0} chests are unbound.";
        if (returned > 0)
            text += returned == 1 ? " Its Ledger Page is back in your backpack." : $" {returned:N0} Ledger Pages are back in your backpack.";
        else if (kept <= 0) text += " None of them held a Ledger Page.";
        if (kept <= 0) return text;
        warn = true;
        return text + $" {kept:N0} {(kept == 1 ? "page waits" : "pages wait")} in the ledger: your backpack filled up. Use Take back.";
    }

    private bool IsCurrentReading(uint number) =>
        !_disposed && Client.InGame && _world == Client.ClientWorldSession && _pending?.Number == number;

    private static string TransferMessage(Pending command, int moved) =>
        $"{moved:N0} {(moved == 1 ? "item" : "items")} moved " +
        (command.IsWithdrawal ? "to your backpack." : "into bound storage.");

    private void Refused(Pending command, StockStatus status, int moved, int pagesNeeded = 0)
    {
        var action = command.Action;
        if (status is StockStatus.OpenLedger or StockStatus.OutsideBase ||
            status == StockStatus.AccessDenied && (action == LedgerAction.Read || command.IsTransfer))
        {
            ClearRange();
            ResetView();
        }
        else if (status == StockStatus.AccessDenied)
        {
            _canBind = false;
            CloseNearby();
            CloseLinkTargets();
        }
        else if (status == StockStatus.OpenOrdinaryChest)
        {
            CloseNearby();
            _stale = _ready && command.IsTransfer;
        }
        else if (action is LedgerAction.BindNearby or LedgerAction.BindAllNearby or LedgerAction.LinkBase && status != StockStatus.Busy)
        {
            CloseNearby();
            CloseLinkTargets();
        }

        if (status is not (StockStatus.Busy or StockStatus.BackpackRoom) &&
            (action == LedgerAction.Read || command.ItemAction is not null))
        {
            _stale = _ready;
            CloseNearby();
            CloseLinkTargets();
        }

        var message = status switch
        {
            StockStatus.BagMovesOff => MovesNote(BackpackMoveState.Off)!,
            StockStatus.MoveRefused => "The game refused that transfer. Refresh the ledger to check the current slots.",
            StockStatus.Busy => "Give the Flame a moment, then try again.",
            StockStatus.BackpackRoom => "That backpack slot can’t hold the chosen quantity.",
            StockStatus.OpenLedger => "Return to the ledger and read it again.",
            StockStatus.OutsideBase => "The ledger answers within its Flame Altar’s grounds.",
            StockStatus.OpenOrdinaryChest when action == LedgerAction.Rename =>
                "That chest is no longer bound to this ledger. Refresh the ledger.",
            StockStatus.OpenOrdinaryChest => command.IsTransfer ? "That chest is out of reach. Refresh the ledger."
                : "Those bindings changed or moved out of reach. Find chests again.",
            StockStatus.AccessDenied => action == LedgerAction.Read ? "You do not have access to this ledger."
                : "Your permissions do not allow this action.",
            StockStatus.Full => "This ledger has reached its binding limit.",
            StockStatus.NoPages => "Binding a chest uses one Ledger Page. Craft pages from Paper and Wax at the Alchemist.",
            StockStatus.PageRoom when action == LedgerAction.UnbindAll =>
                $"Make room in your backpack for {pagesNeeded:N0} Ledger {(pagesNeeded == 1 ? "Page" : "Pages")}, then unbind all.",
            StockStatus.PageRoom => "Make room in your backpack for this chest’s Ledger Page, then unbind it.",
            StockStatus.PageSlot => "The ledger’s page slot is full or holds other items. Use Take back first.",
            StockStatus.AlreadyLinked => "That base target is already linked to this ledger.",
            StockStatus.LinksFull => "This ledger has reached its cross-base link limit.",
            StockStatus.CrossBaseDisabled => "Cross-base links are turned off on this host.",
            StockStatus.BaseOwnershipNeeded => "Ask the host or a server admin to use /ledger authorize and /ledger trust at the unassigned base.",
            StockStatus.BaseUnavailable => "That Flame Altar base is missing or its ownership cannot be verified right now.",
            _ => command.IsTransfer ? "Transfers are unavailable right now." : "The Flame could not complete that reading."
        };
        SetMessage(moved > 0 && command.Bag is null ? $"{TransferMessage(command, moved)} {message}" : message, warning: true);
        if (command.IsTransfer && _screen?.IsOpen != true) Hud.Toast(_message, ToastKind.Warning, 5);
    }

    internal static NamedStock[] Search(NamedStock[] stock, string filter)
    {
        var term = filter.Trim();
        return term.Length == 0 ? stock : stock.Where(row =>
            row.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
            row.Key.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    // ---- the screen ----

    private void Draw(UiDraw ui)
    {
        lock (_gate)
        {
            if (_disposed || !LiveWorld())
            {
                ui.CloseScreen();
                return;
            }
            bool cancel = _splitScreen?.IsOpen != true && Interlocked.Exchange(ref _faceBackPressed, 0) != 0;
            // the B press that a rename's text box just took (it closed the rename) does not step back a second time
            if (cancel && Environment.TickCount64 - _renameCancelledAt < RenameCancelGraceMs) cancel = false;
            if ((cancel || ui.KeyPressed(UiKey.GamepadBack)) && HasTopScreen())
            {
                Back(ui);
                return;
            }
            if (!ui.HasLayout || !UiWidgets.Available)
            {
                // a hand-mixed install whose kiln-ui.dll is older than its Kiln.Ui: the kit draws nothing there
                ui.TextWrapped("The ledger needs Kiln’s game-look widgets (kiln-ui 0.2.0-dev.32.9 or newer). Reinstall Kiln.");
                if (ui.Button("Close")) ui.CloseScreen();
                return;
            }

            var k = _kit.Begin(ui);
            var origin = ui.Cursor;
            var reading = (CanMoveItem || CanRearrange) && HasTopScreen() ? _readingNumber : null;
            _heldOver = default;
            if (_tab != ItemsTab) _carry = null;  // a carried stack stays in the backpack's tab
            _mouseDrag.Update(ui.Pointer, ui.ButtonHeld(), reading, Math.Max(3, k.U(4)));
            DrawPage(ui, k);
            DrawMouseDragPreview(ui, k, origin);
            _mouseDrag.FinishFrame();
        }
    }

    // The work area: the book on the left, the inspector on the right (Kiln's split), the window's foot under them.
    private void DrawPage(UiDraw ui, UiKit k)
    {
        var area = k.ContentArea;
        _tipArea = area;
        var stripH = k.U(k.Tokens.Metric(UiMetric.FooterHeight) * 0.7f);
        var body = new UiRect(area.X, area.Y, area.Width, Math.Max(0, area.Height - stripH - k.U(10)));
        var (book, info) = k.Split(body);
        DrawBook(ui, k, book);
        DrawInspector(ui, k, info);
        DrawFoot(ui, k, new UiRect(area.X, area.Y + area.Height - stripH, area.Width, stripH));
    }

    private void DrawBook(UiDraw ui, UiKit k, UiRect book)
    {
        k.At(book.X, book.Y);
        if (!ui.BeginGamePanel("##ledger.book", UiPanelStyle.Book, book.Width / k.Scale, book.Height / k.Scale)) return;
        try
        {
            var (search, list, foot) = k.BookLayout(book);
            if (!_ready)
            {
                DrawUnread(ui, k, book, list, foot);
                return;
            }
            // the tabs under the search line, as on Kiln's Mods page (47 units; the list starts 57 lower)
            ui.PlaceNextWidget(search.X, list.Y, search.X + search.Width, list.Y + k.U(47));
            var tab = _tab;
            if (ui.TabStrip("##ledger.tabs", Tabs, ref _tab) && tab != _tab) TabChanged();
            list = list with { Y = list.Y + k.U(57), Height = Math.Max(0, list.Height - k.U(57)) };
            if (_tab == ItemsTab) DrawItemsBook(ui, k, book, search, list, foot);
            else DrawChestsBook(ui, k, book, search, list, foot);
        }
        finally
        {
            ui.EndGamePanel();
        }
    }

    private void TabChanged()
    {
        _mouseDrag.Cancel();
        _confirm = null;
        // the stacks shown go with the tab: the picked chest is read again when the Chests tab shows it, once
        _chestView.PickChanged(Environment.TickCount64);
        StopRename();
        if (_tab == ChestsTab)
        {
            _searchKeys = _focusSearchKeys = false;
            _focusChestRow = true;
        }
        else _jumpTo = "stock";
    }

    // Before the first reading: what the Flame is doing, and the way to read it again.
    private void DrawUnread(UiDraw ui, UiKit k, UiRect book, UiRect list, UiRect foot)
    {
        k.BookHead(book, "Stored items");
        var pending = _pending is not null;
        if (k.EmptyState(list, pending ? "Reading the Flame…" : "The ledger has not been read.",
                pending ? "The bound chests answer in a moment." : "Read it to list what its bound chests hold.",
                pending ? null : "Read ledger##ledger.read.empty"))
            Send(LedgerAction.Read);
        var mid = k.BookFoot(foot, null);
        if (LedgerLook.FootButton(k, foot.X + foot.Width, mid, "Read ledger###ledger.refresh", !pending, out _)) Send(LedgerAction.Read);
    }

    /// <summary>The foot's Refresh (Read ledger before the first reading) at the right end; answers its left edge.</summary>
    private float RefreshButton(UiKit k, UiRect foot, float mid)
    {
        if (LedgerLook.FootButton(k, foot.X + foot.Width, mid, _ready ? "Refresh###ledger.refresh" : "Read ledger###ledger.refresh",
                _pending is null, out var left))
            Send(LedgerAction.Read);
        _ = k.Draw.InfoTip("Read the bound chests and your backpack again.");
        return left;
    }

    private void DrawInspector(UiDraw ui, UiKit k, UiRect info)
    {
        k.At(info.X, info.Y);
        if (!ui.BeginGamePanel("##ledger.info", UiPanelStyle.Framed, info.Width / k.Scale, info.Height / k.Scale)) return;
        try
        {
            if (!_ready || _tab == ItemsTab) ItemsInspector(ui, k, info);
            else if (_showLinkTargets) LinkTargetsInspector(ui, k, info);
            else if (_showNearby) NearbyInspector(ui, k, info);
            else ChestsInspector(ui, k, info);
        }
        finally
        {
            ui.EndGamePanel();
        }
    }

    // ---- the window's foot: the ledger's message on the left, the hint bar on the right ----

    // Chest: a bound chest's stacks are shown (0.8.1). Carry: a controller carries a backpack stack (0.8.2).
    internal enum PageMode { Reading, Items, Letters, Chests, Nearby, Chest, Carry }

    private PageMode Mode => !_ready ? PageMode.Reading
        : _tab == ItemsTab ? (_searchKeys ? PageMode.Letters : _carry is not null ? PageMode.Carry : PageMode.Items)
        : _showNearby || _showLinkTargets ? PageMode.Nearby
        : _renaming == Guid.Empty && ShownChest() is { TooLarge: false } ? PageMode.Chest : PageMode.Chests;

    // concurrent: the screen reads it on the render thread only, but tests ask for hints in parallel (a plain dictionary
    // written by two threads at once can corrupt itself and hang a reader)
    private static readonly ConcurrentDictionary<(PageMode, bool, bool, bool), UiHint[]> HintSets = new();

    /// <summary>The hints of a view for the device the player uses (made once each: the hint bar wants the same list every
    /// frame). <paramref name="steps"/>: Back steps out of a view rather than closing the ledger. <paramref name="compact"/>:
    /// the few that leave room for the ledger's message in a narrow window (the gestures are in the inspector too).</summary>
    internal static UiHint[] HintsFor(PageMode mode, bool pad, bool steps, bool compact = false)
    {
        if (HintSets.TryGetValue((mode, pad, steps, compact), out var hints)) return hints;
        // B steps out of a view first (Back); Esc always closes a Kiln screen, so the keyboard's legend says Close
        var back = new UiHint(UiHintAction.Back, steps && pad ? "Back" : "Close");
        hints = (mode, pad, compact) switch
        {
            (PageMode.Items, true, false) =>
            [
                new(UiHintAction.Previous, ""), new(UiHintAction.Next, "Storage / backpack"), new(UiHintAction.Alt, "Move"),
                new(UiHintAction.Search, "Split"), new(UiHintAction.Confirm, "Pick"), back
            ],
            (PageMode.Items, true, true) => [new(UiHintAction.Alt, "Move"), new(UiHintAction.Search, "Split"), back],
            (PageMode.Items, false, false) =>
            [
                new(UiHintAction.Alt, "Whole stack", "Shift"), new(UiHintAction.Alt, "Choose amount", "Ctrl"),
                new(UiHintAction.Search, "Search"), back
            ],
            (PageMode.Items, false, true) => [new(UiHintAction.Search, "Search"), back],
            (PageMode.Letters, _, _) => [new(UiHintAction.Confirm, "Add letter"), back],
            (PageMode.Carry, _, _) => [new(UiHintAction.Confirm, "Put here"), new(UiHintAction.Back, pad ? "Let go" : "Close")],
            (PageMode.Chest, true, false) => [new(UiHintAction.Confirm, "Take one"), new(UiHintAction.Alt, "Take stack"), back],
            (PageMode.Chest, false, false) => [new(UiHintAction.Confirm, "Take one"), new(UiHintAction.Alt, "Take stack", "Shift"), back],
            (PageMode.Chest, _, true) => [new(UiHintAction.Alt, "Take stack", pad ? null : "Shift"), back],
            _ => [new(UiHintAction.Confirm, "Choose"), back]
        };
        // the first made stays, so every caller gets the same list
        return HintSets.GetOrAdd((mode, pad, steps, compact), hints);
    }

    /// <summary>The foot's message: its text, and a badge with words for a request on its way, a warning or an old reading
    /// (none for a plain message).</summary>
    internal readonly record struct StatusLine(string Text, string? Badge, UiTone Tone);

    internal static StatusLine Status(string message, bool warning, bool stale, string? pending)
    {
        if (pending is not null) return new(pending, "Working", UiTone.Info);
        if (stale) return new(message.Length == 0 ? "Last available reading. Refresh to read the chests again." : message, "Last reading", UiTone.Warn);
        if (message.Length == 0) return new("", null, UiTone.Neutral);
        return warning ? new(message, "Warning", UiTone.Warn) : new(message, null, UiTone.Neutral);
    }

    private void DrawFoot(UiDraw ui, UiKit k, UiRect strip)
    {
        var line = Status(_message, _warn, _stale && _pending is null, _pending is { } pending ? PendingText(pending) : null);
        var pad = UiWidgets.Input.Device == UiInputDevice.Gamepad;
        var hints = HintsFor(Mode, pad, BackSteps);
        float want = line.Text.Length == 0 ? 0 : Math.Min(k.Measure(line.Text, GameTextStyle.UiControl, 21).Width, k.U(560))
            + (line.Badge is { } b0 ? LedgerLook.BadgeWidth(k, b0) + k.U(12) : 0);
        if (want > 0 && strip.Width - ui.MeasureHintBar(hints).Width - k.U(40) < want) hints = HintsFor(Mode, pad, BackSteps, compact: true);
        ui.PlaceNextWidget(strip.X, strip.Y, strip.X + strip.Width, strip.Y + strip.Height);
        var clicked = ui.HintBar(hints);
        if (clicked >= 0 && clicked < hints.Length && HasTopScreen())
        {
            // as the key does: B steps back, Esc closes; on a controller the Y hint is Split, not the search
            if (hints[clicked].Action == UiHintAction.Back)
            {
                if (pad) Back(ui);
                else ui.CloseScreen();
            }
            else if (hints[clicked].Action == UiHintAction.Search && !pad && _tab == ItemsTab) _focusSearch = true;
        }

        if (line.Text.Length == 0) return;
        float x = strip.X + k.U(10), cy = strip.Y + strip.Height / 2, room = strip.Width - ui.MeasureHintBar(hints).Width - k.U(50);
        if (line.Badge is { } badge)
        {
            var bw = LedgerLook.BadgeWidth(k, badge);
            k.Badge(x + bw, cy, badge, line.Tone);
            x += bw + k.U(12);
            room -= bw + k.U(12);
        }
        var shown = k.Fit(line.Text, GameTextStyle.UiControl, 21, Math.Max(k.U(40), room));
        var (tw, th) = k.Measure(shown, GameTextStyle.UiControl, 21);
        k.Text(x, cy - th / 2, shown, GameTextStyle.UiControl, 21, line.Tone == UiTone.Warn ? UiToken.Warn : UiToken.Sub);
        // a cut message shows whole while the pointer rests on it
        if (shown != line.Text && ui.Pointer is { } p && p.X >= x && p.X <= x + tw && p.Y >= cy - th && p.Y <= cy + th)
            k.Tip(x, cy - th - k.U(40), line.Text, strip.X + strip.Width);
    }

    private static string PendingText(Pending command) => command.Action switch
    {
        LedgerAction.ScanNearby => "Finding chests…",
        LedgerAction.BindNearby or LedgerAction.BindAllNearby => "Binding chests…",
        LedgerAction.Unbind => "Unbinding chest…",
        LedgerAction.UnbindAll => "Unbinding all chests…",
        LedgerAction.Rename => "Renaming chest…",
        LedgerAction.TakeBack => "Taking back ledger items…",
        LedgerAction.TakeChest => "Moving items to your backpack…",
        LedgerAction.QuickStack => "Depositing matching items…",
        LedgerAction.AuthorizeBase => "Authorizing this base…",
        LedgerAction.PrepareLink => "Preparing cross-base link…",
        LedgerAction.ScanLinkTargets => "Finding link targets…",
        LedgerAction.LinkBase => "Linking base…",
        LedgerAction.UnlinkBase => "Removing base link…",
        null when command.ItemAction == LedgerItemAction.TakeFromChest => "Taking from the chest…",
        null when command.IsWithdrawal => "Withdrawing items…",
        null => "Depositing items…",
        _ => "Reading the Flame…"
    };

    internal static string Plural(long count, string one, string many) => count == 1 ? $"1 {one}" : $"{count:N0} {many}";

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            DisposeRange();
        }
        Client.Tick -= Tick;
        _cancelKey?.Dispose();
        _splitScreen?.Dispose();
        _screen?.Dispose();
    }
}
