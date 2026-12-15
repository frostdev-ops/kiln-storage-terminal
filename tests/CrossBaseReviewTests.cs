using Kiln;
using Xunit;
using static KilnStorageTerminal.Tests.CrossBaseWorld;

namespace KilnStorageTerminal.Tests;

[Collection(nameof(LedgerRulesTests))]
public sealed class CrossBaseReviewTests
{
    [Fact]
    public void DisabledLinkStatusTakesPriorityOverInstructionsToAuthorizeAnUnassignedBase()
    {
        var w = new CrossBaseWorld();
        w.Members.Clear();
        try
        {
            LedgerRules.Settings = new() { MaxBaseLinks = 0 };
            Assert.Contains("disabled", LedgerCrossBaseCommands.Status(w, Who));
            Assert.Equal(StockStatus.CrossBaseDisabled, w.Do(LedgerAction.ScanLinkTargets).Status);
            Assert.Empty(w.Data);
        }
        finally { LedgerRules.Settings = new(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoteChoiceCannotBecomeALocalBindingWhenBasesMerge(bool duringPayment)
    {
        var w = new CrossBaseWorld();
        w.AddBase(B, "Outpost", 11);
        w.Props[Outpost] = w.Props[Outpost] with { Position = new(11, 0, 0) };
        w.Props[Chest] = w.Props[Chest] with { Position = new(6, 0, 0) };
        w.Link();
        Assert.Contains(w.Do(LedgerAction.ScanNearby).Candidates, row => row.Entity == Chest && row.BaseName == "Outpost");
        void Merge()
        {
            w.AddBase(A, "Combined", 0, A, B);
            w.Bases.Remove(B);
            w.Locations[Outpost] = w.Locations[Relay] = w.Locations[Chest] = A;
            w.Members[B] = new(90, []);
        }
        if (duringPayment) w.AfterMove = Merge;
        else Merge();
        var result = await w.Change(LedgerAction.BindNearby, Chest);
        Assert.Equal(0, result.Bound);
        Assert.Empty(w.Do().Bindings);
        Assert.Equal(3, w.Slots[Who][0].Count);
        Assert.Equal(duringPayment ? 2 : 0, w.Moves.Count);
    }

    [Fact]
    public async Task MergedBaseKeepsLocalStockButRespectsEveryRecordForExistingRemoteBindings()
    {
        var w = new CrossBaseWorld();
        w.AddBase(B, "Outpost", 11);
        w.Props[Outpost] = w.Props[Outpost] with { Position = new(11, 0, 0) };
        w.Props[Chest] = w.Props[Chest] with { Position = new(6, 0, 0) };
        var id = await w.BindRemote();
        LedgerCirculation.Bind(w, w.Props[Root], w.Props[Local]);
        w.AddBase(A, "Combined", 0, A, B);
        w.Bases.Remove(B);
        w.Locations[Outpost] = w.Locations[Relay] = w.Locations[Chest] = A;
        w.Members[B] = new(90, []);
        var stock = w.Do(id: id);
        Assert.Null(stock.Chest);
        Assert.Equal(5, Assert.Single(stock.Rows).Count);
        Assert.Equal(BindingAccess.NoAccess, Assert.Single(stock.Bindings, b => b.Id == id).Access);
        Assert.Equal(StockStatus.AccessDenied, (await w.Server.Transfer(Who, w.Request(LedgerAction.TakeChest, id), 4096)).Status);
        w.Members[B] = new(90, [42]);
        Assert.Equal(10, Assert.Single(w.Do().Rows).Count);
        try
        {
            LedgerRules.Settings = new() { MaxBaseLinks = 0 };
            Assert.Equal(5, Assert.Single(w.Do().Rows).Count);
        }
        finally { LedgerRules.Settings = new(); }
    }

    [Fact]
    public void AClaimOwnerCanStillRevokeTheirOwnGrantWhenAnotherAltarJoinsTheGroup()
    {
        var w = new CrossBaseWorld { Admin = true };
        w.Members.Remove(A);
        Assert.Equal(StockStatus.BaseAuthorized, w.Do(LedgerAction.AuthorizeBase).Status);
        var guest = w.Player with { SteamId = 97, AccountId = 109 };
        Assert.True(CrossBasePolicy.TrySetTrust(w, w.Player, w.Bases[A], guest, true).Ok);
        w.AddBase(A, "Merged", 0, A, B);
        w.Bases.Remove(B);
        w.Members.Remove(A);
        w.Members[B] = new(99, [97]);
        Assert.True(CrossBasePolicy.TrySetTrust(w, w.Player, w.Bases[A], guest, false).Ok);
        Assert.Equal(StockStatus.AccessDenied, CrossBasePolicy.CheckAccess(w, guest, w.Bases[A]));
        Assert.True(CrossBasePolicy.TryUnclaimBase(w, w.Player, w.Bases[A]).Ok);
        Assert.Equal(99ul, w.Members[B].Owner);
        Assert.Empty(CrossBasePolicy.ReadClaims(w)!.Claims);
    }

    [Fact]
    public void OnlyTheVisitedAndOwnedClaimCanBeReleasedAfterTwoClaimsMerge()
    {
        var w = new CrossBaseWorld { Admin = true };
        w.Members.Clear();
        var owner = w.Player;
        Assert.Equal(StockStatus.BaseAuthorized, w.Do(LedgerAction.AuthorizeBase).Status);
        w.Player = owner with { SteamId = 99, AccountId = 104 };
        w.Open(Outpost);
        Assert.Equal(StockStatus.BaseAuthorized, w.Do(LedgerAction.AuthorizeBase).Status);
        w.AddBase(A, "Merged", 0, A, B);
        w.Bases.Remove(B);
        w.Members.Clear();
        w.Player = owner;
        w.Open(Root);
        Assert.True(CrossBasePolicy.TryUnclaimBase(w, owner, w.Bases[A]).Ok);
        var remaining = Assert.Single(CrossBasePolicy.ReadClaims(w)!.Claims);
        Assert.Equal(B.Value, Assert.Single(remaining.AltarIds));
        Assert.Equal(99ul, remaining.Owner.SteamId);
        Assert.Equal(StockStatus.AccessDenied, CrossBasePolicy.CheckAccess(w, owner, w.Bases[A]));
    }

    [Fact]
    public async Task FailedBindingSaveReturnsTheNewlyPaidPageAndKeepsExistingPages()
    {
        var w = new CrossBaseWorld();
        w.Link();
        w.Do(LedgerAction.ScanNearby);
        await w.Change(LedgerAction.BindNearby, Local);
        w.Do(LedgerAction.ScanNearby);
        w.FailNextLedgerWrite = true;
        Assert.Equal(StockStatus.Unavailable, (await w.Change(LedgerAction.BindNearby, Chest)).Status);
        Assert.Equal(2, w.Slots[Who][0].Count);
        Assert.Equal(1, w.Slots[Root][0].Count);
        Assert.Single(w.Do().Bindings);
        Assert.False(w.Data.ContainsKey((Chest, LedgerCirculation.ChestKey)));
    }

    [Fact]
    public async Task TakeBackUsesTheCheckedSparePageStackAfterAnInterruptedBind()
    {
        var w = new CrossBaseWorld();
        w.Link();
        w.Do(LedgerAction.ScanNearby);
        w.AfterMove = () => w.Server.Forget(Who);
        await w.Change(LedgerAction.BindNearby, Chest);
        w.AfterMove = null;
        w.Open(Root);
        Assert.Equal(1, (await w.Change(LedgerAction.TakeBack)).Moved);
        Assert.Equal(3, w.Slots[Who][0].Count);
        Assert.Empty(w.Do().Bindings);
    }

    [Fact]
    public async Task CancelledPagePaymentReleasesBothLocksAndAllowsRescan()
    {
        var w = new CrossBaseWorld();
        w.Link();
        w.Do(LedgerAction.ScanNearby);
        var hold = new TaskCompletionSource<MoveResult>();
        w.PendingMove = hold.Task;
        var first = w.Change(LedgerAction.BindNearby, Chest);
        Assert.False(first.IsCompleted);
        Assert.Equal(StockStatus.Busy, (await w.Change(LedgerAction.BindNearby, Chest)).Status);
        Assert.Equal(StockStatus.Busy, w.Do(LedgerAction.UnlinkBase, w.Do().BaseLinks[0].Id).Status);
        hold.SetCanceled(TestContext.Current.CancellationToken);
        Assert.Equal(StockStatus.Unavailable, (await first).Status);
        Assert.Empty(w.Moves);
        w.PendingMove = null;
        w.Do(LedgerAction.ScanNearby);
        Assert.Equal(1, (await w.Change(LedgerAction.BindNearby, Chest)).Bound);
    }

    [Fact]
    public async Task OldPaymentCompletionCannotClearTheNewWorldsInFlightPayment()
    {
        var w = new CrossBaseWorld();
        w.Link();
        w.Do(LedgerAction.ScanNearby);
        var old = new TaskCompletionSource<MoveResult>();
        w.PendingMove = old.Task;
        var beforeStop = w.Change(LedgerAction.BindNearby, Chest);
        w.Server.Clear();
        w.Open(Root);
        w.Do(LedgerAction.ScanNearby);
        var current = new TaskCompletionSource<MoveResult>();
        w.PendingMove = current.Task;
        var afterStart = w.Change(LedgerAction.BindNearby, Chest);
        old.SetCanceled(TestContext.Current.CancellationToken);
        Assert.Equal(StockStatus.Unavailable, (await beforeStop).Status);
        Assert.Equal(StockStatus.Busy, (await w.Change(LedgerAction.UnbindAll)).Status);
        current.SetCanceled(TestContext.Current.CancellationToken);
        Assert.Equal(StockStatus.Unavailable, (await afterStart).Status);
        Assert.Empty(w.Do().Bindings);
    }

    [Fact]
    public async Task AWithdrawalStopsIfTheLedgerAndReaderChangeHomeBetweenStacks()
    {
        var w = new CrossBaseWorld();
        LedgerCirculation.Bind(w, w.Props[Root], w.Props[Local]);
        w.Slots[Local] = [Slot(Local, Wood, 2), Slot(Local, Wood, 4, 1)];
        w.AfterMove = () => w.Locations[Who] = w.Locations[Root] = w.Locations[Local] = C;
        var req = new LedgerItemRequest(w.Next(), LedgerItemAction.Withdraw, Root, Wood, 6, Visit: w.Visit.Visit);
        var response = await w.Server.TransferItem(Who, req, 4096);
        Assert.Equal(StockStatus.OutsideBase, response.Status);
        Assert.Equal(2, response.Moved);
        Assert.Single(w.Moves);
    }

    [Fact]
    public async Task LegacyBindingKeepsItsNicknameAndPageWhenLinksAreAddedAndRemoved()
    {
        var w = new CrossBaseWorld();
        var id = Guid.NewGuid();
        w.SetEntityData(Root, LedgerCirculation.BindingsKey, new { SpawnTime = 27, Position = w.Props[Root].Position,
            Chests = new[] { new { Id = id, Template = ChestTemplate, Name = "Wood", Paid = true, Nickname = "Old" } } });
        w.SetEntityData(Local, LedgerCirculation.ChestKey, new { Id = id, SpawnTime = 27 });
        w.Slots[Root] = [Slot(Root, Page, 1)];
        var link = Assert.Single(w.Link().BaseLinks);
        w.Server = new(w);
        w.Open(Root);
        var binding = Assert.Single(w.Do(LedgerAction.UnlinkBase, link.Id).Bindings);
        Assert.True(binding.Present && binding.Paid && !binding.CrossBase);
        Assert.Equal("Old", binding.Nickname);
        Assert.Equal(PageRefund.Returned, (await w.Change(LedgerAction.Unbind, id: id)).Refund);
    }

    [Fact]
    public void LinkedRelaysStayDistinctWhenChoosingWhichOneToUnlink()
    {
        var w = new CrossBaseWorld();
        w.Link(CrossBaseLinkKind.Relay);
        w.Place(new(2250), B, 80, w.Props[Relay].Template!.Value, LedgerReach.RelayTemplate);
        var links = w.Link(CrossBaseLinkKind.Relay).BaseLinks;
        Assert.Equal(2, links.Select(row => row.Name).Distinct().Count());
        Assert.Contains(links, row => row.Name.Contains("111", StringComparison.Ordinal));
        Assert.Contains(links, row => row.Name.Contains("80", StringComparison.Ordinal));
    }

    [Fact]
    public void ABridgeWhoseBorderMovedReportsDistanceInsteadOfPermissionLoss()
    {
        var w = new CrossBaseWorld();
        w.AddBase(B, "Outpost", 64);
        w.Link(CrossBaseLinkKind.AdjacentBase);
        w.AddBase(B, "Outpost", 100);
        var row = Assert.Single(w.Do().BaseLinks);
        Assert.Equal("Out of reach", TerminalPanel.BaseLinkStateDisplay(row.State).Words);
    }

    [Fact]
    public void CondensedPacketsStillIdentifyRemoteChestsAndPermitLinkRecovery()
    {
        var bindings = Enumerable.Range(0, 32)
            .Select(_ => new BindingRow(Guid.NewGuid(), new string('x', 64), false,
                Nickname: "Store", State: BindingAccess.NoAccess, BaseName: "Outpost")).ToArray();
        var links = Enumerable.Range(0, LedgerRules.MaxBaseLinksCap)
            .Select(_ => new BaseLinkRow(Guid.NewGuid(), CrossBaseLinkKind.Relay, "Outpost", BaseLinkState.Disabled)).ToArray();
        foreach (var count in new[] { 1, links.Length })
        {
            var stock = StockSnapshot.FromStock(1, new Dictionary<ItemId, long>(), 1024, bindings, true,
                StockStatus.Ready, baseLinks: links[..count], homeAuth: BaseAuthState.KilnManaged);
            var writer = new NetWriter();
            stock.Encode(writer);
            Assert.InRange(writer.Length, 1, 1024);
            var reader = new NetReader(writer.WrittenSpan);
            var got = StockSnapshot.Decode(ref reader);
            Assert.Equal(links.Take(count).Select(l => l.Id), got.BaseLinks.Select(l => l.Id));
            Assert.True(got.CanBind);
            if (count == 1)
            {
                Assert.Equal(bindings.Length, got.Bindings.Length);
                Assert.All(got.Bindings, b => Assert.True(b.CrossBase && b.Nicknamed));
            }
            else Assert.Equal(StockStatus.TooLarge, got.Status);
        }
    }

    [Fact]
    public async Task RelayAtTheFarEndGlowsAndShowsBoundChestFlowForALoneAuthorizedObserver()
    {
        var w = new CrossBaseWorld();
        w.Props.Remove(Outpost);
        w.Link(CrossBaseLinkKind.Relay);
        w.Do(LedgerAction.ScanNearby);
        Assert.Equal(1, (await w.Change(LedgerAction.BindNearby, Chest)).Bound);
        w.Eye = w.Props[Relay].Position;
        var flame = new RelayFlame(w);
        var pulses = new List<LedgerParticlePulse>();
        flame.Tick((_, p) => pulses.Add(p));
        var active = Assert.Single(pulses);
        Assert.Single(active.Glows);
        Assert.Single(active.Flights);
        w.Members[A] = new(90, []);
        w.TickCount64 += RelayFlame.PulseMs;
        flame.Tick((_, p) => pulses.Add(p));
        Assert.Single(pulses);
    }

    [Fact]
    public async Task RangeSurveyIsCancelledWhenTheHostChangesTheRadiusDuringSampling()
    {
        var w = new CrossBaseWorld();
        await w.BindRemote();
        var survey = new LedgerRangeRequest(w.Next(), Root, w.Visit.Visit);
        Assert.Equal(StockStatus.Ready, w.Server.ReadRange(Who, survey).Status);
        try
        {
            LedgerRules.Settings = new() { ChestReach = LedgerRules.MinChestReach };
            Assert.False(w.Server.CanReadSurvey(Who, survey));
        }
        finally { LedgerRules.Settings = new(); }
    }

    [Fact]
    public async Task OneRemainingBindingStillAllowsChoosingTheRemoteChest()
    {
        var w = new CrossBaseWorld();
        try
        {
            LedgerRules.Settings = new() { MaxBindings = 1 };
            w.Link();
            Assert.Equal(new[] { Local, Chest }, w.Do(LedgerAction.ScanNearby).Candidates.Select(c => c.Entity));
            Assert.Equal(1, (await w.Change(LedgerAction.BindNearby, Chest)).Bound);
            Assert.True(Assert.Single(w.Do().Bindings).CrossBase);
            Assert.Equal(StockStatus.Full, w.Do(LedgerAction.ScanNearby).Status);
        }
        finally { LedgerRules.Settings = new(); }
    }

    [Fact]
    public async Task BindAllCountsAvailableSlotsAndNeverPaysBeyondTheCap()
    {
        var w = new CrossBaseWorld();
        try
        {
            LedgerRules.Settings = new() { MaxBindings = 1 };
            w.Link();
            w.Do(LedgerAction.ScanNearby);
            var result = await w.Change(LedgerAction.BindAllNearby);
            Assert.Equal((1, 1), (result.Bound, result.Skipped));
            Assert.False(Assert.Single(result.Bindings).CrossBase);
            Assert.Equal(1, Assert.Single(w.Moves).Count);
        }
        finally { LedgerRules.Settings = new(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryCandidateCanBeSelectedAcrossRepeatedSmallScans(bool chests)
    {
        var w = new CrossBaseWorld();
        w.Link();
        var action = chests ? LedgerAction.ScanNearby : LedgerAction.ScanLinkTargets;
        for (int i = 0; i < 75; i++)
        {
            var entity = new EntityId((uint)(3000 + i));
            w.Place(entity, B, 100, chests ? ChestTemplate : w.Props[Relay].Template!.Value,
                chests ? "Chest" : LedgerReach.RelayTemplate);
            var position = chests ? new WorldPosition(96 + i % 9, 0, -4 + i / 9) : new WorldPosition(80 + i / 2, 0, 1 + i % 2);
            w.Props[entity] = w.Props[entity] with { Position = position };
        }
        var all = new HashSet<string>();
        for (int i = 0; i < 10; i++)
        {
            var packet = w.Do(action, bytes: 1024);
            var writer = new NetWriter();
            packet.Encode(writer);
            Assert.InRange(writer.Length, 1, 1024);
            var reader = new NetReader(writer.WrittenSpan);
            var decoded = StockSnapshot.Decode(ref reader);
            Assert.True(decoded.OtherPages);
            if (chests) all.UnionWith(decoded.Candidates.Select(c => c.Entity.Value.ToString()));
            else all.UnionWith(decoded.LinkTargets.Where(t => t.Kind == CrossBaseLinkKind.Relay).Select(t => t.Name));
        }
        Assert.Equal(chests ? 77 : 76, all.Count);
    }

    [Fact]
    public async Task SecondEditorWaitsForTheBinderEvenAfterTheBinderLeaves()
    {
        var w = new CrossBaseWorld();
        var link = Assert.Single(w.Link().BaseLinks);
        w.Do(LedgerAction.ScanNearby);
        var hold = new TaskCompletionSource<MoveResult>();
        w.PendingMove = hold.Task;
        var bind = w.Change(LedgerAction.BindNearby, Chest);
        Assert.False(bind.IsCompleted);
        w.Server.Forget(Who);
        var second = new EntityId(2);
        w.Guest = w.Player with { Entity = second, SteamId = 93, AccountId = 103, Handle = 22 };
        w.Locations[second] = A;
        w.Members[A] = new(42, [93]);
        var guestVisit = w.Server.Observe(second, Root)!;
        StockSnapshot Remove() => w.Server.Handle(second,
            new(w.Next(), LedgerAction.UnlinkBase, Root, Binding: link.Id, Visit: guestVisit.Visit), 4096);
        Assert.Equal(StockStatus.Busy, Remove().Status);
        hold.SetCanceled(TestContext.Current.CancellationToken);
        Assert.Equal(StockStatus.Unavailable, (await bind).Status);
        Assert.Equal(StockStatus.BaseUnlinked, Remove().Status);
        Assert.Empty(w.Moves);
    }

    [Fact]
    public void TrustUsesUniqueOnlinePlayersAndTheVerifiedIdentityThroughReload()
    {
        var w = new CrossBaseWorld { Admin = true };
        w.Members.Remove(A);
        Assert.Equal(StockStatus.BaseAuthorized, w.Do(LedgerAction.AuthorizeBase).Status);
        var guest = w.Player with { Entity = new(2), SteamId = 94, AccountId = 104, Handle = 22 };
        w.Guest = guest;
        Assert.Contains("unambiguous", LedgerCrossBaseCommands.SetTrust(w, Who, w.Player.Name, true));
        Assert.Empty(Assert.Single(CrossBasePolicy.ReadClaims(w)!.Claims).Trusted);
        w.Guest = guest with { Name = "Guest Player" };
        LedgerCrossBaseCommands.SetTrust(w, Who, "guest player", true);
        w.Server = new(w);
        Assert.Equal(StockStatus.Ready, CrossBasePolicy.CheckAccess(w, guest, w.Bases[A]));
        Assert.Equal(StockStatus.AccessDenied, CrossBasePolicy.CheckAccess(w, guest with { SteamId = 98 }, w.Bases[A]));
        LedgerCrossBaseCommands.SetTrust(w, Who, "Guest Player", false);
        Assert.Equal(StockStatus.AccessDenied, CrossBasePolicy.CheckAccess(w, guest, w.Bases[A]));
    }

    [Fact]
    public async Task CancellationReturnsAReplyAndUnlocksChestAndItemTransfers()
    {
        var w = new CrossBaseWorld();
        var id = await w.BindRemote();
        w.PendingMove = Task.FromCanceled<MoveResult>(new CancellationToken(true));
        var whole = await w.Server.Transfer(Who, w.Request(LedgerAction.TakeChest, id), 4096);
        Assert.Equal(StockStatus.Unavailable, whole.Status);
        var item = new LedgerItemRequest(w.Next(), LedgerItemAction.Withdraw, Root, Wood, 1, Visit: w.Visit.Visit);
        Assert.Equal(StockStatus.Unavailable, (await w.Server.TransferItem(Who, item, 4096)).Status);
        w.PendingMove = null;
        Assert.Equal(1, (await w.Server.TransferItem(Who, item with { Number = w.Next() }, 4096)).Moved);
    }
}
