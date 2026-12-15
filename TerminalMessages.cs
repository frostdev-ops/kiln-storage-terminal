using System.Text;
using Kiln;

namespace KilnStorageTerminal;

internal enum LedgerAction : byte
{
    Read, Unbind, ScanNearby, BindNearby, BindAllNearby, TakeChest, QuickStack, TakeBack, UnbindAll, Rename,
    // Cross-base linking (0.10.0):
    AuthorizeBase, PrepareLink, ScanLinkTargets, LinkBase, UnlinkBase
}

/// <summary>A request at the ledger. <see cref="Binding"/>: the bound chest it is about (on a Read, the chest whose stacks the
/// reply should carry, 0.8.1; on LinkBase/UnlinkBase, the server-issued target or link id, 0.10.0). <see cref="Nickname"/>: a
/// Rename's new ledger name for the chest (empty: its own name again).</summary>
internal readonly record struct LedgerRequest(uint Number, LedgerAction Action, EntityId Ledger,
    EntityId Chest = default, Guid Binding = default, Guid Visit = default, string Nickname = "") : INetMessage<LedgerRequest>
{
    public void Encode(NetWriter w) => w.UInt32(Number).Byte((byte)Action).Entity(Ledger).Entity(Chest).Guid(Binding).Guid(Visit)
        .String(Nickname ?? "");

    public static LedgerRequest Decode(ref NetReader r)
    {
        var request = new LedgerRequest(r.UInt32(), (LedgerAction)r.Byte(), r.Entity(), r.Entity(), r.Guid(), r.Guid(),
            r.String(LedgerNames.MaxNicknameBytes));
        LedgerWire.End(ref r);
        if (!Enum.IsDefined(request.Action) || request.Ledger.IsNone || request.Visit == Guid.Empty ||
            (request.Action == LedgerAction.BindNearby) != !request.Chest.IsNone ||
            (RequiresGuid(request.Action) ? request.Binding == Guid.Empty
                : request.Action != LedgerAction.Read && request.Binding != Guid.Empty) ||
            (request.Action == LedgerAction.Rename ? LedgerNames.Nickname(request.Nickname) is null : request.Nickname.Length != 0))
            throw new NetFormatException("Invalid ledger request.");
        return request;
    }

    /// <summary>Actions about one bound chest, which always name it.</summary>
    internal static bool NamesChest(LedgerAction action) =>
        action is LedgerAction.Unbind or LedgerAction.TakeChest or LedgerAction.QuickStack or LedgerAction.Rename;

    /// <summary>Actions that require a non-empty Guid in <see cref="Binding"/>.</summary>
    internal static bool RequiresGuid(LedgerAction action) =>
        NamesChest(action) || action is LedgerAction.LinkBase or LedgerAction.UnlinkBase;
}

/// <summary>A bound chest's nickname (0.8.1): the ledger's own name for it, kept with the binding. The chest keeps its name in
/// the game.</summary>
internal static class LedgerNames
{
    internal const int MaxNicknameBytes = 48;

    /// <summary>The nickname to keep for <paramref name="text"/>: trimmed, empty for none; null for one that is too long or
    /// holds a control character.</summary>
    internal static string? Nickname(string? text)
    {
        var name = (text ?? "").Trim();
        return Encoding.UTF8.GetByteCount(name) > MaxNicknameBytes || name.Any(char.IsControl) ? null : name;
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
    NoPages, PageRoom, PageSlot,
    // Unbind all (0.6.0): every binding removed (Bound = chests, Moved = pages returned, Skipped = pages left as spares).
    UnboundAll,
    // A bound chest's nickname written (0.8.1).
    Renamed,
    // A move within the reader's backpack (0.8.2), each with a fresh reading but BagMovesOff: moved, merged or swapped; merged
    // in part (the stack there filled up); no room (that stack is full, or part of a stack onto another item); a slot no longer
    // holds what the reader saw; the game refused (an equipped or selected slot); moves within the backpack are off.
    BagMoved, BagPartial, BagNoRoom, BagChanged, BagRefused, BagMovesOff,
    // Cross-base linking (0.10.0):
    BaseAuthorized, LinkPrepared, LinkTargets, BaseLinked, BaseUnlinked,
    AlreadyLinked, LinksFull, CrossBaseDisabled, BaseOwnershipNeeded, BaseUnavailable
}

/// <summary>What a slot's item is beyond its id and count (0.8.1). <see cref="Single"/>: one piece with an item entity of its
/// own (gear, a tool, a can, an eternal spell), which the game draws without a count. <see cref="Equipped"/>: the game has it
/// equipped (a backpack slot only; the ledger leaves it where it is).</summary>
[Flags]
internal enum SlotFlags : byte
{
    None = 0,
    Single = 1,
    Equipped = 2,
    Known = Single | Equipped
}

internal static class SlotFlagsOf
{
    /// <summary>A read slot's flags: <see cref="SlotFlags.Single"/> for gear or an item entity, <see cref="SlotFlags.Equipped"/>
    /// when the game has it equipped.</summary>
    internal static SlotFlags Of(InventorySlot slot) =>
        (slot.IsGear || !slot.ItemEntity.IsNone ? SlotFlags.Single : SlotFlags.None) |
        (slot.IsEquipped ? SlotFlags.Equipped : SlotFlags.None);

    /// <summary>Whether a slot shows its count on a plate: not for one piece of gear, a tool or a can, as the game draws them;
    /// a stack of anything else shows it, a stack of one too.</summary>
    internal static bool ShowsCount(long count, SlotFlags flags) => count > 0 && !((flags & SlotFlags.Single) != 0 && count <= 1);
}

/// <summary>One item of the bound chests. <see cref="Shown"/> is the item the game shows for it (a building shape as its
/// Construction Hammer, a brush as its Decay or Overgrowth Tool), none when it is the item itself. <see cref="Flags"/>: only
/// <see cref="SlotFlags.Single"/>, when its stacks are single pieces (0.8.1). <see cref="Look"/>: its category, highest
/// rarity and level range over its stacks (0.8.2).</summary>
internal readonly record struct StockRow(ItemId Item, long Count, ItemId Shown = default, SlotFlags Flags = SlotFlags.None,
    ItemLook Look = default)
{
    internal ItemId Face => Shown.IsNone ? Item : Shown;
    internal bool Single => (Flags & SlotFlags.Single) != 0;
}

/// <summary>A bound chest. <see cref="Present"/>: the ledger reaches it. <see cref="Missing"/>: it is gone from its base
/// (picked up or destroyed). <see cref="State"/> (0.10.0): explicit cross-base state (<see cref="BindingAccess.NoAccess"/> or
/// <see cref="BindingAccess.BaseMissing"/>). <see cref="BaseName"/>: the remote base name for cross-base bindings (empty for
/// same-base).</summary>
internal readonly record struct BindingRow(Guid Id, string Name, bool Present, bool Paid = false, bool Missing = false,
    string Nickname = "", BindingAccess? State = null, string BaseName = "")
{
    internal BindingAccess Access => State ?? (Missing ? BindingAccess.Missing : Present ? BindingAccess.InReach : BindingAccess.OutOfReach);
    /// <summary>The name the ledger shows: its nickname, else the chest's own name.</summary>
    internal string Shown => string.IsNullOrEmpty(Nickname) ? Name : Nickname;
    internal bool Nicknamed => !string.IsNullOrEmpty(Nickname);
    internal bool CrossBase => !string.IsNullOrEmpty(BaseName);
}

/// <summary>One cross-base link saved on the opened ledger (0.10.0).</summary>
internal readonly record struct BaseLinkRow(Guid Id, CrossBaseLinkKind Kind, string Name, BaseLinkState State);

/// <summary>One eligible cross-base link target offered by the server for <see cref="LedgerAction.ScanLinkTargets"/> (0.10.0).</summary>
internal readonly record struct LinkTargetRow(Guid TargetId, CrossBaseLinkKind Kind, string Name, bool Prepared = false);

/// <summary>One stack in a bound chest (0.8.1): its place among the chest's slots, the slot a take names, the item and its
/// count, the item the game shows for it (see <see cref="StockRow"/>), whether it is a single piece and, since 0.8.2, its
/// look (<see cref="ItemLook"/>: category, rarity, level).</summary>
internal readonly record struct ChestSlotRow(ushort Position, SlotId Slot, ItemId Item, int Count, ItemId Shown = default,
    SlotFlags Flags = SlotFlags.None, ItemLook Look = default)
{
    internal ItemId Face => Shown.IsNone ? Item : Shown;
}

/// <summary>The stacks of one bound chest, for its view on the Chests tab (0.8.1). <see cref="Slots"/>: how many slots the
/// chest has. <see cref="TooLarge"/>: its stacks did not fit the host's message size, so none came.</summary>
internal sealed record ChestView(Guid Binding, ushort Slots, ChestSlotRow[] Rows, bool TooLarge = false)
{
    internal const int MaxSlots = 512;
    internal const int HeaderBytes = 1 + 2 + 2;
    internal const int RowBytes = 2 + 8 + 4 + 4 + 4 + 1 + ItemLook.Bytes;
    internal int Bytes => HeaderBytes + Rows.Length * RowBytes;

    /// <summary>A chest's view from its inventory: its ordinary slots in order (at most <see cref="MaxSlots"/>), the filled
    /// ones as rows (a slot the game keeps an old item id in at count 0 is empty, as Kiln's IsEmpty says).</summary>
    internal static ChestView Of(Guid binding, IEnumerable<InventorySlot> slots, Func<ItemId, ItemId>? shown = null,
        Func<ItemId, ItemInfo?>? catalog = null)
    {
        var rows = new List<ChestSlotRow>();
        ushort position = 0;
        foreach (var slot in slots)
        {
            if (slot.Category != InventoryCategory.Generic) continue;
            if (position >= MaxSlots) break;
            if (!slot.IsEmpty && slot.Count > 0 && !slot.Item.IsNone && !slot.Slot.IsNone)
            {
                var face = shown?.Invoke(slot.Item) ?? default;
                rows.Add(new(position, slot.Slot, slot.Item, slot.Count, face == slot.Item ? default : face,
                    SlotFlagsOf.Of(slot) & SlotFlags.Single, ItemLook.Of(slot, catalog)));
            }
            position++;
        }
        return new(binding, position, rows.ToArray());
    }
}
internal readonly record struct NearbyRow(EntityId Entity, string Name, ushort Distance, string BaseName = "");

internal sealed record StockSnapshot(uint Number, StockStatus Status, StockRow[] Rows, BindingRow[] Bindings,
    bool CanBind) : INetMessage<StockSnapshot>
{
    internal NearbyRow[] Candidates { get; init; } = [];
    internal BaseLinkRow[] BaseLinks { get; init; } = [];
    internal LinkTargetRow[] LinkTargets { get; init; } = [];
    /// <summary>Another scan cycles to the next page of choices in this visit.</summary>
    internal bool OtherPages { get; init; }
    internal int Moved { get; init; }
    internal int Relays { get; init; }
    /// <summary>Chests a bind wrote, or the number of occupied bindings during a nearby scan.</summary>
    internal int Bound { get; init; }
    internal int Skipped { get; init; }
    internal PageRefund Refund { get; init; }
    /// <summary>The reader's pages, spare pages in the ledger and other stacks kept in it (only for binders).</summary>
    internal PageCounts Pages { get; init; }
    /// <summary>The host's binding limit, chest reach in metres, and cross-base link limit (<see cref="LedgerRules"/>).</summary>
    internal int Limit { get; init; } = LedgerRules.MaxBindings;
    internal int Reach { get; init; } = LedgerRules.ChestReach;
    internal int BaseLinkLimit { get; init; } = LedgerRules.MaxBaseLinks;
    /// <summary>How the opened ledger's home base is authorized for cross-base links (0.10.0).</summary>
    internal BaseAuthState HomeAuth { get; init; }
    /// <summary>Base name of this player's active prepared cross-base link, if any (empty for none).</summary>
    internal string PreparedBase { get; init; } = "";
    /// <summary>The stacks of the bound chest the request named, when the ledger reads it (0.8.1).</summary>
    internal ChestView? Chest { get; init; }
    internal const int MaxRows = 4096;
    /// <summary>The most bindings any ledger can hold (the host's limit is at most this).</summary>
    internal const int MaxBindings = LedgerRules.MaxBindingsCap;
    internal const int MaxLinkTargets = 64;
    internal const int MaxNameBytes = 80;
    // 0.10.0 (channel 11): 42 bytes from 0.8.2 + packed (BaseLinkLimit|HomeAuth) (1) + BaseLinks count (1) +
    // LinkTargets count (1) + PreparedBase length (1) = 46 bytes when empty. Pickers add the OtherPages flag.
    internal const int HeaderBytes = 46;
    // 0.8.1: each row's flags (one byte); 0.8.2: its look (four).
    internal const int RowBytes = 17 + ItemLook.Bytes;
    internal const int MaxBytes = (HeaderBytes + BaseAnchor.MaxNameBytes + MaxRows * RowBytes +
        MaxBindings * (27 + 2 * MaxNameBytes + 1 + BaseAnchor.MaxNameBytes) +
        MaxBindings * (2 + LedgerNames.MaxNicknameBytes) +
        LedgerRules.MaxBaseLinksCap * (16 + 1 + 1 + 1 + BaseAnchor.MaxNameBytes) +
        MaxLinkTargets * (16 + 1 + 1 + 1 + BaseAnchor.MaxNameBytes) +
        ChestView.HeaderBytes + ChestView.MaxSlots * ChestView.RowBytes + 3) & ~3;

    internal static StockSnapshot Notice(uint number, StockStatus status) => new(number, status, [], [], false);

    public void Encode(NetWriter w)
    {
        w.UInt32(Number).Byte((byte)Status).Bool(CanBind).Byte(checked((byte)Bindings.Length));
        foreach (var link in Bindings)
        {
            byte access = link.Present && link.Missing ? (byte)255 : (byte)link.Access;
            w.Guid(link.Id).String(link.Name).Byte(access).Bool(link.Paid).String(link.Nickname ?? "").String(link.BaseName ?? "");
        }
        w.Byte(checked((byte)Candidates.Length));
        foreach (var nearby in Candidates) w.Entity(nearby.Entity).UInt16(nearby.Distance).String(nearby.Name).String(nearby.BaseName ?? "");
        if (Status is StockStatus.Nearby or StockStatus.LinkTargets) w.Bool(OtherPages);
        w.Int32(Moved).Byte(checked((byte)Relays));
        w.Byte(checked((byte)Bound)).Byte(checked((byte)Skipped)).Byte((byte)Refund)
            .UInt16(Clamp(Pages.Carried)).UInt16(Clamp(Pages.Spare)).UInt16(Clamp(Pages.Stored));
        w.Byte(checked((byte)Limit)).Byte(checked((byte)Reach));
        byte crossMeta = (byte)((Math.Clamp(BaseLinkLimit, 0, 31) & 0x1F) | (((byte)HomeAuth & 0x07) << 5));
        w.Byte(crossMeta).String(PreparedBase ?? "");
        w.Byte(checked((byte)BaseLinks.Length));
        foreach (var bl in BaseLinks) w.Guid(bl.Id).Byte((byte)bl.Kind).Byte((byte)bl.State).String(bl.Name ?? "");
        w.Byte(checked((byte)LinkTargets.Length));
        foreach (var target in LinkTargets) w.Guid(target.TargetId).Byte((byte)target.Kind).Bool(target.Prepared).String(target.Name ?? "");
        w.Guid(Chest?.Binding ?? Guid.Empty);
        if (Chest is { } view)
        {
            w.Bool(view.TooLarge).UInt16(view.Slots).UInt16(checked((ushort)view.Rows.Length));
            foreach (var slot in view.Rows)
            {
                w.UInt16(slot.Position).UInt64(slot.Slot.Value).UInt32(slot.Item.Value).Int32(slot.Count).UInt32(slot.Shown.Value)
                    .Byte((byte)slot.Flags);
                slot.Look.Encode(w);
            }
        }
        w.UInt16(checked((ushort)Rows.Length));
        foreach (var row in Rows)
        {
            w.UInt32(row.Item.Value).Int64(row.Count).UInt32(row.Shown.Value).Byte((byte)row.Flags);
            row.Look.Encode(w);
        }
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
        {
            var id = r.Guid();
            var name = r.String(MaxNameBytes);
            var accessByte = r.Byte();
            var paid = r.Bool();
            var nickname = r.String(LedgerNames.MaxNicknameBytes);
            var baseName = r.String(BaseAnchor.MaxNameBytes);
            if (!Enum.IsDefined((BindingAccess)accessByte) || LedgerNames.Nickname(nickname) != nickname)
                throw new NetFormatException("Invalid bound chest.");
            var access = (BindingAccess)accessByte;
            bindings[i] = access switch
            {
                BindingAccess.InReach => new(id, name, Present: true, Paid: paid, Missing: false, Nickname: nickname, State: null, BaseName: baseName),
                BindingAccess.OutOfReach => new(id, name, Present: false, Paid: paid, Missing: false, Nickname: nickname, State: null, BaseName: baseName),
                BindingAccess.Missing => new(id, name, Present: false, Paid: paid, Missing: true, Nickname: nickname, State: null, BaseName: baseName),
                _ => new(id, name, Present: false, Paid: paid, Missing: false, Nickname: nickname, State: access, BaseName: baseName),
            };
        }

        var candidates = r.Byte();
        if (candidates > MaxBindings || (status != StockStatus.Nearby && candidates != 0))
            throw new NetFormatException("Invalid nearby chests.");
        var nearby = new NearbyRow[candidates];
        for (var i = 0; i < nearby.Length; i++)
        {
            var entity = r.Entity();
            var distance = r.UInt16();
            nearby[i] = new(entity, r.String(MaxNameBytes), distance, r.String(BaseAnchor.MaxNameBytes));
        }
        bool otherPages = (status is StockStatus.Nearby or StockStatus.LinkTargets) && r.Bool();
        var moved = r.Int32();
        var relays = r.Byte();
        if (moved < 0 || relays > LedgerReach.MaxRelays) throw new NetFormatException("Invalid moved count.");
        int bound = r.Byte(), skipped = r.Byte();
        var refund = (PageRefund)r.Byte();
        var pages = new PageCounts(r.UInt16(), r.UInt16(), r.UInt16());
        if (bound > MaxBindings || skipped > MaxBindings || !Enum.IsDefined(refund) || refund == PageRefund.NoRoom)
            throw new NetFormatException("Invalid page counts.");
        int limit = r.Byte(), reach = r.Byte();
        if (limit is < 1 or > MaxBindings || reach is < LedgerRules.MinChestReach or > LedgerRules.MaxChestReach)
            throw new NetFormatException("Invalid ledger rules.");
        byte crossMeta = r.Byte();
        int baseLinkLimit = crossMeta & 0x1F;
        var homeAuth = (BaseAuthState)((crossMeta >> 5) & 0x07);
        if (baseLinkLimit > LedgerRules.MaxBaseLinksCap || !Enum.IsDefined(homeAuth))
            throw new NetFormatException("Invalid cross-base metadata.");
        var preparedBase = r.String(BaseAnchor.MaxNameBytes);
        var baseLinkCount = r.Byte();
        if (baseLinkCount > LedgerRules.MaxBaseLinksCap) throw new NetFormatException("Invalid cross-base links.");
        var baseLinks = new BaseLinkRow[baseLinkCount];
        for (var i = 0; i < baseLinks.Length; i++)
        {
            var lid = r.Guid();
            var kind = (CrossBaseLinkKind)r.Byte();
            var state = (BaseLinkState)r.Byte();
            var lname = r.String(BaseAnchor.MaxNameBytes);
            if (lid == Guid.Empty || !Enum.IsDefined(kind) || !Enum.IsDefined(state))
                throw new NetFormatException("Invalid cross-base link.");
            baseLinks[i] = new(lid, kind, lname, state);
        }
        var targetCount = r.Byte();
        if (targetCount > MaxLinkTargets || (status != StockStatus.LinkTargets && targetCount != 0))
            throw new NetFormatException("Invalid cross-base link targets.");
        var linkTargets = new LinkTargetRow[targetCount];
        for (var i = 0; i < linkTargets.Length; i++)
        {
            var tid = r.Guid();
            var kind = (CrossBaseLinkKind)r.Byte();
            var prepared = r.Bool();
            var tname = r.String(BaseAnchor.MaxNameBytes);
            if (tid == Guid.Empty || !Enum.IsDefined(kind))
                throw new NetFormatException("Invalid cross-base link target.");
            linkTargets[i] = new(tid, kind, tname, prepared);
        }

        var chest = DecodeChest(ref r, status);
        var count = r.UInt16();
        if (count > MaxRows || (!HasRows(status) && count != 0)
            || r.Remaining < count * RowBytes || r.Remaining > count * RowBytes + 3)
            throw new NetFormatException("Invalid ledger stock.");

        var rows = new StockRow[count];
        for (var i = 0; i < rows.Length; i++)
        {
            var row = new StockRow(new ItemId(r.UInt32()), r.Int64(), new ItemId(r.UInt32()), (SlotFlags)r.Byte(), ItemLook.Decode(ref r));
            if (row.Item.IsNone || row.Count <= 0 || row.Shown == row.Item || (row.Flags & ~SlotFlags.Single) != 0)
                throw new NetFormatException("Invalid ledger entry.");
            rows[i] = row;
        }
        LedgerWire.End(ref r);
        return new(number, status, rows, bindings, canBind)
        {
            Candidates = nearby, BaseLinks = baseLinks, LinkTargets = linkTargets, OtherPages = otherPages,
            Moved = moved, Relays = relays, Bound = bound, Skipped = skipped, Refund = refund, Pages = pages,
            Limit = limit, Reach = reach, BaseLinkLimit = baseLinkLimit, HomeAuth = homeAuth, PreparedBase = preparedBase,
            Chest = chest
        };
    }

    private static ChestView? DecodeChest(ref NetReader r, StockStatus status)
    {
        var binding = r.Guid();
        if (binding == Guid.Empty) return null;
        bool tooLarge = r.Bool();
        int slots = r.UInt16(), count = r.UInt16();
        if (!(HasRows(status) || status == StockStatus.TooLarge) || slots > ChestView.MaxSlots || count > slots ||
            (tooLarge && count != 0) || r.Remaining < count * ChestView.RowBytes)
            throw new NetFormatException("Invalid chest view.");
        var rows = new ChestSlotRow[count];
        for (var i = 0; i < rows.Length; i++)
        {
            var row = new ChestSlotRow(r.UInt16(), new SlotId(r.UInt64()), new ItemId(r.UInt32()), r.Int32(), new ItemId(r.UInt32()),
                (SlotFlags)r.Byte(), ItemLook.Decode(ref r));
            if (row.Position >= slots || (i > 0 && row.Position <= rows[i - 1].Position) || row.Slot.IsNone || row.Item.IsNone ||
                row.Count <= 0 || row.Shown == row.Item || (row.Flags & ~SlotFlags.Single) != 0)
                throw new NetFormatException("Invalid chest slot.");
            rows[i] = row;
        }
        return new(binding, (ushort)slots, rows, tooLarge);
    }

    /// <summary>Statuses whose reply carries the ledger's contents.</summary>
    internal static bool HasRows(StockStatus status) => status is StockStatus.Ready or StockStatus.Unbound or
        StockStatus.Moved or StockStatus.NoMove or StockStatus.UnboundAll or StockStatus.Renamed or StockStatus.BagMoved or
        StockStatus.BagPartial or StockStatus.BagNoRoom or StockStatus.BagChanged or StockStatus.BagRefused or
        StockStatus.BaseAuthorized or StockStatus.LinkPrepared or StockStatus.BaseLinked or StockStatus.BaseUnlinked;

    private static ushort Clamp(int count) => (ushort)Math.Clamp(count, 0, ushort.MaxValue);

    // A binding's two names within one budget of at least 3 bytes: each keeps what it needs if the other leaves room, else
    // the nickname (the name the ledger shows) keeps at least half and the chest's own name the rest (none below 3 bytes).
    internal static BindingRow FitNames(BindingRow link, int bytes)
    {
        // CrossBase is derived from BaseName. Never make a remote binding look local to
        // the client just because the packet is small.
        if (link.CrossBase)
        {
            var label = bytes < 6 ? "?" : LedgerWire.FitName(link.BaseName, Math.Max(3, bytes / 3));
            link = link with { BaseName = label };
            bytes -= Encoding.UTF8.GetByteCount(label);
            if (bytes < 3) return link.Nicknamed ? link with { Name = "", Nickname = "?" } : link with { Name = "?" };
        }
        if (!link.Nicknamed) return link with { Name = LedgerWire.FitName(link.Name, bytes), Nickname = "" };
        int ownBytes = Encoding.UTF8.GetByteCount(link.Name);
        var nickname = LedgerWire.FitName(link.Nickname, Math.Max(3, Math.Max(bytes / 2, bytes - ownBytes)));
        int rest = bytes - Encoding.UTF8.GetByteCount(nickname);
        return link with { Nickname = nickname, Name = rest >= 3 ? LedgerWire.FitName(link.Name, rest) : "" };
    }

    // Link and nearby scans share space with existing links. Reserve half the packet for choices, even at 1 KiB.
    internal int PickerBytes(int byteLimit, out StockSnapshot packet)
    {
        packet = this;
        var writer = new NetWriter();
        Encode(writer);
        if (writer.Length > byteLimit / 2)
        {
            packet = this with { BaseLinks = BaseLinks.Select(b => b with { Name = LedgerWire.FitName(b.Name, 6) }).ToArray() };
            writer.Clear();
            packet.Encode(writer);
        }
        return writer.Length;
    }

    internal StockSnapshot FitPicker(int byteLimit, IEnumerable<LinkTargetRow> targets)
    {
        var bytes = PickerBytes(byteLimit, out var packet);
        var rows = new List<LinkTargetRow>();
        foreach (var target in targets)
        {
            bytes += 19 + Encoding.UTF8.GetByteCount(target.Name);
            if (bytes > (byteLimit & ~3)) break;
            rows.Add(target);
        }
        return packet with { LinkTargets = rows.ToArray() };
    }

    internal static StockSnapshot FromStock(uint number, IReadOnlyDictionary<ItemId, long> stock, int byteLimit,
        BindingRow[] bindings, bool canBind, StockStatus status, Func<ItemId, ItemId>? shown = null, ChestView? chest = null,
        IReadOnlySet<ItemId>? singles = null, IReadOnlyDictionary<ItemId, ItemLook>? looks = null,
        BaseLinkRow[]? baseLinks = null, BaseAuthState homeAuth = BaseAuthState.Unknown, string preparedBase = "")
    {
        var limit = Math.Min(byteLimit, MaxBytes) & ~3;
        var packet = new StockSnapshot(number, status, [], bindings, canBind)
        {
            Chest = chest,
            BaseLinks = baseLinks ?? [],
            HomeAuth = homeAuth,
            PreparedBase = preparedBase ?? ""
        };
        var header = new NetWriter();
        packet.Encode(header);
        if (header.Length > limit && chest is { Rows.Length: > 0 })
        {
            // A chest's stacks give way first: the stock and every binding stay, and the view says it did not fit.
            packet = packet with { Chest = chest with { Rows = [], TooLarge = true } };
            header.Clear();
            packet.Encode(header);
        }
        if (header.Length > limit && packet.BaseLinks.Length > 0)
        {
            packet = packet with
            {
                PreparedBase = "",
                BaseLinks = packet.BaseLinks.Select(bl => bl with { Name = LedgerWire.FitName(bl.Name, 12) }).ToArray()
            };
            header.Clear();
            packet.Encode(header);
        }
        if (header.Length > limit)
        {
            // Kiln clamps the channel to the host's configured message limit (as low as
            // 1 KiB). Keep every chest actionable, even if its displayed name must be shorter.
            // GUID (16), three length prefixes (name, nickname, baseName), access byte, paid bool = 21 bytes
            const int fixedBytesPerBinding = 16 + 1 + 1 + 1 + 1 + 1;
            if (bindings.Length == 0) return Notice(number, StockStatus.TooLarge);
            int viewBytes = packet.Chest is null ? 0 : ChestView.HeaderBytes;
            int linksBytes = packet.BaseLinks.Sum(bl => 16 + 1 + 1 + 1 + Encoding.UTF8.GetByteCount(bl.Name));
            int prepBytes = Encoding.UTF8.GetByteCount(packet.PreparedBase);
            int nameBytes = (limit - HeaderBytes - viewBytes - linksBytes - prepBytes) / bindings.Length - fixedBytesPerBinding;
            if (nameBytes < 3)
            {
                // An editor still needs the link ids to undo a link that pushed this
                // reading over the host's limit. Never send a partial list of bindings.
                if (packet.BaseLinks.Length > 0 && HeaderBytes + linksBytes <= limit)
                    return packet with { Status = StockStatus.TooLarge, Bindings = [], Chest = null };
                return Notice(number, StockStatus.TooLarge);
            }
            packet = packet with { Bindings = bindings.Select(link => FitNames(link, nameBytes)).ToArray() };
            header.Clear();
            packet.Encode(header);
        }

        var rows = new List<StockRow>();
        foreach (var (item, count) in stock)
        {
            if (item.IsNone || count <= 0) continue;
            if (rows.Count >= MaxRows) return packet with { Status = StockStatus.TooLarge };
            var face = shown?.Invoke(item) ?? default;
            rows.Add(new(item, count, face == item ? default : face,
                singles?.Contains(item) == true ? SlotFlags.Single : SlotFlags.None, looks?.GetValueOrDefault(item) ?? default));
        }
        if (header.Length + rows.Count * RowBytes > limit && packet.Chest is { Rows.Length: > 0 } view)
        {
            // The stock comes before one chest's stacks: they give way when that lets the stock fit. When the stock is too
            // large either way, the chest's stacks still come.
            var lighter = packet with { Chest = view with { Rows = [], TooLarge = true } };
            var measure = new NetWriter();
            lighter.Encode(measure);
            if (measure.Length + rows.Count * RowBytes <= limit) (packet, header) = (lighter, measure);
        }
        if (header.Length + rows.Count * RowBytes > limit) return packet with { Status = StockStatus.TooLarge };
        return packet with { Rows = rows.ToArray() };
    }
}
