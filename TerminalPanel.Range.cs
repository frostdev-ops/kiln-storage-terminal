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

    private void DrawRangeButton(UiDraw ui)
    {
        bool available = Render.Available && Render.CameraAvailable;
        bool visible = _rangeOverlay.Visible;
        var label = visible ? "Hide range" : _pendingRange is not null ? "Surveying range…" : "Show range";
        if (ActionButton(ui, label, visible || available && _ready && _pendingRange is null))
        {
            if (visible) _rangeOverlay.Hide();
            else
            {
                RequestRange();
                ui.CloseScreen();
            }
        }
        if (_mouseDrag.Dragging is null)
            ui.Tooltip(available ? $"Follow the {_reach} m chest and {LedgerReach.RelayRadius} m relay guides in the world for 45 seconds."
                : "World drawing is unavailable on this Kiln client.");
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
