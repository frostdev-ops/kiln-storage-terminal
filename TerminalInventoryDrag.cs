using System.Numerics;
using Kiln;

namespace KilnStorageTerminal;

internal sealed class TerminalInventoryDrag
{
    internal enum Modifier { None, Shift, Ctrl }

    internal readonly record struct Source(uint Reading, bool WholeStack, TerminalPanel.NamedStock? Stock, BackpackRow? Backpack,
        bool Split = false)
    {
        internal ItemId Item => Stock is { } stock ? new(stock.Id) : Backpack!.Value.Item;
        /// <summary>The item to draw: what the game shows for <see cref="Item"/>.</summary>
        internal ItemId Face => Stock is { } stock ? stock.Icon : Backpack!.Value.Face;

        internal string AmountLabel
        {
            get
            {
                if (Split) return "Split";
                if (!WholeStack) return "1";
                if (Backpack is { } bag) return Math.Min(bag.Count, LedgerItemRequest.MaxQuantity).ToString("N0");
                // Combined stock does not disclose the size of the first available physical stack.
                return Stock!.Count == 1 ? "1" : "Stack";
            }
        }
    }

    internal readonly record struct Area(float Left, float Top, float Right, float Bottom)
    {
        internal static Area Of(UiItem item) => new(item.MinX, item.MinY, item.MaxX, item.MaxY);

        internal Area ClipTo(UiCursor window) => new(
            Math.Max(Left, window.WindowX), Math.Max(Top, window.WindowY),
            Math.Min(Right, window.WindowX + window.WindowWidth),
            Math.Min(Bottom, window.WindowY + window.WindowHeight));

        internal bool Contains(Vector2 point) =>
            point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;
    }

    private Source? _source;
    private Vector2 _press;
    private Area _slot;
    private uint? _currentReading;
    private bool _held;
    private Modifier _modifier;
    private bool _dragging;
    private bool _released;

    private Vector2? Pointer { get; set; }
    internal Source? Dragging => _dragging ? _source : null;
    internal bool AwaitingModifiedClick => _released && _modifier != Modifier.None && !_dragging;
    internal bool Released => _released;

    internal void Update(Vector2? pointer, bool held, uint? currentReading, float threshold)
    {
        Pointer = pointer;
        _held = held;
        _currentReading = currentReading;
        if (_source is not { } source) return;
        if (_released || source.Reading != currentReading || pointer is not { } at)
        {
            Cancel();
            return;
        }

        // A pointer move and its release can arrive together in the same UI frame.
        _dragging |= Vector2.DistanceSquared(_press, at) >= threshold * threshold;
        if (held) return;
        if (_dragging || _modifier != Modifier.None) _released = true;
        else Cancel();
    }

    internal void Begin(Source source, Area slot, Modifier modifier = Modifier.None)
    {
        if (!_held || _source is not null || source.Reading != _currentReading || Pointer is not { } at) return;
        _press = at;
        _slot = slot;
        _modifier = modifier;
        _source = source with
        {
            WholeStack = source.WholeStack || modifier == Modifier.Shift,
            Split = modifier == Modifier.Ctrl
        };
    }

    internal Area? PreviewBounds(Area viewport)
    {
        if (!_dragging || _released || Pointer is not { } at) return null;
        float side = Math.Min(Math.Min(_slot.Right - _slot.Left, _slot.Bottom - _slot.Top),
            Math.Min(viewport.Right - viewport.Left, viewport.Bottom - viewport.Top));
        if (side <= 0) return null;
        float left = Math.Clamp(_slot.Left + (at.X - _press.X), viewport.Left, viewport.Right - side);
        float top = Math.Clamp(_slot.Top + (at.Y - _press.Y), viewport.Top, viewport.Bottom - side);
        return new(left, top, left + side, top + side);
    }

    internal bool IsOver(Area area) => Pointer is { } at && area.Contains(at);

    internal bool TryDrop(Area area)
    {
        if (!_released || !_dragging || !IsOver(area)) return false;
        Cancel();
        return true;
    }

    internal Modifier TakeClick(Source source, Area area)
    {
        if (!AwaitingModifiedClick || !IsOver(area) || _source is not { } pressed ||
            pressed.Reading != source.Reading || pressed.Stock != source.Stock || pressed.Backpack != source.Backpack)
            return Modifier.None;
        var modifier = _modifier;
        Cancel();
        return modifier;
    }

    internal void FinishFrame()
    {
        if (_released) Cancel();
    }

    internal void Cancel()
    {
        _source = null;
        _modifier = Modifier.None;
        _dragging = _released = false;
    }
}
