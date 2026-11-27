namespace KilnStorageTerminal;

// The first visible cell's key and partial row keep the same view when items are inserted or removed.
internal sealed class TerminalGridScroll
{
    private readonly record struct Anchor(ulong Key, int Index, int Columns, float Pitch, float RowFraction);
    private Anchor? _anchor;
    private bool _changed;
    private bool _top;

    internal void ResetTop()
    {
        _anchor = null;
        _changed = false;
        _top = true;
    }

    internal void ContentsChanged() => _changed = true;

    internal float? ScrollTarget(int count, int columns, float pitch, Func<int, ulong> keyAt)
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
        if (keyAt(index) != anchor.Key)
        {
            for (int i = 0; i < count; i++)
            {
                if (keyAt(i) != anchor.Key) continue;
                index = i;
                break;
            }
        }
        int row = index / columns;
        if (row == anchor.Index / anchor.Columns && pitch == anchor.Pitch) return null;
        return (row + anchor.RowFraction) * pitch;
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
