using Kiln;

namespace KilnStorageTerminal;

internal sealed partial class TerminalPanel
{
    private const string DefaultPadRangeKey = "Pad:LB+RB+Y";
    private readonly LedgerRangeOverlay _rangeOverlay = new();
    private KeyBinding? _rangeKey;
    private KeyBinding? _rangePadKey;
    private LedgerRangeRequest? _pendingRange;
    private LedgerRangeSnapshot? _lastRange;
    private uint _rangeNumber;
    private long _rangeSentAt;
    private long _rangeExpires;

    private void StartRange()
    {
        _rangeKey = KeyBindings.Register("kiln-storage-terminal.range", "Alt+L", ToggleRangeFromKey, "Toggle Ledger range");
        _rangePadKey = KeyBindings.Register("kiln-storage-terminal.range-pad", DefaultPadRangeKey, ToggleRangeFromKey,
            "Toggle Ledger range (controller)");
        EnableRangeKeys(false);
    }

    private void EnableRangeKeys(bool enabled)
    {
        if (_rangeKey is not null) _rangeKey.Enabled = enabled;
        if (_rangePadKey is not null) _rangePadKey.Enabled = enabled;
    }

    private void ClearRange()
    {
        _pendingRange = null;
        ClearRangePreview();
    }

    private void ClearRangePreview()
    {
        _lastRange = null;
        _rangeExpires = 0;
        _rangeOverlay.Hide();
        EnableRangeKeys(false);
    }

    private void TickRange(long now)
    {
        if (_pendingRange is not null && now - _rangeSentAt >= 8000)
        {
            _pendingRange = null;
            Hud.Toast("The range survey timed out. Open the ledger to try again.", ToastKind.Warning, 5);
        }
        if (_lastRange is null || now < _rangeExpires) return;

        bool wasVisible = _rangeOverlay.Visible;
        ClearRangePreview();
        if (wasVisible && _screen?.IsOpen != true)
            Hud.Toast("Range preview expired. Survey again at the ledger.", ToastKind.Info, 4);
    }

    /// <summary>The range button's words, whether it can act, and its tip.</summary>
    private (string Label, bool Enabled, string Tip) RangeAction()
    {
        bool available = Render.Available && Render.CameraAvailable;
        bool visible = _rangeOverlay.Visible;
        var label = visible ? "Hide range###ledger.range" : _pendingRange is not null ? "Surveying…###ledger.range" : "Show range###ledger.range";
        var tip = available ? $"Follow the {_reach} m chest and {LedgerReach.RelayRadius} m relay guides in the world for 45 seconds."
            : "World drawing is unavailable on this Kiln client.";
        return (label, visible || available && _ready && _pendingRange is null, tip);
    }

    private void RangeButton(UiDraw ui, float x0, float y0, float x1, float y1, UiButtonKind kind)
    {
        var (label, enabled, tip) = RangeAction();
        ui.PlaceNextWidget(x0, y0, x1, y1);
        if (ui.ActionButton(label, kind, new UiWidgetOptions { Disabled = !enabled }) && enabled && HasTopScreen())
        {
            if (_rangeOverlay.Visible) _rangeOverlay.Hide();
            else
            {
                RequestRange();
                ui.CloseScreen();
            }
        }
        _ = ui.InfoTip(tip);
    }

    /// <summary>Where the range guides are: in the world (seconds left), surveying, hidden with time left, or off.</summary>
    private (string Words, UiToken Ink) RangeGuides()
    {
        long left = (_rangeExpires - Environment.TickCount64 + 999) / 1000;
        return _rangeOverlay.Visible && left > 0 ? ($"Shown · {left} s", UiToken.Ok)
            : _pendingRange is not null ? ("Surveying", UiToken.Info)
            : _lastRange is not null && left > 0 ? ($"Hidden · {left} s left", UiToken.Sub)
            : ("Off", UiToken.Sub);
    }

    // The range row: the ledger's reach, its relays, the range guides and their keys, and the amber motes.
    private void RangeInspector(UiDraw ui, UiKit k, UiRect info)
    {
        float x0 = info.X + k.U(35), x1 = info.X + info.Width - k.U(35);
        var top = k.InspectorTop(info, LedgerLook.ReachIcon, "Ledger range",
            $"{_reach} m chest reach · {Plural(_relays, "relay hop", "relay hops")}");
        var bottom = k.InspectorFootBottom(info);
        var bh = k.U(k.Tokens.Metric(UiMetric.ButtonHeight));
        var (bx0, bx1, y) = LedgerLook.BeginBody(k, "##ledger.range", x0, x1, top, bottom - bh - k.U(16));
        y += k.Paragraph(bx0, y, bx1 - bx0,
            $"Show range draws the {_reach} m chest reach in amber and the {LedgerReach.RelayRadius} m relay hops in blue for 45 seconds. The survey shows up to 65 centers within 768 m. Distant links can still work outside this view.",
            GameTextStyle.UiBody, 24, UiToken.Sub, lineGap: 1.36f) + k.U(UiKit.SectionGapUnits);
        y = k.Divider(bx0, bx1, y, "Reach");
        y = k.Pair(bx0, bx1, y, "Chest reach", $"{_reach} m");
        y = k.Pair(bx0, bx1, y, "Relay link", $"{LedgerReach.RelayRadius} m");
        y = k.Pair(bx0, bx1, y, "Physical relay hops", _relays.ToString("N0", System.Globalization.CultureInfo.CurrentCulture));
        var (guides, ink) = RangeGuides();
        y = k.Pair(bx0, bx1, y, "Range guides", guides, ink);
        var keys = _rangeKey?.Key ?? KeyChord.None;
        if (!keys.IsNone) y = k.Pair(bx0, bx1, y, "Show or hide", keys.ToString());
        y = k.Divider(bx0, bx1, y + k.U(6), "Amber motes");
        k.At(bx0, y + k.U(10));
        bool motes = particlesVisible();
        if (ui.Toggle("Show the motes and relay light##ledger.particles", ref motes) && HasTopScreen()) toggleParticles();
        _ = ui.InfoTip("The motes drift from bound chests through the relays into the ledger. Your choice is kept in your Kiln profile.");
        y = Math.Max(ui.LastWidget.MaxY, y + k.U(10)) + k.U(8);
        LedgerLook.EndBody(k, bx0, bx1, y);

        var (label, _, _) = RangeAction();
        var w = LedgerLook.ButtonWidth(k, label, 170);
        RangeButton(ui, x1 - w, bottom - bh, x1, bottom, UiButtonKind.Primary);
    }

    private void RequestRange()
    {
        var outgoing = new LedgerRangeRequest(++_rangeNumber, _ledger);
        var session = _world;
        _pendingRange = outgoing;
        _rangeSentAt = Environment.TickCount64;
        Client.Post(() =>
        {
            lock (_gate)
            {
                if (_disposed || !Client.InGame || session != Client.ClientWorldSession || _pendingRange != outgoing) return;
                if (requestRange(outgoing)) return;
                _pendingRange = null;
                Hud.Toast("The ledger could not reach the host for a range survey.", ToastKind.Warning, 5);
            }
        });
    }

    internal void ReceiveRange(LedgerRangeSnapshot snapshot)
    {
        lock (_gate)
        {
            if (_disposed || !Client.InGame || _world != Client.ClientWorldSession ||
                _pendingRange is not { } pending || pending.Number != snapshot.Number) return;
            _pendingRange = null;
            if (snapshot.Status != StockStatus.Ready || snapshot.Centers.Length == 0)
            {
                ClearRange();
                var message = snapshot.Status switch
                {
                    StockStatus.Busy => "Give the Flame a moment, then survey again.",
                    StockStatus.AccessDenied => "You do not have access to survey this ledger.",
                    StockStatus.OutsideBase => "The range survey starts inside the ledger’s Flame Altar grounds.",
                    StockStatus.OpenLedger => "Open the ledger again before surveying its range.",
                    _ => "This ledger’s range survey is unavailable right now."
                };
                Hud.Toast(message, ToastKind.Warning, 5);
                return;
            }

            _lastRange = snapshot;
            _rangeExpires = Environment.TickCount64 + LedgerRangeOverlay.LifetimeMs;
            EnableRangeKeys(true);
            ShowRange(snapshot);
        }
    }

    private void ToggleRangeFromKey()
    {
        lock (_gate)
        {
            if (_disposed || !Client.InGame || _world != Client.ClientWorldSession || _lastRange is not { } survey ||
                _pendingRange is not null || Environment.TickCount64 >= _rangeExpires) return;
            var kind = Ui.Screens.Current.Kind;
            if (kind is not (ScreenKind.InGame or ScreenKind.Other or ScreenKind.None)) return;

            if (_rangeOverlay.Visible) _rangeOverlay.Hide();
            else ShowRange(survey);
        }
    }

    private void ShowRange(LedgerRangeSnapshot snapshot)
    {
        var keyboard = _rangeKey?.Key ?? KeyChord.None;
        var pad = _rangePadKey?.Key ?? KeyChord.None;
        string hint;
        if (pad == KeyChord.Parse(DefaultPadRangeKey))
            hint = keyboard.IsNone ? "Hide: both bumpers + top face button" :
                $"Hide: {keyboard} or both bumpers + top face button";
        else if (!pad.IsNone)
            hint = keyboard.IsNone ? "Hide: controller shortcut in Kiln Keys" :
                $"Hide: {keyboard} or your controller shortcut";
        else hint = keyboard.IsNone ? "Hide from the ledger" : $"Hide: {keyboard}";
        _rangeOverlay.Show(_world, _rangeExpires, snapshot, hint);
    }

    private void DisposeRange()
    {
        ClearRange();
        _rangeKey?.Dispose();
        _rangePadKey?.Dispose();
        _rangeOverlay.Dispose();
    }
}
