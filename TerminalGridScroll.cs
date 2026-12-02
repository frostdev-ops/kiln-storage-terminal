namespace KilnStorageTerminal;

// The first visible cell's key and partial row keep the same view when items are inserted or removed, and when the grid
// changes shape (a wider window, another view of the stored items). A cell asked for with Reveal (the picked item, after a
// switch of view) is kept in view, scrolled as little as it takes.
internal sealed class TerminalGridScroll
{
    private readonly record struct Anchor(ulong Key, int Index, int Columns, float Pitch, float RowFraction);
    private Anchor? _anchor;
    private bool _changed;
    private bool _top;
    private ulong? _reveal;

    internal void ResetTop()
    {
        _anchor = null;
        _changed = false;
        _top = true;
    }

    internal void ContentsChanged() => _changed = true;

    /// <summary>At the next <see cref="ScrollTarget"/>, keep the cell of <paramref name="key"/> in view (none: only the first
    /// cell in view stays first).</summary>
    internal void Reveal(ulong? key) => _reveal = key;

    /// <summary>Where to scroll to keep the view, or null to stay at <paramref name="current"/>. <paramref name="viewHeight"/>
    /// and <paramref name="cellHeight"/> (the grid's region and a cell, in pixels) say whether a revealed cell is in view.</summary>
    internal float? ScrollTarget(int count, int columns, float pitch, Func<int, ulong> keyAt, float current = 0,
        float viewHeight = float.PositiveInfinity, float cellHeight = 0)
    {
        var target = AnchorTarget(count, columns, pitch, keyAt);
        var reveal = _reveal;
        _reveal = null;
        if (reveal is not { } key || count <= 0 || columns <= 0) return target;
        int index = IndexOf(count, key, keyAt);
        if (index < 0) return target;
        float top = target ?? current, y0 = index / columns * pitch, y1 = y0 + (cellHeight > 0 ? cellHeight : pitch);
        if (y0 >= top - .5f && y1 <= top + viewHeight + .5f) return target;
        // above the view: its top at the view's top; below it: its bottom at the view's bottom (its top, when it is taller)
        return y0 < top ? y0 : Math.Min(y0, y1 - viewHeight);
    }

    private float? AnchorTarget(int count, int columns, float pitch, Func<int, ulong> keyAt)
    {
        if (_top)
        {
            _top = false;
            return 0;
        }
        var changed = _changed;
        _changed = false;
        if (count <= 0 || _anchor is not { } anchor ||
            (!changed && columns == anchor.Columns && pitch == anchor.Pitch))
            return null;

        int index = Math.Min(anchor.Index, count - 1);
        if (keyAt(index) != anchor.Key && IndexOf(count, anchor.Key, keyAt) is var found and >= 0) index = found;
        int row = index / columns;
        if (row == anchor.Index / anchor.Columns && pitch == anchor.Pitch) return null;
        return (row + anchor.RowFraction) * pitch;
    }

    private static int IndexOf(int count, ulong key, Func<int, ulong> keyAt)
    {
        for (int i = 0; i < count; i++)
            if (keyAt(i) == key) return i;
        return -1;
    }

    internal void Remember(int count, int columns, float pitch, float scroll, Func<int, ulong> keyAt)
    {
        if (count <= 0 || scroll < .5f)
        {
            _anchor = null;
            return;
        }
        int row = Math.Max(0, (int)MathF.Floor(scroll / pitch));
        int index = Math.Min(row * columns, count - 1);
        _anchor = new(keyAt(index), index, columns, pitch, scroll / pitch - row);
    }
}
