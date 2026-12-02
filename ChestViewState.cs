namespace KilnStorageTerminal;

// A picked bound chest's stacks on the Chests tab (0.8.1) and when to read them: the stacks of the last reading, kept only
// while the same chest stays picked on the tab (a chest picked again is read again: another player may have changed it
// meanwhile); the chest the last reading asked them for (a reading that came back without them is not asked again until the
// pick or the tab changes); when that reading went out and when the pick last changed. Not thread-safe: the panel holds its
// lock around every call.
internal sealed class ChestViewState
{
    private TerminalPanel.ChestContents? _view;
    private long _lastReadAt;
    private long _chosenAt;

    /// <summary>The chest the last reading asked stacks for (none: it asked for none, or the pick or the tab changed since).</summary>
    internal Guid Asked { get; private set; }

    /// <summary>The pick or the tab changed, or the list made way for Find chests: the stacks of the readings before go, so the
    /// chest shown next waits for a reading of its own, and the pick settles from <paramref name="now"/>.</summary>
    internal void PickChanged(long now)
    {
        _view = null;
        Asked = Guid.Empty;
        _chosenAt = now;
    }

    /// <summary>A reading went out at <paramref name="now"/> asking for <paramref name="binding"/>'s stacks (none: for none).</summary>
    internal void Sent(Guid binding, long now)
    {
        Asked = binding;
        _lastReadAt = now;
    }

    /// <summary>A reply became the current reading: its stacks (none when it carried none) replace those kept.</summary>
    internal void Accept(TerminalPanel.ChestContents? view) => _view = view;

    /// <summary>The stacks to show, and take from, for the picked chest <paramref name="chosen"/>: only those of a reading for
    /// it since it was last picked.</summary>
    internal TerminalPanel.ChestContents? For(Guid chosen) => _view is { } view && view.Binding == chosen ? view : null;

    /// <summary>Whether to read <paramref name="chosen"/>'s stacks now (none: no chest in reach is picked); see
    /// <see cref="TerminalPanel.ChestReadDue"/>.</summary>
    internal bool Due(Guid chosen, bool idle, long now) =>
        TerminalPanel.ChestReadDue(chosen, _view?.Binding ?? Guid.Empty, Asked, idle, now, _lastReadAt, _chosenAt);
}
