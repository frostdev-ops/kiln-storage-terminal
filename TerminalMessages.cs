using System.Text;
using Kiln;

namespace KilnStorageTerminal;

internal enum LedgerAction : byte { Read, Unbind, ScanNearby, BindNearby, BindAllNearby, TakeChest, QuickStack, TakeBack }

internal readonly record struct LedgerRequest(uint Number, LedgerAction Action, EntityId Ledger,
    EntityId Chest = default, Guid Binding = default, Guid Visit = default) : INetMessage<LedgerRequest>
{
    public void Encode(NetWriter w) => w.UInt32(Number).Byte((byte)Action).Entity(Ledger).Entity(Chest).Guid(Binding).Guid(Visit);

    public static LedgerRequest Decode(ref NetReader r)
    {
        var request = new LedgerRequest(r.UInt32(), (LedgerAction)r.Byte(), r.Entity(), r.Entity(), r.Guid(), r.Guid());
        LedgerWire.End(ref r);
        if (!Enum.IsDefined(request.Action) || request.Ledger.IsNone || request.Visit == Guid.Empty ||
            (request.Action == LedgerAction.BindNearby) != !request.Chest.IsNone ||
            (request.Action is LedgerAction.Unbind or LedgerAction.TakeChest or LedgerAction.QuickStack) != (request.Binding != Guid.Empty))
            throw new NetFormatException("Invalid ledger request.");
        return request;
    }
}

internal sealed record LedgerOpened(EntityId Ledger, Guid Visit) : INetMessage<LedgerOpened>
{
    public void Encode(NetWriter w) => w.Entity(Ledger).Guid(Visit);
    public static LedgerOpened Decode(ref NetReader r)
    {
        var opened = new LedgerOpened(r.Entity(), r.Guid());
        LedgerWire.End(ref r);
        if (opened.Ledger.IsNone || opened.Visit == Guid.Empty) throw new NetFormatException("Invalid ledger opening.");
        return opened;
    }
}

internal static class LedgerWire
{
    internal static string FitName(string name, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(name) <= maxBytes) return name;
        // The ellipsis is three bytes. Keep complete Unicode characters in the prefix.
        Span<byte> prefix = stackalloc byte[maxBytes - 3];
        if (prefix.Length < 4) return "…";
        Encoding.UTF8.GetEncoder().Convert(name, prefix, true, out _, out var used, out _);
        return Encoding.UTF8.GetString(prefix[..used]) + "…";
    }

    // Kiln's game transport flushes 32-bit words. Its lab transport and reassembled
    // fragments deliver the exact body length.
    internal static void End(ref NetReader reader)
    {
        if (reader.End) return;
        if (reader.Remaining != ((-reader.Position) & 3) || reader.Rest().ContainsAnyExcept((byte)0))
            throw new NetFormatException("Unexpected bytes after ledger message.");
    }
}

internal enum StockStatus : byte
{
    Ready, OutsideBase, AccessDenied, Unavailable, TooLarge, Busy, OpenLedger,
    OpenOrdinaryChest, Bound, AlreadyBound, Full, Unbound, Nearby, Moved, NoMove, MoveRefused, BackpackRoom,
    // Ledger Pages (0.5.1): no page to bind with, no backpack room for an unbind's page, the ledger's page slot in use.
    NoPages, PageRoom, PageSlot
}

internal readonly record struct StockRow(ItemId Item, long Count);
internal readonly record struct BindingRow(Guid Id, string Name, bool Present, bool Paid = false);
internal readonly record struct NearbyRow(EntityId Entity, string Name, ushort Distance);

internal sealed record StockSnapshot(uint Number, StockStatus Status, StockRow[] Rows, BindingRow[] Bindings,
    bool CanBind) : INetMessage<StockSnapshot>
{
    internal NearbyRow[] Candidates { get; init; } = [];
    internal int Moved { get; init; }
    internal int Relays { get; init; }
    /// <summary>Chests a bind wrote, and chests it left unbound (mostly for lack of pages).</summary>
    internal int Bound { get; init; }
    internal int Skipped { get; init; }
    internal PageRefund Refund { get; init; }
    /// <summary>The reader's pages, spare pages in the ledger and other stacks kept in it (only for binders).</summary>
    internal PageCounts Pages { get; init; }
    internal const int MaxRows = 4096;
    internal const int MaxBindings = 32;
    internal const int MaxNameBytes = 80;
    internal const int HeaderBytes = 24;
    internal const int RowBytes = 12;
    internal const int MaxBytes = (HeaderBytes + MaxRows * RowBytes + MaxBindings * (26 + 2 * MaxNameBytes) + 3) & ~3;

    internal static StockSnapshot Notice(uint number, StockStatus status) => new(number, status, [], [], false);

    public void Encode(NetWriter w)
    {
        w.UInt32(Number).Byte((byte)Status).Bool(CanBind).Byte(checked((byte)Bindings.Length));
        foreach (var link in Bindings) w.Guid(link.Id).String(link.Name).Bool(link.Present).Bool(link.Paid);
        w.Byte(checked((byte)Candidates.Length));
        foreach (var nearby in Candidates) w.Entity(nearby.Entity).UInt16(nearby.Distance).String(nearby.Name);
        w.Int32(Moved).Byte(checked((byte)Relays));
        w.Byte(checked((byte)Bound)).Byte(checked((byte)Skipped)).Byte((byte)Refund)
            .UInt16(Clamp(Pages.Carried)).UInt16(Clamp(Pages.Spare)).UInt16(Clamp(Pages.Stored));
        w.UInt16(checked((ushort)Rows.Length));
        foreach (var row in Rows) w.UInt32(row.Item.Value).Int64(row.Count);
    }

    public static StockSnapshot Decode(ref NetReader r)
    {
        var number = r.UInt32();
        var status = (StockStatus)r.Byte();
        var canBind = r.Bool();
        var links = r.Byte();
        if (!Enum.IsDefined(status) || links > MaxBindings) throw new NetFormatException("Invalid ledger snapshot.");
        var bindings = new BindingRow[links];
        for (var i = 0; i < bindings.Length; i++)
            bindings[i] = new(r.Guid(), r.String(MaxNameBytes), r.Bool(), r.Bool());

        var candidates = r.Byte();
        if (candidates > MaxBindings || (status != StockStatus.Nearby && candidates != 0))
            throw new NetFormatException("Invalid nearby chests.");
        var nearby = new NearbyRow[candidates];
        for (var i = 0; i < nearby.Length; i++)
        {
            var entity = r.Entity();
            var distance = r.UInt16();
            nearby[i] = new(entity, r.String(MaxNameBytes), distance);
        }
        var moved = r.Int32();
        var relays = r.Byte();
        if (moved < 0 || relays > LedgerReach.MaxRelays) throw new NetFormatException("Invalid moved count.");
        int bound = r.Byte(), skipped = r.Byte();
        var refund = (PageRefund)r.Byte();
        var pages = new PageCounts(r.UInt16(), r.UInt16(), r.UInt16());
        if (bound > MaxBindings || skipped > MaxBindings || !Enum.IsDefined(refund) || refund == PageRefund.NoRoom)
            throw new NetFormatException("Invalid page counts.");
        var count = r.UInt16();
        if (count > MaxRows || (status is not (StockStatus.Ready or StockStatus.Unbound or StockStatus.Moved or StockStatus.NoMove) && count != 0)
            || r.Remaining < count * RowBytes || r.Remaining > count * RowBytes + 3)
            throw new NetFormatException("Invalid ledger stock.");

        var rows = new StockRow[count];
        for (var i = 0; i < rows.Length; i++)
        {
            var row = new StockRow(new ItemId(r.UInt32()), r.Int64());
            if (row.Item.IsNone || row.Count <= 0) throw new NetFormatException("Invalid ledger entry.");
            rows[i] = row;
        }
        LedgerWire.End(ref r);
        return new(number, status, rows, bindings, canBind)
        {
            Candidates = nearby, Moved = moved, Relays = relays, Bound = bound, Skipped = skipped, Refund = refund, Pages = pages
        };
    }

    private static ushort Clamp(int count) => (ushort)Math.Clamp(count, 0, ushort.MaxValue);

    internal static StockSnapshot FromStock(uint number, IReadOnlyDictionary<ItemId, long> stock, int byteLimit,
        BindingRow[] bindings, bool canBind, StockStatus status)
    {
        var limit = Math.Min(byteLimit, MaxBytes) & ~3;
        var packet = new StockSnapshot(number, status, [], bindings, canBind);
        var header = new NetWriter();
        packet.Encode(header);
        if (header.Length > limit)
        {
            // Kiln clamps the channel to the host's configured message limit (as low as
            // 1 KiB). Keep every chest actionable, even if its displayed name must be shorter.
            const int fixedBytesPerBinding = 16 + 1 + 1 + 1; // GUID, length prefix, presence and paid flags
            if (bindings.Length == 0) return Notice(number, StockStatus.TooLarge);
            int nameBytes = (limit - HeaderBytes) / bindings.Length - fixedBytesPerBinding;
            if (nameBytes < 3) return Notice(number, StockStatus.TooLarge);
            packet = packet with { Bindings = bindings.Select(link =>
                link with { Name = LedgerWire.FitName(link.Name, nameBytes) }).ToArray() };
            header.Clear();
            packet.Encode(header);
        }

        var rows = new List<StockRow>();
        foreach (var (item, count) in stock)
        {
            if (item.IsNone || count <= 0) continue;
            if (rows.Count >= MaxRows || header.Length + (rows.Count + 1) * RowBytes > limit)
                return packet with { Status = StockStatus.TooLarge };
            rows.Add(new(item, count));
        }
        return packet with { Rows = rows.ToArray() };
    }
}
