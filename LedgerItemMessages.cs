using Kiln;

namespace KilnStorageTerminal;

// TakeFromChest (0.8.1): one stack of one bound chest (Binding, ChestSlot) to the backpack, as the game fits it; Quantity 0
// takes the whole stack, SeenCount is the stack's count as the reader saw it.
// Rearrange (0.8.2): Quantity items of a backpack stack (BackpackSlot, as the reader saw it: Item, SeenCount, ItemEntity,
// Stamp) onto another backpack slot (ToSlot, as the reader saw it: ToItem and ToCount, none for an empty slot, ToEntity and
// ToStamp for gear), moved, merged or swapped as the game's own drag does (Kiln's Items.MoveWithin, since Kiln 32.11).
internal enum LedgerItemAction : byte { Deposit, Withdraw, DepositToEmpty, TakeFromChest, Rearrange }

internal readonly record struct LedgerItemRequest(uint Number, LedgerItemAction Action, EntityId Ledger, ItemId Item,
    int Quantity, SlotId BackpackSlot = default, EntityId ItemEntity = default, ulong Stamp = 0,
    int SeenCount = 0, Guid Visit = default, Guid Binding = default, SlotId ChestSlot = default, SlotId ToSlot = default,
    ItemId ToItem = default, int ToCount = 0, EntityId ToEntity = default, ulong ToStamp = 0) : INetMessage<LedgerItemRequest>
{
    internal const int MaxQuantity = 100000;
    internal bool IsDeposit => Action is LedgerItemAction.Deposit or LedgerItemAction.DepositToEmpty;

    internal bool Valid => !Ledger.IsNone && Visit != Guid.Empty && !Item.IsNone && SeenCount >= 0 &&
        Quantity is >= 0 and <= MaxQuantity && Enum.IsDefined(Action) &&
        (BackpackSlot.IsNone || BackpackRow.ValidSlot(BackpackSlot)) && (ItemEntity.IsNone == (Stamp == 0)) &&
        (Action == LedgerItemAction.Rearrange ? ValidRearrange
            : NoTarget && (Action == LedgerItemAction.TakeFromChest
                ? Binding != Guid.Empty && !ChestSlot.IsNone && BackpackSlot.IsNone && ItemEntity.IsNone &&
                  SeenCount > 0 && Quantity <= SeenCount
                : Binding == Guid.Empty && ChestSlot.IsNone && (IsDeposit
                    ? !BackpackSlot.IsNone && Quantity > 0 && Quantity <= SeenCount
                    : ItemEntity.IsNone && (SeenCount == 0 || !BackpackSlot.IsNone))));

    private bool NoTarget => ToSlot.IsNone && ToItem.IsNone && ToCount == 0 && ToEntity.IsNone && ToStamp == 0;

    // two different backpack slots; 1 to the stack's count (a piece of gear: itself); the target empty (no item, no count, no
    // piece) or an item with a count, a piece with its stamp
    private bool ValidRearrange => Binding == Guid.Empty && ChestSlot.IsNone && !BackpackSlot.IsNone &&
        BackpackRow.ValidSlot(ToSlot) && ToSlot != BackpackSlot && SeenCount > 0 && Quantity >= 1 && Quantity <= SeenCount &&
        (ItemEntity.IsNone || SeenCount == 1) && ToCount >= 0 && ToItem.IsNone == (ToCount == 0) &&
        ToEntity.IsNone == (ToStamp == 0) && (!ToItem.IsNone || ToEntity.IsNone) && (ToEntity.IsNone || ToCount == 1);

    public void Encode(NetWriter w) => w.UInt32(Number).Byte((byte)Action).Entity(Ledger).UInt32(Item.Value)
        .Int32(Quantity).UInt64(BackpackSlot.Value).Entity(ItemEntity).UInt64(Stamp).Int32(SeenCount).Guid(Visit)
        .Guid(Binding).UInt64(ChestSlot.Value).UInt64(ToSlot.Value).UInt32(ToItem.Value).Int32(ToCount).Entity(ToEntity)
        .UInt64(ToStamp);

    public static LedgerItemRequest Decode(ref NetReader r)
    {
        var req = new LedgerItemRequest(r.UInt32(), (LedgerItemAction)r.Byte(), r.Entity(), new(r.UInt32()),
            r.Int32(), new(r.UInt64()), r.Entity(), r.UInt64(), r.Int32(), r.Guid(), r.Guid(), new(r.UInt64()),
            new(r.UInt64()), new(r.UInt32()), r.Int32(), r.Entity(), r.UInt64());
        LedgerWire.End(ref r);
        if (!req.Valid) throw new NetFormatException("Invalid ledger item request.");
        return req;
    }
}

/// <summary>A backpack slot. <see cref="Shown"/>: the item the game shows for it (see <see cref="StockRow"/>), none when it is
/// the item itself. <see cref="Flags"/> (0.8.1): a single piece, and an equipped item (shown in its place, never moved).
/// <see cref="Look"/> (0.8.2): its category, rarity and level (<see cref="ItemLook"/>).</summary>
internal readonly record struct BackpackRow(SlotId Slot, ItemId Item, int Count, EntityId ItemEntity, ulong Stamp,
    ItemId Shown = default, SlotFlags Flags = SlotFlags.None, ItemLook Look = default)
{
    internal ItemId Face => Shown.IsNone ? Item : Shown;
    /// <summary>The game has it equipped (an eternal spell or arrow chosen as ammunition stays in its backpack slot): the
    /// ledger shows it where it is and does not move it.</summary>
    internal bool Equipped => (Flags & SlotFlags.Equipped) != 0;

    internal static bool ValidSlot(SlotId slot) => !slot.Inventory.IsNone && slot.Index < 8 &&
        slot == SlotId.Of(slot.Inventory, slot.Index);

    internal static BackpackRow Of(InventorySlot slot, Func<ItemId, ItemId>? shown = null, Func<ItemId, ItemInfo?>? catalog = null)
    {
        // A slot the game left an old item id in at count 0 (a stack moved out, equipped or used up) is empty in the game and
        // in Kiln (InventorySlot.IsEmpty): an empty row, never that item with a count of 0.
        if (slot.IsEmpty || slot.Count <= 0) return new(slot.Slot, default, 0, default, 0);
        var face = shown is null ? default : shown(slot.Item);
        return new(slot.Slot, slot.Item, slot.Count, slot.ItemEntity, slot.Ref.Entity.Serial, face == slot.Item ? default : face,
            SlotFlagsOf.Of(slot), ItemLook.Of(slot, catalog));
    }
}

/// <summary>A reader's backpack, in parts. <see cref="Moves"/> (0.8.2): whether the host moves items within it.</summary>
internal sealed record BackpackSnapshot(uint Number, bool TransfersAvailable, BackpackRow[] Rows) : INetMessage<BackpackSnapshot>
{
    internal const int MaxRows = 32 * 8; // Items.Read returns at most 32 eight-slot pages.
    // A full backpack at Kiln's smallest message limit (1 KiB) takes nine parts since rows carry their shown item (0.6.0).
    internal const int MaxParts = 16;
    // An empty slot: its slot and no item. A slot with an item: also its count, item entity, stamp, shown item, flags (0.8.1)
    // and look (0.8.2).
    internal const int EmptyRowBytes = 8 + 4, ItemRowBytes = EmptyRowBytes + 4 + 4 + 8 + 4 + 1 + ItemLook.Bytes;
    internal bool Readable { get; init; } = true;
    internal BackpackMoveState Moves { get; init; }
    internal byte Part { get; init; }
    internal byte Parts { get; init; } = 1;
    internal static BackpackSnapshot Empty(uint number) => new(number, false, []) { Readable = false };

    // Split on row boundaries so even a host configured for 1 KiB messages delivers every slot.
    internal BackpackSnapshot[] Split(int byteLimit)
    {
        int limit = byteLimit & ~3;
        const int header = 11;
        if (limit < header + ItemRowBytes) throw new ArgumentOutOfRangeException(nameof(byteLimit));
        var slices = new List<BackpackRow[]>();
        int start = 0, used = header;
        for (int i = 0; i < Rows.Length; ++i)
        {
            int bytes = Rows[i].Item.IsNone ? EmptyRowBytes : ItemRowBytes;
            if (used + bytes > limit)
            {
                slices.Add(Rows[start..i]);
                start = i;
                used = header;
            }
            used += bytes;
        }
        if (start == 0) return [this];
        slices.Add(Rows[start..]);
        return slices.Select((rows, i) => this with { Rows = rows, Part = (byte)i, Parts = checked((byte)slices.Count) }).ToArray();
    }

    public void Encode(NetWriter w)
    {
        w.UInt32(Number).Bool(TransfersAvailable).Bool(Readable).Byte((byte)Moves).Byte(Part).Byte(Parts)
            .UInt16(checked((ushort)Rows.Length));
        foreach (var row in Rows)
        {
            w.UInt64(row.Slot.Value).UInt32(row.Item.Value);
            if (row.Item.IsNone) continue;
            w.Int32(row.Count).Entity(row.ItemEntity).UInt64(row.Stamp).UInt32(row.Shown.Value).Byte((byte)row.Flags);
            row.Look.Encode(w);
        }
    }

    public static BackpackSnapshot Decode(ref NetReader r)
    {
        var number = r.UInt32();
        var available = r.Bool();
        bool readable = r.Bool();
        var moves = (BackpackMoveState)r.Byte();
        byte part = r.Byte(), parts = r.Byte();
        int count = r.UInt16();
        if (parts is 0 or > MaxParts || part >= parts || (parts > 1 && count == 0) || (!readable && (available || count != 0)) ||
            count > MaxRows) throw new NetFormatException("Too many backpack slots.");
        if (!Enum.IsDefined(moves) || !readable && moves != BackpackMoveState.NeedsKiln)
            throw new NetFormatException("Invalid backpack moves.");
        var rows = new BackpackRow[count];
        var seen = new HashSet<SlotId>();
        for (var i = 0; i < rows.Length; i++)
        {
            var slot = new SlotId(r.UInt64());
            var item = new ItemId(r.UInt32());
            if (!BackpackRow.ValidSlot(slot) || !seen.Add(slot)) throw new NetFormatException("Invalid backpack slot.");
            if (item.IsNone) rows[i] = new(slot, default, 0, default, 0);
            else
            {
                var row = new BackpackRow(slot, item, r.Int32(), r.Entity(), r.UInt64(), new ItemId(r.UInt32()), (SlotFlags)r.Byte(),
                    ItemLook.Decode(ref r));
                if (row.Count <= 0 || (row.ItemEntity.IsNone && row.Stamp != 0) || row.Shown == row.Item ||
                    (row.Flags & ~SlotFlags.Known) != 0)
                    throw new NetFormatException("Invalid backpack item.");
                rows[i] = row;
            }
        }
        LedgerWire.End(ref r);
        return new(number, available, rows) { Readable = readable, Moves = moves, Part = part, Parts = parts };
    }
}


// One outstanding terminal refresh. Parts can arrive in any order; the UI replaces its bag atomically.
internal sealed class BackpackAssembler
{
    private uint? _number;
    private BackpackSnapshot?[] _parts = [];
    private bool _complete;

    internal void Clear()
    {
        _number = null;
        _parts = [];
        _complete = false;
    }

    internal BackpackSnapshot? Accept(BackpackSnapshot part)
    {
        if (part.Parts is 0 or > BackpackSnapshot.MaxParts || part.Part >= part.Parts || part.Rows.Length > BackpackSnapshot.MaxRows) return null;
        if (_number != part.Number)
        {
            if (_number is { } old && unchecked((int)(part.Number - old)) <= 0) return null;
            _number = part.Number;
            _parts = new BackpackSnapshot?[part.Parts];
            _complete = false;
        }
        if (_complete || part.Parts != _parts.Length || _parts[part.Part] is not null) return null;
        _parts[part.Part] = part;
        if (_parts.Any(p => p is null)) return null;
        _complete = true;
        if (_parts.Length == 1) return part;
        if (_parts.Any(p => p!.TransfersAvailable != part.TransfersAvailable || p.Readable != part.Readable || p.Moves != part.Moves) ||
            _parts.Sum(p => p!.Rows.Length) > BackpackSnapshot.MaxRows) return BackpackSnapshot.Empty(part.Number);
        var rows = _parts.SelectMany(p => p!.Rows).ToArray();
        return rows.DistinctBy(r => r.Slot).Count() == rows.Length
            ? part with { Part = 0, Parts = 1, Rows = rows } : BackpackSnapshot.Empty(part.Number);
    }
}
