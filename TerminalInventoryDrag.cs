using System.Numerics;
using Kiln;

namespace KilnStorageTerminal;

internal sealed class TerminalInventoryDrag
{
    internal enum Modifier { None, Shift, Ctrl }

    /// <summary>What is held. <see cref="Half"/> (0.8.2): picked up with Shift, which within the backpack moves half the stack
    /// (into bound storage, Shift moves the whole stack: <see cref="WholeStack"/>).</summary>
    internal readonly record struct Source(uint Reading, bool WholeStack, TerminalPanel.NamedStock? Stock, BackpackRow? Backpack,
        bool Split = false, bool Half = false)
    {
        internal ItemId Item => Stock is { } stock ? new(stock.Id) : Backpack!.Value.Item;
        /// <summary>The item to draw: what the game shows for <see cref="Item"/>.</summary>
        internal ItemId Face => Stock is { } stock ? stock.Icon : Backpack!.Value.Face;

        /// <summary>The held icon's corner: how many go ("1", a backpack stack's count, "Stack" for a stored item's first
        /// stack), "Split" for a chosen amount; none for a single piece (gear, a tool, a can), which the game draws without a
        /// count.</summary>
        internal string? AmountLabel
        {
            get
            {
                if (Split) return "Split";
                if (Stock is { Single: true } || Backpack is { } piece && !SlotFlagsOf.ShowsCount(piece.Count, piece.Flags)) return null;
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

    /// <summary>How far in from its top-left corner the held icon is held when the press was not on it (a tile's name):
    /// a quarter of its side, so the cursor is on the icon and its count plate shows.</summary>
    internal const float GrabInset = 0.25f;

    private Source? _source;
    private Vector2 _press;
    private Area _icon;
    private Vector2 _grab;  // where the cursor holds the icon, as a share of its side (0..1)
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

    /// <summary>A press on <paramref name="slot"/> (what was hit: a backpack slot, a stored item's whole tile) whose item is
    /// drawn in <paramref name="icon"/> (a tile's icon well; a slot is all icon, the default).</summary>
    internal void Begin(Source source, Area slot, Modifier modifier = Modifier.None, Area? icon = null)
    {
        if (!_held || _source is not null || source.Reading != _currentReading || Pointer is not { } at) return;
        _press = at;
        _icon = icon ?? slot;
        float side = Side(_icon);
        _grab = side > 0 ? GrabOffset(at, _icon) / side : new Vector2(GrabInset);
        _modifier = modifier;
        _source = source with
        {
            WholeStack = source.WholeStack || modifier == Modifier.Shift,
            Split = modifier == Modifier.Ctrl,
            Half = modifier == Modifier.Shift
        };
    }

    /// <summary>The side of the square an icon is drawn in, from its top-left corner.</summary>
    internal static float Side(Area icon) => Math.Min(icon.Right - icon.Left, icon.Bottom - icon.Top);

    /// <summary>Where in the icon (the square it is drawn in, not the tile around it) the cursor holds it: where the press
    /// landed when that was on the icon, else <see cref="GrabInset"/> of its side in from its top-left corner (a press on a
    /// tile's name or its margin), so the icon is always under the cursor.</summary>
    internal static Vector2 GrabOffset(Vector2 press, Area icon)
    {
        float side = Side(icon);
        var offset = press - new Vector2(icon.Left, icon.Top);
        return offset.X >= 0 && offset.X < side && offset.Y >= 0 && offset.Y < side ? offset : new Vector2(side * GrabInset);
    }

    /// <summary>The held icon: the grabbed icon's size (smaller only when the screen is), held at the same share of its side
    /// as it was grabbed, kept on screen.</summary>
    internal Area? PreviewBounds(Area viewport)
    {
        if (!_dragging || _released || Pointer is not { } at) return null;
        float side = Math.Min(Side(_icon), Math.Min(viewport.Right - viewport.Left, viewport.Bottom - viewport.Top));
        if (side <= 0) return null;
        var grab = _grab * side;
        float left = Math.Clamp(at.X - grab.X, viewport.Left, viewport.Right - side);
        float top = Math.Clamp(at.Y - grab.Y, viewport.Top, viewport.Bottom - side);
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
