using System.Globalization;
using Kiln;
using Kiln.TestKit;
using Xunit;

namespace KilnStorageTerminal.Tests;

// 0.8.2: moves within the backpack (Kiln's Items.MoveWithin, since Kiln 32.11): the request on the wire and its checks, the
// host's refusals before Kiln is asked, the answer each Kiln result becomes and its message, the gestures' plans, and the
// reflection binding (found on the Kiln 32.24 this builds against; off on an older one, with a note that says why).
public sealed class BackpackMoveTests
{
    private static readonly ItemId Wood = new(0x71), Stone = new(0x72), Sword = new(0x73), Bow = new(0x74);
    private static readonly EntityId Ledger = new(4321), Owner = new(77);
    private static readonly Guid Visit = Guid.NewGuid();

    private static SlotId At(int index) => SlotId.Of(new(600u + (uint)index / 8), index % 8);

    private static InventorySlot Empty(int index) =>
        new(At(index), default, 0, default, 0, null, InventoryCategory.Generic, 0, false, false, false, 0);

    private static InventorySlot Stack(int index, ItemId item, int count) => Empty(index) with { Item = item, Count = count };

    // a piece with its own item entity and stamp, as Items.Read lists gear
    private static InventorySlot Piece(int index, ItemId item, uint entity, bool equipped = false) =>
        Stack(index, item, 1) with
        {
            ItemEntity = new(entity), IsGear = true, IsEquipped = equipped,
            Ref = new(new(new(entity), 0x0123456700000000UL | entity), item)
        };

    // what the game leaves in a slot a stack left: the old item id at count 0
    private static InventorySlot Ghost(int index, ItemId item) => Stack(index, item, 0);

    private static BackpackRow Row(InventorySlot slot) => BackpackRow.Of(slot);

    // a move as a reader that saw these two slots asks for it
    private static LedgerItemRequest Move(InventorySlot from, InventorySlot to, int? quantity = null)
    {
        var a = Row(from);
        var b = Row(to);
        return new(7, LedgerItemAction.Rearrange, Ledger, a.Item, quantity ?? a.Count, a.Slot, a.ItemEntity, a.Stamp, a.Count, Visit,
            ToSlot: b.Slot, ToItem: b.Item, ToCount: b.Count, ToEntity: b.ItemEntity, ToStamp: b.Stamp);
    }

    private static LedgerItemRequest Wire(LedgerItemRequest request)
    {
        var w = new NetWriter();
        request.Encode(w);
        var r = new NetReader(w.WrittenSpan);
        return LedgerItemRequest.Decode(ref r);
    }

    // ---- the request ----

    [Fact]
    public void AMoveWithinTheBackpackSurvivesTheWire()
    {
        foreach (var move in new[]
                 {
                     Move(Stack(0, Wood, 20), Empty(5)), Move(Stack(0, Wood, 20), Stack(1, Wood, 30), 10),
                     Move(Stack(0, Wood, 20), Stack(2, Stone, 4)), Move(Piece(3, Sword, 901), Piece(4, Bow, 902)),
                     Move(Piece(3, Sword, 901), Empty(9))
                 })
        {
            Assert.True(move.Valid);
            Assert.Equal(move, Wire(move));
        }
    }

    [Fact]
    public void ABadMoveIsRefusedAndOtherRequestsCarryNoTarget()
    {
        var move = Move(Stack(0, Wood, 20), Stack(2, Stone, 4));
        var gear = Move(Piece(3, Sword, 901), Piece(4, Bow, 902));
        foreach (var bad in new[]
                 {
                     move with { ToSlot = move.BackpackSlot },        // the same slot
                     move with { ToSlot = default },                   // no target
                     move with { BackpackSlot = default },             // no source
                     move with { Quantity = 0 },
                     move with { Quantity = 21 },                      // more than the reader saw
                     move with { SeenCount = 0, Quantity = 0 },
                     move with { ToItem = default },                   // an empty target with a count
                     move with { ToCount = 0 },                        // an item with no count
                     move with { ToEntity = new(5) },                  // a piece with no stamp
                     move with { ToStamp = 9 },                        // a stamp with no piece
                     gear with { SeenCount = 2 },                      // a piece is one item
                     gear with { ToCount = 2 },
                     gear with { ToItem = default, ToCount = 0 },      // a piece in an empty slot
                     move with { Binding = Guid.NewGuid() },
                     move with { ChestSlot = At(1) }
                 })
        {
            Assert.False(bad.Valid, bad.ToString());
            Assert.Throws<NetFormatException>(() => Wire(bad));
        }

        var deposit = new LedgerItemRequest(1, LedgerItemAction.Deposit, Ledger, Wood, 1, At(0), SeenCount: 5, Visit: Visit);
        Assert.True(deposit.Valid);
        Assert.Equal(deposit, Wire(deposit));
        Assert.False((deposit with { ToSlot = At(3) }).Valid);
        Assert.False((deposit with { ToCount = 1 }).Valid);
        Assert.False((deposit with { ToStamp = 1 }).Valid);
    }

    [Fact]
    public void TheBackpackSaysWhetherTheHostMovesWithinIt()
    {
        var rows = Enumerable.Range(0, BackpackSnapshot.MaxRows).Select(i => Row(Stack(i, Wood, 1 + i))).ToArray();
        foreach (var state in Enum.GetValues<BackpackMoveState>())
        {
            var assembler = new BackpackAssembler();
            BackpackSnapshot? whole = null;
            var parts = new BackpackSnapshot(9, true, rows) { Moves = state }.Split(1024);
            Assert.InRange(parts.Length, 2, BackpackSnapshot.MaxParts);
            foreach (var part in parts)
            {
                var w = new NetWriter();
                part.Encode(w);
                while (w.Length % 4 != 0) w.Byte(0);
                Assert.InRange(w.Length, 1, 1024);
                var r = new NetReader(w.WrittenSpan);
                whole = assembler.Accept(BackpackSnapshot.Decode(ref r)) ?? whole;
            }
            Assert.Equal(state, whole!.Moves);
            Assert.Equal(rows, whole.Rows);
        }
        Assert.Equal(BackpackMoveState.NeedsKiln, new BackpackSnapshot(1, true, []).Moves);

        // parts that disagree make no backpack
        var split = new BackpackSnapshot(10, true, rows) { Moves = BackpackMoveState.Available }.Split(1024);
        split[^1] = split[^1] with { Moves = BackpackMoveState.Off };
        var mixed = new BackpackAssembler();
        BackpackSnapshot? last = null;
        foreach (var part in split) last = mixed.Accept(part) ?? last;
        Assert.False(last!.Readable);

        foreach (var bad in new[]
                 {
                     new BackpackSnapshot(11, true, []) { Moves = (BackpackMoveState)7 },
                     BackpackSnapshot.Empty(12) with { Moves = BackpackMoveState.Available }
                 })
        {
            var w = new NetWriter();
            bad.Encode(w);
            Assert.Throws<NetFormatException>(() => { var r = new NetReader(w.WrittenSpan); BackpackSnapshot.Decode(ref r); });
        }
    }

    // ---- the host ----

    [Fact]
    public void TheHostChecksBothSlotsBeforeAskingKiln()
    {
        StockStatus Check(InventorySlot from, InventorySlot to, int? quantity = null, InventorySlot? fromNow = null,
            InventorySlot? toNow = null) =>
            LedgerCirculation.RearrangeCheck(Move(from, to, quantity), fromNow ?? from, toNow ?? to);

        var wood = Stack(0, Wood, 20);
        // moved, merged, swapped, a piece into an empty slot or swapped with another, half a stack moved or merged
        Assert.Equal(StockStatus.Ready, Check(wood, Empty(5)));
        Assert.Equal(StockStatus.Ready, Check(wood, Stack(1, Wood, 30)));
        Assert.Equal(StockStatus.Ready, Check(wood, Stack(2, Stone, 4)));
        Assert.Equal(StockStatus.Ready, Check(Piece(3, Sword, 901), Empty(5)));
        Assert.Equal(StockStatus.Ready, Check(Piece(3, Sword, 901), Piece(4, Bow, 902)));
        Assert.Equal(StockStatus.Ready, Check(wood, Empty(5), 10));
        Assert.Equal(StockStatus.Ready, Check(wood, Stack(1, Wood, 30), 10));
        // an empty slot that keeps an old item id is empty, as the reader saw it (Kiln refuses one the game's selection names)
        Assert.Equal(StockStatus.Ready, Check(wood, Ghost(5, Stone)));

        // equipped slots stay where they are, either side
        Assert.Equal(StockStatus.BagRefused, Check(Piece(3, Sword, 901, equipped: true), Empty(5)));
        Assert.Equal(StockStatus.BagRefused, Check(wood, Piece(4, Bow, 902, equipped: true)));
        // a piece of gear Kiln cannot check by its stamp
        var unstamped = Piece(3, Sword, 901) with { Ref = default };
        Assert.Equal(StockStatus.BagRefused, LedgerCirculation.RearrangeCheck(
            Move(Piece(3, Sword, 901), Empty(5)) with { Stamp = 0 }, unstamped, Empty(5)));
        // not a backpack page's slot, or not this request's slots
        Assert.Equal(StockStatus.BagRefused, Check(wood, Empty(5), toNow: Empty(5) with { Category = InventoryCategory.Equipment }));
        Assert.Equal(StockStatus.BagRefused, Check(wood, Empty(5), toNow: Empty(6)));

        // a slot that no longer holds what the reader saw
        Assert.Equal(StockStatus.BagChanged, Check(wood, Empty(5), fromNow: wood with { Count = 19 }));
        Assert.Equal(StockStatus.BagChanged, Check(wood, Empty(5), fromNow: Ghost(0, Wood)));
        Assert.Equal(StockStatus.BagChanged, Check(wood, Empty(5), fromNow: Stack(0, Stone, 20)));
        Assert.Equal(StockStatus.BagChanged, Check(wood, Empty(5), toNow: Stack(5, Stone, 1)));
        Assert.Equal(StockStatus.BagChanged, Check(wood, Stack(1, Wood, 30), toNow: Stack(1, Wood, 31)));
        Assert.Equal(StockStatus.BagChanged, Check(wood, Stack(1, Wood, 30), toNow: Empty(1)));
        Assert.Equal(StockStatus.BagChanged, Check(Piece(3, Sword, 901), Empty(5), fromNow: Piece(3, Sword, 905)));
        Assert.Equal(StockStatus.BagChanged, Check(wood, Piece(4, Bow, 902), toNow: Piece(4, Bow, 906)));

        // part of a stack goes only into an empty slot or onto the same item, as in the game
        Assert.Equal(StockStatus.BagNoRoom, Check(wood, Stack(2, Stone, 4), 10));
        Assert.Equal(StockStatus.BagNoRoom, Check(wood, Piece(4, Bow, 902), 19));
        // another request's action
        Assert.Equal(StockStatus.BagRefused, LedgerCirculation.RearrangeCheck(
            Move(wood, Empty(5)) with { Action = LedgerItemAction.Deposit }, wood, Empty(5)));
    }

    [Fact]
    public void EachKilnResultBecomesAnAnswer()
    {
        StockStatus Outcome(ItemsStatus status, int done = 0) => LedgerCirculation.BagOutcome(
            new MoveResult(status, MoveKind.Stack, Owner, Owner, 5, done, 0, [], "", 0, false, 0, false));

        Assert.Equal(StockStatus.BagMoved, Outcome(ItemsStatus.Done, 5));
        Assert.Equal(StockStatus.BagPartial, Outcome(ItemsStatus.Partial, 2));
        Assert.Equal(StockStatus.BagNoRoom, Outcome(ItemsStatus.Partial));
        Assert.Equal(StockStatus.BagNoRoom, Outcome(ItemsStatus.NoRoom));
        Assert.Equal(StockStatus.BagChanged, Outcome(ItemsStatus.SlotChanged));
        Assert.Equal(StockStatus.BagMovesOff, Outcome(ItemsStatus.Unavailable));
        Assert.Equal(StockStatus.BagMovesOff, Outcome(ItemsStatus.Dropped));
        foreach (var refused in new[] { ItemsStatus.Refused, ItemsStatus.Filtered, ItemsStatus.Invalid, ItemsStatus.NoInventory })
            Assert.Equal(StockStatus.BagRefused, Outcome(refused));
        // every answer but "off" comes with a fresh reading of the stock (and so of the backpack)
        foreach (var status in new[] { StockStatus.BagMoved, StockStatus.BagPartial, StockStatus.BagNoRoom, StockStatus.BagChanged,
                     StockStatus.BagRefused })
            Assert.True(StockSnapshot.HasRows(status));
        Assert.False(StockSnapshot.HasRows(StockStatus.BagMovesOff));
    }

    [Fact]
    public void AMoveNeedsTheReadersOwnVisitInOrder()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        var owner = kiln.Players.Join("Owner", rights: PlayerPermissions.AccessInventories);
        var other = kiln.Players.Join("Other", rights: PlayerPermissions.AccessInventories);
        kiln.Spawned.AddTemplate(LedgerCirculation.LedgerTemplate, TemplateKind.Prop);
        kiln.Step();
        kiln.As(mod, () =>
        {
            var placed = Spawn.TryEntity(LedgerCirculation.LedgerTemplate, new(1, 3, 5));
            Assert.True(placed.Ok, placed.Reason);
            var book = new LedgerCirculation();
            var visit = Assert.IsType<LedgerOpened>(book.Observe(owner.Entity, placed.Entity)).Visit;
            var move = Move(Stack(0, Wood, 20), Empty(5)) with { Ledger = placed.Entity, Visit = visit };
            StockStatus Send(EntityId who, LedgerItemRequest request)
            {
                var task = book.TransferItem(who, request, StockSnapshot.MaxBytes);
                Assert.True(task.IsCompleted);
                return task.Result.Status;
            }

            Assert.Equal(StockStatus.AccessDenied, Send(owner.Entity, move with { ToSlot = move.BackpackSlot }));
            Assert.Equal(StockStatus.AccessDenied, Send(EntityId.None, move));
            Assert.Equal(StockStatus.OpenLedger, Send(other.Entity, move));
            Assert.Equal(StockStatus.OpenLedger, Send(owner.Entity, move with { Visit = Guid.NewGuid() }));
            // TestKit has no base service: a valid move stops at the reader's checks, before the backpack is read
            Assert.Equal(StockStatus.Unavailable, Send(owner.Entity, move));
            // a replayed number, and one too soon after the last change
            Assert.Equal(StockStatus.Busy, Send(owner.Entity, move));
            Assert.Equal(StockStatus.Busy, Send(owner.Entity, move with { Number = 8 }));
        });
    }

    // ---- Kiln's moves, bound by reflection ----

    private static class Kiln3211Items
    {
        internal static int Calls;
        public static bool MovesWithinAvailable => true;

        public static Task<MoveResult> MoveWithin(EntityId owner, InventorySlot expected, InventorySlot destination, int count,
            MoveOptions options = MoveOptions.None)
        {
            Calls++;
            return Task.FromResult(new MoveResult(ItemsStatus.Done, MoveKind.Stack, owner, owner, count, count, 1, [], "", 0, false, 0,
                false));
        }
    }

    private static class Kiln329Items
    {
        public static bool CheckedMovesAvailable => true;
    }

    private static class OddItems
    {
        public static bool MovesWithinAvailable => true;

        public static MoveResult MoveWithin(EntityId owner, InventorySlot expected, InventorySlot destination, int count,
            MoveOptions options) => new(ItemsStatus.Done, MoveKind.Stack, owner, owner, count, count, 1, [], "", 0, false, 0, false);
    }

    [Fact]
    public async Task TheMovesBindToKilnsSignatureOnly()
    {
        var (move, ready) = BackpackMoves.Bind(typeof(Kiln3211Items));
        Assert.NotNull(move);
        Assert.True(ready!());
        var result = await move!(Owner, Stack(0, Wood, 20), Empty(5), 20, MoveOptions.None);
        Assert.Equal((ItemsStatus.Done, 20, 1), (result.Status, result.Done, Kiln3211Items.Calls));
        Assert.Equal((null, null), BackpackMoves.Bind(typeof(Kiln329Items)));
        Assert.Equal((null, null), BackpackMoves.Bind(typeof(OddItems)));
    }

    [Fact]
    public async Task OnTheKilnThisBuildsAgainstTheMovesAreBound()
    {
        // 0.9.0 builds against Kiln 32.24, which has Items.MoveWithin: the binding finds it. The test kit runs no moves
        // (Items.MovesWithinAvailable is false offline), so they are off: a move answers without asking Kiln and says why.
        Assert.True(BackpackMoves.Installed);
        Assert.False(BackpackMoves.Available);
        Assert.Equal(BackpackMoveState.Off, BackpackMoves.State);
        var result = await BackpackMoves.Move(Owner, Stack(0, Wood, 20), Empty(5), 20);
        Assert.Equal(ItemsStatus.Unavailable, result.Status);
        Assert.DoesNotContain(BackpackMoves.KilnVersion, result.Message);
        Assert.Contains("0.2.0-dev.32.11", TerminalPanel.MovesNote(BackpackMoveState.NeedsKiln));
        Assert.Contains("isn’t available", TerminalPanel.MovesNote(BackpackMoveState.Off));
        Assert.Null(TerminalPanel.MovesNote(BackpackMoveState.Available));
    }

    // ---- the gestures ----

    private static TerminalPanel.BagMove? Plan(BackpackRow from, BackpackRow to, int count, int? limit, out string? refusal) =>
        TerminalPanel.PlanBagMove(from, to, 1, 6, count, limit, "Wood", "Iron Bow", out refusal);

    private static TerminalPanel.BagMove Plan(BackpackRow from, BackpackRow to, int? count = null, int? limit = null)
    {
        var move = Plan(from, to, count ?? from.Count, limit, out var refusal);
        Assert.Null(refusal);
        return Assert.IsType<TerminalPanel.BagMove>(move);
    }

    private static string Refusal(BackpackRow from, BackpackRow to, int? count = null, int? limit = null)
    {
        Assert.Null(Plan(from, to, count ?? from.Count, limit, out var refusal));
        return Assert.IsType<string>(refusal);
    }

    [Fact]
    public void ADragMovesMergesOrSwapsAsTheGameDoes()
    {
        BackpackRow wood = Row(Stack(0, Wood, 20)), empty = Row(Empty(5)), more = Row(Stack(1, Wood, 30)), stone = Row(Stack(2, Stone, 4));
        BackpackRow sword = Row(Piece(3, Sword, 901)), bow = Row(Piece(4, Bow, 902)), sword2 = Row(Piece(6, Sword, 903));

        Assert.Equal((TerminalPanel.BagMoveKind.Move, 20), (Plan(wood, empty).Kind, Plan(wood, empty).Count));
        Assert.Equal(TerminalPanel.BagMoveKind.Merge, Plan(wood, more).Kind);
        Assert.Equal(TerminalPanel.BagMoveKind.Merge, Plan(wood, more, limit: 50).Kind);
        Assert.Equal(TerminalPanel.BagMoveKind.Swap, Plan(wood, stone).Kind);
        Assert.Equal(TerminalPanel.BagMoveKind.Move, Plan(sword, empty).Kind);
        Assert.Equal(TerminalPanel.BagMoveKind.Swap, Plan(sword, bow).Kind);
        // two pieces of one item swap: gear never merges
        Assert.Equal(TerminalPanel.BagMoveKind.Swap, Plan(sword, sword2).Kind);
        // a count is 1 to the stack's
        Assert.Equal(20, Plan(wood, empty, 99).Count);
        Assert.Equal(1, Plan(wood, empty, 0).Count);

        Assert.Equal("The stack in slot 6 is full.", Refusal(wood, more, limit: 30));
        Assert.Equal(TerminalPanel.WholeStackSwaps, Refusal(wood, stone, 10));
        Assert.Equal(TerminalPanel.EquippedStays, Refusal(Row(Piece(3, Sword, 901, equipped: true)), empty));
        Assert.Equal(TerminalPanel.EquippedStays, Refusal(wood, Row(Piece(4, Bow, 902, equipped: true))));
        Assert.Contains("cannot check", Refusal(Row(Piece(3, Sword, 901) with { Ref = default }), empty));
        // nothing to say for a drop on itself or from an empty slot
        Assert.Null(Plan(wood, wood, 20, null, out var self));
        Assert.Null(self);
        Assert.Null(Plan(empty, wood, 1, null, out var none));
        Assert.Null(none);
    }

    [Fact]
    public void ShiftMovesHalfTheStack()
    {
        Assert.Equal(20, TerminalPanel.BagDragCount(Row(Stack(0, Wood, 20)), half: false));
        Assert.Equal(10, TerminalPanel.BagDragCount(Row(Stack(0, Wood, 20)), half: true));
        Assert.Equal(4, TerminalPanel.BagDragCount(Row(Stack(0, Wood, 7)), half: true));
        Assert.Equal(1, TerminalPanel.BagDragCount(Row(Stack(0, Wood, 1)), half: true));
        Assert.Equal(0, TerminalPanel.BagDragCount(Row(Empty(0)), half: true));
    }

    [Fact]
    public void APlannedMoveIsARequestTheHostTakes()
    {
        var slots = new[] { Stack(0, Wood, 20), Stack(1, Wood, 30), Stack(2, Stone, 4), Piece(3, Sword, 901), Piece(4, Bow, 902), Empty(5) };
        foreach (var (a, b, count) in new[] { (0, 5, 20), (0, 5, 10), (0, 1, 20), (0, 1, 7), (0, 2, 20), (3, 4, 1), (3, 5, 1), (2, 3, 4) })
        {
            var move = Plan(Row(slots[a]), Row(slots[b]), count);
            var request = TerminalPanel.BagMoveRequest(9, Ledger, move) with { Visit = Visit };
            Assert.True(request.Valid, request.ToString());
            Assert.Equal(request, Wire(request));
            Assert.Equal(StockStatus.Ready, LedgerCirculation.RearrangeCheck(request, slots[a], slots[b]));
        }
    }

    [Fact]
    public void ADropSaysWhatItWillDo()
    {
        BackpackRow wood = Row(Stack(0, Wood, 20)), empty = Row(Empty(5));
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal("Move to slot 6", TerminalPanel.BagDropTip(Plan(wood, empty)));
            Assert.Equal("Move 10 to slot 6", TerminalPanel.BagDropTip(Plan(wood, empty, 10)));
            Assert.Equal("Add 20 to this stack", TerminalPanel.BagDropTip(Plan(wood, Row(Stack(1, Wood, 30)))));
            Assert.Equal("Swap with Iron Bow", TerminalPanel.BagDropTip(Plan(wood, Row(Stack(2, Stone, 4)))));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void EachAnswerHasAClearMessage()
    {
        BackpackRow wood = Row(Stack(0, Wood, 20)), empty = Row(Empty(5)), more = Row(Stack(1, Wood, 30)), stone = Row(Stack(2, Stone, 4));
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            (string, bool) Say(TerminalPanel.BagMove move, StockStatus status, int moved) => TerminalPanel.BagMoveMessage(move, status, moved);

            Assert.Equal(("Moved to slot 6.", false), Say(Plan(wood, empty), StockStatus.BagMoved, 20));
            Assert.Equal(("Moved 10 to slot 6.", false), Say(Plan(wood, empty, 10), StockStatus.BagMoved, 10));
            Assert.Equal(("Added 20 to the stack in slot 6.", false), Say(Plan(wood, more), StockStatus.BagMoved, 20));
            Assert.Equal(("Swapped slots 1 and 6.", false), Say(Plan(wood, stone), StockStatus.BagMoved, 20));
            Assert.Equal(("Added 5 to the stack in slot 6. It is full now; 15 stayed in slot 1.", false),
                Say(Plan(wood, more), StockStatus.BagPartial, 5));
            Assert.Equal(("The stack in slot 6 is full.", true), Say(Plan(wood, more), StockStatus.BagNoRoom, 0));
            Assert.Equal((TerminalPanel.WholeStackSwaps, true), Say(Plan(wood, empty, 10), StockStatus.BagNoRoom, 0));
            var (changed, changedWarn) = Say(Plan(wood, empty), StockStatus.BagChanged, 0);
            Assert.True(changedWarn);
            Assert.Contains("changed", changed);
            Assert.Contains("read it again", changed);
            var (refused, refusedWarn) = Say(Plan(wood, stone), StockStatus.BagRefused, 0);
            Assert.True(refusedWarn);
            Assert.Contains("equipped or selected", refused);
            Assert.Equal((TerminalPanel.MovesNote(BackpackMoveState.Off)!, true), Say(Plan(wood, empty), StockStatus.BagMovesOff, 0));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void ACarriedStackHasItsOwnHints()
    {
        var pad = TerminalPanel.HintsFor(TerminalPanel.PageMode.Carry, pad: true, steps: true);
        Assert.Equal([(UiHintAction.Confirm, "Put here"), (UiHintAction.Back, "Let go")], pad.Select(hint => (hint.Action, hint.Label)));
        Assert.Equal("Close", TerminalPanel.HintsFor(TerminalPanel.PageMode.Carry, pad: false, steps: true)[^1].Label);
    }
}
