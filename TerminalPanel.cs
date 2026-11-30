using Kiln;

namespace KilnStorageTerminal;

internal sealed partial class TerminalPanel(Func<LedgerRequest, bool> request, Func<LedgerRangeRequest, bool> requestRange,
    Func<LedgerItemRequest, bool> transfer, Func<bool> particlesVisible, Action toggleParticles) : IDisposable
{
    private static readonly Color Gold = new(233, 211, 162);
    private static readonly Color Brass = new(153, 125, 79);
    private static readonly Color Slate = new(27, 34, 41, 253);
    private static readonly Color Slot = new(57, 64, 74, 246);
    private static readonly Color Chosen = new(101, 83, 54, 255);
    private static readonly Color Pale = new(226, 223, 212);
    private static readonly Color Warning = new(248, 189, 150);
    private static readonly Color Ember = new(122, 58, 38, 255);
    private static readonly Color EmberHover = new(156, 74, 46, 255);
    private static readonly Color CountBackground = new(13, 16, 21, 230);
    private readonly object _gate = new();
    private UiScreen? _screen;
    private KeyListener? _cancelKey;
    private static readonly uint CancelFace = KeyChord.Parse("Pad:B").VirtualKey;
    private int _faceBackPressed;
    private UiTheme? _theme;
    private UiImage? _seal;
    private EntityId _ledger;
    private uint _world;
    private uint _number;
    private long _sentAt;
    private sealed record Pending(uint Number, LedgerAction? Action, LedgerItemAction? ItemAction = null)
    {
        internal bool IsTransfer => ItemAction is not null || Action is LedgerAction.TakeChest or LedgerAction.QuickStack;
        internal bool IsWithdrawal => ItemAction == LedgerItemAction.Withdraw || Action is LedgerAction.TakeChest or LedgerAction.TakeBack;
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
    private int _relays;
    private PageCounts _pages;
    private string _message = "";
    private bool _warn;
    private string _filter = "";
    private NamedStock[] _items = [];
    private NamedStock[] _filtered = [];
    private BindingRow[] _bindings = [];
    private NearbyRow[] _nearby = [];
    private bool _showNearby;
    private readonly TerminalGridScroll _stockScroll = new();
    private readonly TerminalGridScroll _bagScroll = new();
    private bool _scrollChestsToTop;
    private NamedStock? _selected;
    private (Guid Chest, LedgerAction Action)? _confirm;
    private long _confirmAt;
    // The host's rules, from its last reading.
    private int _limit = LedgerRules.DefaultBindings;
    private int _reach = LedgerRules.DefaultChestReach;
    // Unbind all asks for a second press within this window; a press in its first moments does not count.
    internal const long UnbindAllWindowMs = 6000;
    internal const long UnbindAllArmMs = 450;

    /// <summary>A stock row: <see cref="Id"/> is the item moves use, <see cref="Face"/> (0: the item itself) the item the
    /// game shows for it, whose name and icon the ledger shows.</summary>
    internal sealed record NamedStock(string Name, uint Id, long Count, uint Face = 0)
    {
        internal string Key { get; } = $"0x{Id:x8}";
        internal ItemId Icon => new(Face == 0 ? Id : Face);
    }

    /// <summary>The name players see: the game's text on a client, else Kiln's name chain (never a debug name).</summary>
    internal static string ItemName(ItemId item)
    {
        try
        {
            if (Items.DisplayName(item) is { Length: > 0 } name) return name;
            if (Items.Get(item) is { } info) return info.DisplayName;
        }
        catch (KilnUnavailableException) { }
        return $"Item {item.Value:x8}";
    }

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
        var look = new UiThemeSpec
        {
            Base = UiStyle.Game,
            Roles = new()
            {
                [UiThemeRole.Text] = Pale,
                [UiThemeRole.TextMuted] = new(166, 169, 170),
                [UiThemeRole.WindowBackground] = new(10, 14, 19, 206),
                [UiThemeRole.PanelBackground] = Slate,
                [UiThemeRole.FrameBackground] = new(43, 51, 62),
                [UiThemeRole.Border] = Brass,
                [UiThemeRole.Accent] = Gold,
                [UiThemeRole.Button] = new(60, 69, 84),
                [UiThemeRole.Header] = new(76, 81, 90),
                [UiThemeRole.Warning] = Warning
            }
        };
        _theme = Ui.Themes.Define("flamebound-ledger", look);
        _splitTheme = Ui.Themes.Define("flamebound-ledger-split", look with { Background = .62f });
        _seal = Ui.LoadImage("assets/icons/flamebound-ledger.png");
        _screen = Ui.Screen("Flamebound Ledger", Draw, new()
        {
            FullScreen = true, DimBackground = false, Style = UiStyle.Game, Theme = _theme
        });
        _splitScreen = Ui.Screen("Split stack", DrawSplit, new()
        {
            FullScreen = true, DimBackground = false, Style = UiStyle.Game, Theme = _splitTheme
        });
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

    private void Back(UiDraw ui)
    {
        _mouseDrag.Cancel();
        if (_confirm is not null) _confirm = null;
        else if (_searchKeys)
        {
            _searchKeys = _focusSearchKeys = false;
            _jumpTo = "stock";
        }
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
        _pending = null;
        _confirm = null;
        _limit = LedgerRules.DefaultBindings;
        _reach = LedgerRules.DefaultChestReach;
        _relays = 0;
        _pages = default;
        _selected = null;
        _message = _filter = "";
        _warn = false;
        _items = _filtered = [];
        ResetInventory();
        _bindings = [];
        _nearby = [];
        _stockScroll.ResetTop();
        _bagScroll.ResetTop();
        _scrollChestsToTop = true;
    }

    private void Send(LedgerAction action, EntityId chest = default, Guid binding = default)
    {
        if (_pending is not null || _splitScreen?.IsOpen == true) return;
        var outgoing = new LedgerRequest(++_number, action, _ledger, chest, binding);
        Dispatch(new(outgoing.Number, action), () => request(outgoing));
    }

    private void SendItem(LedgerItemRequest outgoing)
    {
        if (_splitScreen?.IsOpen == true) return;
        Dispatch(new(outgoing.Number, null, outgoing.Action), () => transfer(outgoing));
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
        if (command.Action != LedgerAction.ScanNearby)
        {
            _stale = _ready;
            CloseNearby();
        }
        SetMessage(command.IsTransfer
            ? "Transfer result unknown. Check your backpack and refresh before trying again."
            : "The Flame fell silent. Try again.", warning: true);
        if (command.IsTransfer && _screen?.IsOpen != true) Hud.Toast(_message, ToastKind.Warning, 5);
    }

    private void CloseNearby()
    {
        if (_showNearby) _scrollChestsToTop = true;
        _showNearby = false;
        _nearby = [];
    }

    public void Receive(StockSnapshot snapshot)
    {
        bool hasStock = StockSnapshot.HasRows(snapshot.Status) || snapshot.Status == StockStatus.TooLarge;
        NamedStock[]? named = null;
        if (hasStock)
        {
            lock (_gate)
                if (!IsCurrentReading(snapshot.Number)) return;

            // Name resolution and sorting can touch all 4,096 rows. Keep the draw lock free until ready to apply.
            named = snapshot.Rows.Select(row => new NamedStock(ItemName(row.Face), row.Item.Value, row.Count, row.Shown.Value))
                .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(row => row.Id).ToArray();
        }

        lock (_gate)
        {
            if (!IsCurrentReading(snapshot.Number)) return;
            var pending = _pending!;
            _pending = null;
            if (snapshot.Status is StockStatus.Nearby or StockStatus.NoPages or StockStatus.PageRoom or StockStatus.PageSlot ||
                pending.ChangesPages && snapshot.Status is StockStatus.OpenOrdinaryChest or StockStatus.Full or StockStatus.MoveRefused)
                _pages = snapshot.Pages;
            _reach = snapshot.Reach;
            if (snapshot.Status == StockStatus.Nearby)
            {
                _showNearby = true;
                _nearby = snapshot.Candidates;
                _relays = snapshot.Relays;
                _scrollChestsToTop = true;
                return;
            }

            if (named is null)
            {
                Refused(pending, snapshot.Status, snapshot.Moved, snapshot.Skipped);
                return;
            }

            bool warn = snapshot.Status == StockStatus.NoMove;
            var message = snapshot.Status switch
            {
                _ when pending.Action == LedgerAction.TakeBack => snapshot.Moved > 0
                    ? $"{snapshot.Moved:N0} {(snapshot.Moved == 1 ? "item" : "items")} returned from the ledger to your backpack."
                    : "Nothing was returned. Make room in your backpack and try again.",
                StockStatus.UnboundAll => UnbindAllMessage(snapshot.Bound, snapshot.Moved, snapshot.Skipped, ref warn),
                _ when snapshot.Moved > 0 => TransferMessage(pending, snapshot.Moved),
                StockStatus.Unbound => UnbindMessage(snapshot.Refund, ref warn),
                StockStatus.NoMove when pending.Action == LedgerAction.QuickStack =>
                    "No items deposited. The chest needs matching stacks with room.",
                StockStatus.NoMove when pending.ItemAction == LedgerItemAction.DepositToEmpty =>
                    "There’s no empty slot in the bound chests in reach.",
                StockStatus.NoMove when pending.ItemAction == LedgerItemAction.Deposit =>
                    "Nothing deposited. Refresh to check your slot and available chest space.",
                StockStatus.NoMove => "No items taken. The chest may be empty or your backpack full.",
                _ when pending.Action is LedgerAction.BindNearby or LedgerAction.BindAllNearby =>
                    BindMessage(snapshot.Bound, snapshot.Skipped, ref warn),
                _ => ""
            };
            SetMessage(message, warning: warn);
            if (pending.IsTransfer && _screen?.IsOpen != true && message.Length > 0)
                Hud.Toast(message, snapshot.Moved > 0 ? ToastKind.Success : ToastKind.Info, 5);

            _ready = true;
            _canBind = snapshot.CanBind;
            _limit = snapshot.Limit;
            _pages = snapshot.Pages;
            AcceptReading(snapshot.Number);
            _stale = false;
            _oversized = snapshot.Status == StockStatus.TooLarge;
            CloseNearby();
            _relays = snapshot.Relays;
            _bindings = snapshot.Bindings;
            _items = named;
            _filtered = Search(_items, _filter);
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
        return $"{text} {skipped:N0} {(skipped == 1 ? "chest was" : "chests were")} skipped: not enough Ledger Pages.";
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
        }
        else if (status == StockStatus.OpenOrdinaryChest)
        {
            CloseNearby();
            _stale = _ready && command.IsTransfer;
        }
        else if (action is LedgerAction.BindNearby or LedgerAction.BindAllNearby && status != StockStatus.Busy)
        {
            CloseNearby();
        }

        if (status is not (StockStatus.Busy or StockStatus.BackpackRoom) &&
            (action == LedgerAction.Read || command.ItemAction is not null))
        {
            _stale = _ready;
            CloseNearby();
        }

        var message = status switch
        {
            StockStatus.MoveRefused => "The game refused that transfer. Refresh the ledger to check the current slots.",
            StockStatus.Busy => "Give the Flame a moment, then try again.",
            StockStatus.BackpackRoom => "That backpack slot can’t hold the chosen quantity.",
            StockStatus.OpenLedger => "Return to the ledger and read it again.",
            StockStatus.OutsideBase => "The ledger answers within its Flame Altar’s grounds.",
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
            _ => command.IsTransfer ? "Transfers are unavailable right now." : "The Flame could not complete that reading."
        };
        SetMessage(moved > 0 ? $"{TransferMessage(command, moved)} {message}" : message, warning: true);
        if (command.IsTransfer && _screen?.IsOpen != true) Hud.Toast(_message, ToastKind.Warning, 5);
    }

    internal static NamedStock[] Search(NamedStock[] stock, string filter)
    {
        var term = filter.Trim();
        return term.Length == 0 ? stock : stock.Where(row =>
            row.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
            row.Key.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private void Draw(UiDraw ui)
    {
        lock (_gate)
        {
            if (_disposed || _world != Client.ClientWorldSession || !Client.InGame)
            {
                ui.CloseScreen();
                return;
            }
            bool cancel = _splitScreen?.IsOpen != true && Interlocked.Exchange(ref _faceBackPressed, 0) != 0;
            if ((cancel || ui.KeyPressed(UiKey.GamepadBack)) && HasTopScreen())
            {
                Back(ui);
                return;
            }
            if (!ui.HasLayout)
            {
                ui.TextWrapped("The ledger needs Kiln’s fullscreen layout support.");
                if (ui.Button("Close")) ui.CloseScreen();
                return;
            }

            float scale = Math.Min(ui.Scale, Math.Min(ui.Width / 550, ui.Height / 550));
            var reading = CanMoveItem && HasTopScreen() ? _readingNumber : null;
            _mouseDrag.Update(ui.Pointer, ui.ButtonHeld(), reading, Math.Max(3, 4 * scale));
            float width = Math.Min(1180 * scale, ui.Width * .94f);
            float height = Math.Min(770 * scale, ui.Height * .91f);
            var screen = ui.Cursor;
            ui.SetCursor((ui.Width - width) / 2, (ui.Height - height) / 2);
            using var bodyFont = ui.FontSize(16 * scale / ui.Scale);
            using var bg = ui.PushColor(UiColorSlot.ChildBg, Slate);
            using var padding = ui.PushVar(UiStyleVar.WindowPadding, 16 * scale, 13 * scale);
            using var spacing = ui.PushVar(UiStyleVar.ItemSpacing, 9 * scale, 7 * scale);
            using var border = ui.PushVar(UiStyleVar.ChildBorderSize, Math.Max(1, scale));
            if (ui.BeginChild("ledger-frame", width, height, UiChildFlags.Border | UiChildFlags.NavFlattened,
                    UiWindowFlags.NoScrollbar | UiWindowFlags.NoScrollWithMouse))
                DrawFrame(ui, scale);
            ui.EndChild();
            DrawMouseDragPreview(ui, screen, scale);
            _mouseDrag.FinishFrame();
        }
    }

    private void DrawFrame(UiDraw ui, float scale)
    {
        var header = ui.Cursor;
        var titleX = header.X;
        if (_seal is { } seal)
        {
            ui.ImageTrimmed(seal, 44 * scale, 44 * scale);
            titleX += 55 * scale;
        }
        ui.SetCursor(titleX, header.Y + 7 * scale);
        using (ui.Font(UiFont.GameBold))
        using (ui.FontSize(25 * scale / ui.Scale))
            ui.Text(Gold, "FLAMEBOUND LEDGER");
        ui.SetCursor(header.X + header.AvailWidth - 70 * scale, header.Y + 5 * scale);
        if (ui.Button("Close", 70 * scale) && HasTopScreen())
        {
            ui.CloseScreen();
            return;
        }
        ui.SetCursor(header.X, header.Y + 48 * scale);
        ui.Separator();

        if (ActionButton(ui, _ready ? "Refresh" : "Read ledger", _pending is null)) Send(LedgerAction.Read);
        ui.SameLine();
        DrawRangeButton(ui);
        ui.SameLine();
        if (ui.Button(particlesVisible() ? "Hide particles###particles" : "Show particles###particles") && HasTopScreen())
            toggleParticles();
        var status = _pending is { } pending ? PendingText(pending) : _message;
        bool warning = _pending is null && _warn;
        if (_stale && _pending is null)
        {
            status = status.Length == 0 ? "Last available reading." : $"Last reading. {status}";
            warning = true;
        }
        // Leave feedback the same space before, during and after a request.
        if (ui.BeginChild("ledger-feedback", 0, 2 * ui.Cursor.FontSize + 3 * scale, UiChildFlags.None,
                UiWindowFlags.NoBackground | UiWindowFlags.NoScrollbar | UiWindowFlags.NoScrollWithMouse))
        {
            if (status.Length > 0)
            {
                using var tone = ui.PushColor(UiColorSlot.Text, warning ? Warning : Gold);
                ui.TextWrapped(status);
            }
        }
        ui.EndChild();
        if (!_ready) return;

        var width = ui.Cursor.AvailWidth;
        using var padding = ui.PushVar(UiStyleVar.WindowPadding, 12 * scale, 10 * scale);
        var noScroll = UiWindowFlags.NoScrollbar | UiWindowFlags.NoScrollWithMouse;
        if (width < 630 * scale)
        {
            if (!ui.BeginTabBar("ledger-compact")) return;
            if (ui.BeginTab("Contents"))
            {
                DrawInventoryWorkspace(ui, scale);
                ui.EndTab();
            }
            if (ui.BeginTab("Chests"))
            {
                _mouseDrag.Cancel();
                DrawChests(ui, scale);
                ui.EndTab();
            }
            ui.EndTabBar();
            return;
        }

        float sidebar = Math.Min(306 * scale, width * .37f);
        if (ui.BeginChild("contents", width - sidebar - 12 * scale, 0, UiChildFlags.Border | UiChildFlags.NavFlattened, noScroll))
            DrawInventoryWorkspace(ui, scale);
        ui.EndChild();
        ui.SameLine(0, 12 * scale);
        if (ui.BeginChild("chests", sidebar, 0, UiChildFlags.Border | UiChildFlags.NavFlattened, noScroll))
            DrawChests(ui, scale);
        ui.EndChild();
    }

    private static string PendingText(Pending command) => command.Action switch
    {
        LedgerAction.ScanNearby => "Finding chests…",
        LedgerAction.BindNearby or LedgerAction.BindAllNearby => "Binding chests…",
        LedgerAction.Unbind => "Unbinding chest…",
        LedgerAction.UnbindAll => "Unbinding all chests…",
        LedgerAction.TakeBack => "Taking back ledger items…",
        LedgerAction.TakeChest => "Moving items to your backpack…",
        LedgerAction.QuickStack => "Depositing matching items…",
        null when command.IsWithdrawal => "Withdrawing items…",
        null => "Depositing items…",
        _ => "Reading the Flame…"
    };

    private static bool ActionButton(UiDraw ui, string label, bool enabled, bool small = false)
    {
        if (enabled) return small ? ui.SmallButton(label) : ui.Button(label);

        using var text = ui.PushColor(UiColorSlot.Text, ui.Palette.TextMuted);
        using var fill = ui.PushColor(UiColorSlot.Button, Slate);
        using var hover = ui.PushColor(UiColorSlot.ButtonHovered, Slate);
        using var active = ui.PushColor(UiColorSlot.ButtonActive, Slate);
        _ = small ? ui.SmallButton(label) : ui.Button(label);
        return false;
    }

    private void DrawContents(UiDraw ui, float scale)
    {
        using (ui.Font(UiFont.GameBold)) ui.Text(Gold, "Contents");
        if (_oversized)
        {
            ui.TextWrapped("There are too many item types to display in one reading. Unbind a chest to narrow the list.");
            return;
        }

        ui.SameLine();
        ui.TextDisabled($"{_filtered.Length:N0} {(_filtered.Length == 1 ? "item type" : "item types")}");
        DrawSearchBar(ui, scale);

        if (_filtered.Length == 0)
        {
            var empty = _filter.Trim().Length != 0 ? "No matching items."
                : _bindings.Length == 0 ? "Bind a chest to add its contents."
                : _bindings.Any(chest => chest.Present) ? "The chests in reach are empty."
                : _bindings.All(chest => chest.Missing) ? "The bound chests are missing. Unbind them to get their Ledger Pages back."
                : "The bound chests are out of reach.";
            ui.TextWrapped(empty);
            return;
        }

        var caption = _focusedStock.Length > 0 ? _focusedStock : _selected is { } selected
            ? $"{selected.Name}  ·  {selected.Count:N0}" : "Select an item to withdraw.";
        DrawInventoryCaption(ui, caption);
        _focusedStock = "";

        if (ui.BeginChild("item-slots", 0, 0, UiChildFlags.NavFlattened, UiWindowFlags.AlwaysVerticalScrollbar))
            DrawGrid(ui, scale, _filtered.Length, 70, "stock", _stockScroll, i => _filtered[i].Id,
                (i, x, y, side) => DrawSlot(ui, _filtered[i], x, y, side, scale));
        ui.EndChild();
    }

    private void DrawInventoryCaption(UiDraw ui, string caption)
    {
        var width = ui.Cursor.AvailWidth;
        var singleLine = caption.Replace('\r', ' ').Replace('\n', ' ');
        ui.TextDisabled(singleLine);
        if (_mouseDrag.Dragging is null && ui.ItemHovered && ui.MeasureText(singleLine).Width > width) ui.Tooltip(caption);
    }

    private void DrawGrid(UiDraw ui, float scale, int count, int cellSize, string pane, TerminalGridScroll scroll,
        Func<int, ulong> keyAt, Action<int, float, float, float> drawSlot)
    {
        var origin = ui.Cursor;
        if (count <= 0 || origin.AvailWidth <= 0 || origin.WindowHeight <= 0) return;

        float gap = Math.Max(1, MathF.Round(7 * scale));
        float preferred = cellSize * scale;
        int columns = Math.Max(1, (int)MathF.Ceiling((origin.AvailWidth + gap) / (preferred + gap)));
        float side = Math.Max(1, MathF.Floor((origin.AvailWidth + gap) / columns - gap));
        float pitch = side + gap;
        int rows = (count + columns - 1) / columns;
        var target = scroll.ScrollTarget(count, columns, pitch, keyAt);
        var scrollMax = Math.Max(0, rows * pitch - gap - origin.WindowHeight);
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
        scroll.Remember(count, columns, pitch, visibleScroll, keyAt);

        // ImGui reports the cursor in unscrolled window coordinates, and scroll and height separately.
        // Apply a pending scroll to the drawing immediately; the native scrollbar adopts it next frame.
        int topRow = (int)MathF.Floor(visibleScroll / pitch);
        int first = Math.Clamp(topRow - 1, 0, rows - 1);
        int end = Math.Min(rows, (int)MathF.Ceiling((visibleScroll + origin.WindowHeight) / pitch) + 1);
        for (int row = first; row < end; row++)
        {
            var y = origin.Y + row * pitch + origin.ScrollY - visibleScroll;
            for (int column = 0; column < columns; column++)
            {
                int index = row * columns + column;
                if (index >= count) break;
                if (_jumpTo == pane && row == Math.Clamp(topRow, first, end - 1) && HasTopScreen())
                {
                    ui.FocusKeyboardHere();
                    _jumpTo = null;
                }
                drawSlot(index, origin.X + column * pitch, y, side);
            }
        }
        ui.SetCursor(origin.X, origin.Y + rows * pitch - gap - 1);
        ui.Space(1, 1);
    }

    private void DrawSlot(UiDraw ui, NamedStock item, float x, float y, float side, float scale)
    {
        ui.SetCursor(x, y);
        using var id = ui.Id(item.Key);
        using var fill = ui.PushColor(UiColorSlot.Button, _selected?.Id == item.Id ? Chosen : Slot);
        using var edge = ui.PushVar(UiStyleVar.FrameBorderSize, Math.Max(1, scale));
        if (ui.Button("##stock-item", side, side) && _mouseDrag.Dragging is null) SelectStock(item);
        var rect = ui.LastItem;
        HandleStockSlot(ui, item, rect);
        if (!rect.Visible) return;
        if (rect.Hovered && _mouseDrag.Dragging is null)
            ui.Tooltip($"{item.Name}\n{item.Count:N0} in bound chests" + TransferShortcuts);

        DrawSlotArt(ui, item.Icon, item.Count, rect, x, y, side, scale);
        if (_mouseDrag.Dragging?.Stock?.Id == item.Id) DimLiftedSlot(ui, rect, scale);
    }

    private static void DrawSlotArt(UiDraw ui, ItemId item, long quantity, UiItem rect,
        float x, float y, float side, float scale)
    {
        float inset = 6 * scale;
        float art = Math.Max(1, side - 2 * inset);
        ui.SetCursor(x + inset, y + inset);
        ui.ItemIconTrimmed(item, art);

        DrawQuantity(ui, TerminalInventoryDrag.Area.Of(rect), quantity.ToString("N0"), scale, quantity);
    }

    private static void DrawQuantity(UiDraw ui, TerminalInventoryDrag.Area bounds, string count, float scale,
        long? quantity = null)
    {
        float font = 13 * scale;
        float textWidth = ui.MeasureText(count, font).Width;
        float available = Math.Max(1, bounds.Right - bounds.Left - 10 * scale);
        if (quantity is { } n && textWidth > available)
        {
            count = n.ToString("0.##e+0");
            textWidth = ui.MeasureText(count, font).Width;
        }
        if (textWidth > available)
        {
            font *= available / textWidth;
            textWidth = available;
        }
        float right = bounds.Right - 3 * scale;
        float bottom = bounds.Bottom - 3 * scale;
        float left = Math.Max(bounds.Left + 2 * scale, right - textWidth - 5 * scale);
        float top = bottom - font - 3 * scale;
        ui.DrawRect(UiLayer.Window, left, top, right, bottom, CountBackground, 2 * scale);
        ui.DrawText(UiLayer.Window, left + 2 * scale, top + scale, count, Pale, font);
    }

    private void DrawChests(UiDraw ui, float scale)
    {
        var idle = _pending is null;
        if (_showNearby)
        {
            using (ui.Font(UiFont.GameBold)) ui.Text(Gold, "Chests in reach");
            if (ActionButton(ui, "Back", idle)) CloseNearby();
            ui.SameLine();
            if (ActionButton(ui, "Scan again", idle && _canBind)) Send(LedgerAction.ScanNearby);
            if (!_showNearby) return;
            if (_nearby.Length == 0)
            {
                ui.TextWrapped("No unbound chests in reach. Connect a Flame Relay to extend it.");
                return;
            }
            int pages = BindablePages;
            ui.TextWrapped(pages > 0
                ? $"Each binding uses one Ledger Page. You have {pages:N0} to bind with."
                : "Each binding uses one Ledger Page. Craft pages from Paper and Wax at the Alchemist.");
            if (_nearby.Length > 1)
            {
                int able = Math.Min(pages, _nearby.Length);
                var label = able >= _nearby.Length ? $"Bind all {_nearby.Length} shown" : $"Bind {able} of {_nearby.Length} shown";
                if (ActionButton(ui, label + "###bind-all", idle && able > 0)) Send(LedgerAction.BindAllNearby);
                if (_mouseDrag.Dragging is null && able < _nearby.Length)
                    ui.Tooltip("Chests are bound in the order shown while your Ledger Pages last.");
            }
        }
        else
        {
            using (ui.Font(UiFont.GameBold)) ui.Text(Gold, "Bound chests");
            int missing = _bindings.Count(row => row.Missing);
            ui.TextDisabled($"{_bindings.Count(row => row.Present):N0} of {_bindings.Length:N0} in reach" +
                (missing > 0 ? $", {missing:N0} missing" : "") + $"  ·  limit {_limit:N0}");
            ui.TextDisabled($"{_relays:N0} connected {(_relays == 1 ? "relay" : "relays")}");
            if (_canBind) DrawPages(ui, idle);
            bool room = _bindings.Length < _limit;
            if (_canBind && room && ActionButton(ui, "Find chests", idle && !_stale))
                Send(LedgerAction.ScanNearby);
            if (_canBind && _bindings.Length > 0) DrawUnbindAll(ui, scale, idle && !_stale);
            if (_bindings.Length == 0)
            {
                ui.TextWrapped($"The Flame can read chests within {_reach} m of this ledger or a connected Flame Relay.");
                return;
            }
        }

        if (ui.BeginChild("chest-list", 0, 0, UiChildFlags.NavFlattened))
        {
            if (_scrollChestsToTop)
            {
                var origin = ui.Cursor;
                ui.Space(0, 0);
                ui.ScrollHere(0);
                ui.SetCursor(origin.X, origin.Y);
                _scrollChestsToTop = false;
            }
            if (_showNearby) DrawNearbyRows(ui);
            else DrawBoundRows(ui, scale);
        }
        ui.EndChild();
    }

    private void DrawNearbyRows(UiDraw ui)
    {
        foreach (var chest in _nearby)
        {
            using var id = ui.Id($"nearby-{chest.Entity.Value}");
            ui.Separator();
            ui.TextWrapped(chest.Name);
            ui.TextDisabled($"{chest.Distance / 10.0:0.#} m from ledger");
            if (ActionButton(ui, "Bind chest", _pending is null && _canBind && BindablePages > 0, small: true))
                Send(LedgerAction.BindNearby, chest.Entity);
        }
    }

    private void DrawBoundRows(UiDraw ui, float scale)
    {
        foreach (var chest in _bindings)
        {
            using var id = ui.Id(chest.Id.ToString());
            ui.Separator();
            ui.TextWrapped(chest.Name);
            if (chest.Missing)
            {
                using var tone = ui.PushColor(UiColorSlot.Text, Warning);
                ui.TextWrapped("Missing: picked up or destroyed");
            }
            else if (!chest.Present) ui.TextDisabled("Out of reach");
            if (!chest.Paid) ui.TextDisabled("Bound before Ledger Pages");
            bool actionable = _pending is null && !_stale;
            if (_confirm is { } confirmation && confirmation.Chest == chest.Id)
            {
                bool taking = confirmation.Action == LedgerAction.TakeChest;
                ui.TextWrapped(taking ? "Move all items that fit into your backpack?"
                    : chest.Paid ? "Remove this binding and return its Ledger Page to your backpack?"
                    : "Remove this binding? It was free, so no page returns.");
                if (ActionButton(ui, taking ? "Take all items" : "Unbind chest", actionable, small: true))
                    Send(confirmation.Action, binding: chest.Id);
                ui.SameLine();
                if (ui.SmallButton("Cancel")) _confirm = null;
                continue;
            }

            if (chest.Present)
            {
                bool fit = ui.Cursor.AvailWidth > 190 * scale;
                if (ActionButton(ui, "Quick stack", actionable, small: true))
                    Send(LedgerAction.QuickStack, binding: chest.Id);
                if (_mouseDrag.Dragging is null) ui.Tooltip("Deposit items that can stack with items in this chest.");
                if (fit) ui.SameLine();
                if (ActionButton(ui, "Take all", actionable, small: true))
                    _confirm = (chest.Id, LedgerAction.TakeChest);
            }
            if (_canBind && ActionButton(ui, "Unbind", actionable, small: true))
                _confirm = (chest.Id, LedgerAction.Unbind);
        }
    }

    // Two presses: the first arms it, showing what it does and a draining bar; a second within the window sends it.
    private void DrawUnbindAll(UiDraw ui, float scale, bool actionable)
    {
        long now = Environment.TickCount64;
        bool armed = _confirm is { Action: LedgerAction.UnbindAll } && now - _confirmAt < UnbindAllWindowMs;
        if (!armed)
        {
            if (_confirm is { Action: LedgerAction.UnbindAll }) _confirm = null;
            if (ActionButton(ui, "Unbind all###unbind-all", actionable, small: true))
            {
                _confirm = (Guid.Empty, LedgerAction.UnbindAll);
                _confirmAt = now;
            }
            if (_mouseDrag.Dragging is null)
                ui.Tooltip("Remove every binding of this ledger and get their Ledger Pages back. It asks once more first.");
            return;
        }

        int chests = _bindings.Length, pages = _bindings.Count(row => row.Paid);
        using (ui.PushColor(UiColorSlot.Text, Warning))
            ui.TextWrapped((chests == 1 ? "Unbind the one bound chest?" : $"Unbind all {chests:N0} chests?") + (pages switch
            {
                0 => " They were bound before Ledger Pages, so no page returns.",
                1 => " Its Ledger Page returns to your backpack.",
                _ => $" Their {pages:N0} Ledger Pages return to your backpack."
            }));
        bool ready = actionable && now - _confirmAt >= UnbindAllArmMs;
        bool confirmed;
        using (ui.PushColor(UiColorSlot.Button, Ember))
        using (ui.PushColor(UiColorSlot.ButtonHovered, EmberHover))
        using (ui.PushColor(UiColorSlot.ButtonActive, EmberHover))
            confirmed = ActionButton(ui, $"Unbind all {chests:N0}###unbind-all", ready, small: true);
        var button = ui.LastItem;
        // The bar drains over the window; it fills in while the second press is not taken yet.
        float left = button.MinX, width = button.MaxX - button.MinX;
        float share = ready ? 1 - (now - _confirmAt) / (float)UnbindAllWindowMs : (now - _confirmAt) / (float)UnbindAllArmMs;
        float bar = Math.Max(2, 2 * scale);
        ui.DrawRect(UiLayer.Window, left, button.MaxY - bar, left + width * Math.Clamp(share, 0, 1), button.MaxY,
            ready ? Warning : Brass, bar / 2);
        if (confirmed && ready) Send(LedgerAction.UnbindAll);
        ui.SameLine();
        if (ui.SmallButton("Cancel###unbind-all-cancel")) _confirm = null;
    }

    private int BindablePages => _pages.Carried + _pages.Spare;

    private void DrawPages(UiDraw ui, bool idle)
    {
        var line = $"Ledger Pages: {_pages.Carried:N0} in your backpack";
        if (_pages.Spare > 0) line += $", {_pages.Spare:N0} spare in the ledger";
        ui.TextDisabled(line);
        if (_mouseDrag.Dragging is null && ui.ItemHovered)
            ui.Tooltip("Binding a chest uses one Ledger Page. Unbinding returns it to your backpack.");
        if (_pages.Spare <= 0 && _pages.Stored <= 0) return;
        if (ActionButton(ui, "Take back", idle && !_stale, small: true)) Send(LedgerAction.TakeBack);
        if (_mouseDrag.Dragging is null)
            ui.Tooltip("Return spare Ledger Pages and anything else kept in the ledger to your backpack. Pages for bound chests stay.");
    }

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
        _seal?.Dispose();
        _splitTheme?.Dispose();
        _theme?.Dispose();
    }
}
