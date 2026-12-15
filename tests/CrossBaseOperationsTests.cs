using Kiln;
using Xunit;
using static KilnStorageTerminal.Tests.CrossBaseWorld;

namespace KilnStorageTerminal.Tests;

[Collection(nameof(LedgerRulesTests))]
public sealed class CrossBaseOperationsTests
{
    [Fact]
    public void EditorsCannotClaimUnassignedBasesOrLinkFromThem()
    {
        var w = new CrossBaseWorld();
        w.Members.Remove(A);
        Assert.Equal(StockStatus.BaseOwnershipNeeded, w.Do(LedgerAction.AuthorizeBase).Status);
        Assert.Equal(StockStatus.BaseOwnershipNeeded, w.Do(LedgerAction.PrepareLink).Status);
        Assert.Equal(StockStatus.BaseOwnershipNeeded, w.Do(LedgerAction.ScanLinkTargets).Status);
        Assert.Contains("admin", LedgerCrossBaseCommands.Authorize(w, Who), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(w.Data);
        Assert.Equal(Local, Assert.Single(w.Do(LedgerAction.ScanNearby).Candidates).Entity);
    }

    [Fact]
    public void ScansRequireBothBasesAndConfirmRechecksBeforeSaving()
    {
        var w = new CrossBaseWorld();
        var scan = w.Do(LedgerAction.ScanLinkTargets);
        var id = Assert.Single(scan.LinkTargets, t => t.Name == "Outpost" && t.Kind == CrossBaseLinkKind.Ledger).TargetId;
        w.Members[B] = new(99, []);
        Assert.Equal(StockStatus.AccessDenied, w.Do(LedgerAction.LinkBase, id).Status);
        Assert.DoesNotContain(w.Do(LedgerAction.ScanLinkTargets).LinkTargets, t => t.Name == "Outpost");
        w.Members[A] = new(99, []);
        Assert.Equal(StockStatus.AccessDenied, w.Do(LedgerAction.ScanLinkTargets).Status);
        Assert.Empty(w.Data);
    }

    [Fact]
    public async Task AddingAnAltarPreservesBindingsButConflictingMembershipBlocksRemoteStockAndMoves()
    {
        var w = new CrossBaseWorld();
        var id = await w.BindRemote();
        w.AddBase(C, "Merged", 100, C, B);
        w.Bases.Remove(B);
        foreach (var e in new[] { Outpost, Relay, Chest }) w.Locations[e] = C;
        w.Server.OnBasesChanged();
        var reply = w.Do(id: id);
        Assert.Equal(5, Assert.Single(reply.Rows).Count);
        Assert.Equal("Merged", Assert.Single(reply.Bindings).BaseName);
        Assert.NotNull(reply.Chest);
        w.Members[C] = new(90, []);
        reply = w.Do(id: id);
        Assert.Empty(reply.Rows);
        Assert.Null(reply.Chest);
        Assert.Equal(BindingAccess.NoAccess, Assert.Single(reply.Bindings).Access);
        Assert.Equal(StockStatus.AccessDenied,
            (await w.Server.Transfer(Who, w.Request(LedgerAction.TakeChest, id), StockSnapshot.MaxBytes)).Status);
        w.Members[C] = new(90, [42]);
        Assert.Equal(5, Assert.Single(w.Do().Rows).Count);
        w.Bases.Remove(C);
        Assert.Equal(BaseLinkState.BaseMissing, Assert.Single(w.Do().BaseLinks).State);
        Assert.Equal(BindingAccess.BaseMissing, Assert.Single(w.Do().Bindings).Access);
        Assert.Single(w.Moves);
    }

    [Fact]
    public async Task LosingAccessToHomeKeepsLocalStockButBlocksAllRemoteOperations()
    {
        var w = new CrossBaseWorld();
        var id = await w.BindRemote();
        Assert.Equal(StockStatus.Bound, LedgerCirculation.Bind(w, w.Props[Root], w.Props[Local]));
        w.Members[A] = new(100, []);
        var read = w.Do(id: id);
        Assert.Equal(5, Assert.Single(read.Rows).Count);
        Assert.Null(read.Chest);
        Assert.Equal(BaseLinkState.NoAccess, Assert.Single(read.BaseLinks).State);
        Assert.Equal(BindingAccess.NoAccess, Assert.Single(read.Bindings, b => b.Id == id).Access);
        var slot = w.Slots[Chest][0];
        var req = new LedgerItemRequest(w.Next(), LedgerItemAction.TakeFromChest, Root, Wood, 1,
            SeenCount: 5, Visit: w.Visit.Visit, Binding: id, ChestSlot: slot.Slot);
        Assert.Equal(StockStatus.AccessDenied, (await w.Server.TransferItem(Who, req, 4096)).Status);
        Assert.Equal(StockStatus.AccessDenied, (await w.Server.Transfer(Who, w.Request(LedgerAction.QuickStack, id), 4096)).Status);
        Assert.Equal(StockStatus.AccessDenied, w.Do(LedgerAction.UnlinkBase, read.BaseLinks[0].Id).Status);
        Assert.Equal(StockStatus.AccessDenied, (await w.Change(LedgerAction.Unbind, id: id)).Status);
        Assert.Equal(StockStatus.AccessDenied, (await w.Change(LedgerAction.UnbindAll)).Status);
        Assert.Equal(StockStatus.AccessDenied, w.Server.Rename(Who,
            w.Request(LedgerAction.Rename, id) with { Nickname = "Wrong" }, 4096).Status);
        Assert.Single(w.Moves);
    }

    [Fact]
    public async Task AuthorizedReaderCanMoveWithoutEditingAndNoLongerSeesRemovedRelayOrRevokedBase()
    {
        var w = new CrossBaseWorld();
        var id = await w.BindRemote();
        w.Player = w.Player with { Permissions = PlayerPermissions.AccessInventories };
        Assert.Equal(StockStatus.AccessDenied, w.Do(LedgerAction.ScanNearby).Status);
        Assert.Equal(StockStatus.AccessDenied, w.Do(LedgerAction.ScanLinkTargets).Status);
        var result = await w.Server.Transfer(Who, w.Request(LedgerAction.QuickStack, id), 4096);
        Assert.Equal(2, result.Moved);
        Assert.Equal(7, Assert.Single(result.Rows).Count);
        w.Props.Remove(Relay);
        result = await w.Server.Transfer(Who, w.Request(LedgerAction.TakeChest, id), 4096);
        Assert.Equal(0, result.Moved);
        Assert.Equal(BindingAccess.OutOfReach, Assert.Single(w.Do().Bindings).Access);
        w.BaseMembersAvailable = false;
        Assert.Empty(w.Do().Rows);
        Assert.Equal(2, w.Moves.Count);
    }

    [Fact]
    public async Task RelayLinkSurvivesReloadAndUnlinkLeavesThePaidBindingRecoverable()
    {
        var w = new CrossBaseWorld();
        w.Link(CrossBaseLinkKind.Relay);
        w.Do(LedgerAction.ScanNearby);
        var binding = Assert.Single((await w.Change(LedgerAction.BindNearby, Chest)).Bindings);
        w.Server.Clear();
        var old = w.Visit;
        w.Server = new(w);
        w.Open(Root);
        w.Props[Relay] = w.Props[Relay] with { SpawnTime = null };
        Assert.Equal(StockStatus.OpenLedger, w.Server.Handle(Who, w.Request(LedgerAction.Read) with { Visit = old.Visit }, 4096).Status);
        Assert.True(Assert.Single(w.Do().Bindings).Present);
        w.Props[Relay] = w.Props[Relay] with { SpawnTime = 12345 };
        var broken = Assert.Single(w.Do().BaseLinks);
        Assert.Equal(BaseLinkState.AnchorMissing, broken.State);
        Assert.Empty(w.Do().Rows);
        Assert.Empty(w.Do(LedgerAction.UnlinkBase, broken.Id).BaseLinks);
        var unbind = await w.Change(LedgerAction.Unbind, id: binding.Id);
        Assert.Equal(PageRefund.Returned, unbind.Refund);
        Assert.Equal(3, w.Slots[Who][0].Count);
    }

    [Fact]
    public void CyclicLedgerLinksStopAtAnInaccessibleIntermediateBase()
    {
        var w = new CrossBaseWorld();
        w.Link();
        w.Open(Outpost);
        w.Link(name: "Farm");
        w.Open(Third);
        w.Link(name: "Home");
        w.Open(Root);
        w.Locations[Chest] = C;
        w.Props[Chest] = w.Props[Chest] with { Position = new(201, 0, 0) };
        Assert.Single(w.Do(LedgerAction.ScanNearby).Candidates, r => r.Entity == Chest);
        w.Members[B] = new(90, []);
        Assert.DoesNotContain(w.Do(LedgerAction.ScanNearby).Candidates, r => r.Entity == Chest);
        w.Members[B] = new(42, []);
        w.Props.Remove(Outpost);
        Assert.DoesNotContain(w.Do(LedgerAction.ScanNearby).Candidates, r => r.Entity == Chest);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExpiredOrDisconnectedPairingCannotBeCompleted(bool disconnect)
    {
        var w = new CrossBaseWorld();
        Assert.Equal(StockStatus.LinkPrepared, w.Do(LedgerAction.PrepareLink).Status);
        w.Open(Outpost);
        var token = Assert.Single(w.Do(LedgerAction.ScanLinkTargets).LinkTargets, t => t.Prepared).TargetId;
        if (disconnect)
        {
            w.Server.Forget(Who);
            w.Open(Outpost);
        }
        else w.TickCount64 += LedgerCirculation.PendingLinkLifetimeMs + 1;
        Assert.NotEqual(StockStatus.BaseLinked, w.Do(LedgerAction.LinkBase, token).Status);
        Assert.Empty(w.Do().BaseLinks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PageMoveRechecksVisitAndRefundsOnlyToSameReader(bool disconnect)
    {
        var w = new CrossBaseWorld();
        w.Link();
        w.Do(LedgerAction.ScanNearby);
        w.AfterMove = () =>
        {
            if (disconnect) w.Server.Forget(Who);
            else w.Members[B] = new(90, []);
        };
        var changed = await w.Change(LedgerAction.BindNearby, Chest);
        Assert.Equal(0, changed.Bound);
        Assert.False(w.Data.ContainsKey((Chest, LedgerCirculation.ChestKey)));
        Assert.Equal(disconnect ? 1 : 2, w.Moves.Count);
        Assert.Equal(3, w.Slots[Who][0].Count + w.Slots[Root][0].Count);
    }

    [Fact]
    public async Task FailedBindingWriteDoesNotLeaveAMarkOrLoseThePage()
    {
        var w = new CrossBaseWorld();
        w.Link();
        w.Do(LedgerAction.ScanNearby);
        w.FailNextLedgerWrite = true;
        Assert.Equal(StockStatus.Unavailable, (await w.Change(LedgerAction.BindNearby, Chest)).Status);
        Assert.False(w.Data.ContainsKey((Chest, LedgerCirculation.ChestKey)));
        Assert.Empty(w.Do().Bindings);
        Assert.Equal(3, w.Slots[Who][0].Count + w.Slots[Root][0].Count);
    }

    [Fact]
    public async Task AWithdrawalCannotContinueAfterAccessChangesBetweenTwoStacks()
    {
        var w = new CrossBaseWorld();
        await w.BindRemote();
        w.Slots[Chest] = [Slot(Chest, Wood, 3), Slot(Chest, Wood, 4, 1)];
        w.AfterMove = () => w.Members[B] = new(99, []);
        var req = new LedgerItemRequest(w.Next(), LedgerItemAction.Withdraw, Root, Wood, 7, Visit: w.Visit.Visit);
        var reply = await w.Server.TransferItem(Who, req, StockSnapshot.MaxBytes);
        Assert.Equal(3, reply.Moved);
        Assert.Empty(reply.Rows);
        Assert.Equal(4, w.Slots[Chest][1].Count);
        Assert.Equal(2, w.Moves.Count);
    }

    [Fact]
    public void PickerOffersSeparateRelayChainsInTheSameOutpost()
    {
        var w = new CrossBaseWorld();
        var second = new EntityId(2190);
        w.Place(second, B, 80, w.Props[Relay].Template!.Value, LedgerReach.RelayTemplate);
        var choices = w.Do(LedgerAction.ScanLinkTargets).LinkTargets
            .Where(t => t.Kind == CrossBaseLinkKind.Relay).ToArray();
        Assert.Equal(2, choices.Length);
        var chosen = Assert.Single(choices, t => t.Name.Contains("111", StringComparison.Ordinal));
        Assert.Equal(StockStatus.BaseLinked, w.Do(LedgerAction.LinkBase, chosen.TargetId).Status);
        Assert.Contains(w.Do(LedgerAction.ScanNearby).Candidates, r => r.Entity == Chest);
        w.Props.Remove(Relay);
        Assert.DoesNotContain(w.Do(LedgerAction.ScanNearby).Candidates, r => r.Entity == Chest);
    }

    [Fact]
    public void PickerAndNearbyFitTheNegotiatedBudgetWithLongNamesAndExistingLinks()
    {
        var w = new CrossBaseWorld();
        w.Link();
        for (int i = 0; i < 14; i++)
        {
            var id = new BaseId(Guid.NewGuid());
            w.AddBase(id, new string('x', 47) + i, 500 + 100 * i);
            w.Place(new((uint)(2000 + i)), id, 500 + 100 * i, w.Props[Root].Template!.Value, LedgerCirculation.LedgerTemplate);
        }
        var picker = w.Do(LedgerAction.ScanLinkTargets, bytes: 1024);
        var writer = new NetWriter();
        picker.Encode(writer);
        Assert.InRange(writer.Length, 1, 1024);
        var reader = new NetReader(writer.WrittenSpan);
        Assert.Equal(picker.LinkTargets, StockSnapshot.Decode(ref reader).LinkTargets);
        Assert.NotEmpty(picker.LinkTargets);
    }

    [Fact]
    public void OperatorAuthorizesOnlyTheCurrentWorldAndCannotOverrideKiln()
    {
        var w = new CrossBaseWorld { Admin = true };
        w.Members.Remove(A);
        Assert.Equal(StockStatus.BaseAuthorized, w.Do(LedgerAction.AuthorizeBase).Status);
        var owner = w.Player;
        var guest = owner with { SteamId = 95, AccountId = 101, Name = "Guest" };
        Assert.True(CrossBasePolicy.TrySetTrust(w, owner, w.Bases[A], guest, true).Ok);
        w.Server.Clear();
        w.Player = guest;
        w.Open(Root);
        Assert.Equal(BaseAuthState.ClaimedByYou, w.Do().HomeAuth);
        Assert.False(CrossBasePolicy.TryUnclaimBase(w, guest, w.Bases[A]).Ok);
        Assert.True(CrossBasePolicy.TrySetTrust(w, owner, w.Bases[A], guest, false).Ok);
        Assert.Equal(BaseAuthState.ClaimedByOther, w.Do().HomeAuth);
        Assert.Equal(StockStatus.AccessDenied, w.Do(LedgerAction.AuthorizeBase).Status);
        w.Player = owner;
        w.Open(Root);
        w.Members[A] = new(99, []);
        Assert.Equal(StockStatus.AccessDenied, w.Do(LedgerAction.AuthorizeBase).Status);
        w.Members.Remove(A);
        Assert.True(CrossBasePolicy.TryUnclaimBase(w, owner, w.Bases[A]).Ok);
        Assert.Equal(BaseAuthState.Unclaimed, w.Do().HomeAuth);
        w.Player = owner with { SteamId = 0, AccountId = 0 };
        w.Open(Root);
        Assert.Equal(StockStatus.AccessDenied, w.Do(LedgerAction.AuthorizeBase).Status);
    }

    [Fact]
    public void TrustGrantedAfterAnAltarSplitAppliesOnlyToTheVisitedBase()
    {
        var w = new CrossBaseWorld { Admin = true };
        w.AddBase(A, "Combined", 0, A, B);
        w.Bases.Remove(B);
        w.Members.Clear();
        Assert.Equal(StockStatus.BaseAuthorized, w.Do(LedgerAction.AuthorizeBase).Status);
        w.AddBase(A, "Home", 0);
        w.AddBase(B, "Outpost", 100);
        w.Members.Clear();
        var guest = w.Player with { SteamId = 95, AccountId = 101, Name = "Guest" };
        Assert.True(CrossBasePolicy.TrySetTrust(w, w.Player, w.Bases[A], guest, true).Ok);
        Assert.Equal(StockStatus.Ready, CrossBasePolicy.CheckAccess(w, guest, w.Bases[A]));
        Assert.Equal(StockStatus.AccessDenied, CrossBasePolicy.CheckAccess(w, guest, w.Bases[B]));
        Assert.Equal(StockStatus.Ready, CrossBasePolicy.CheckAccess(w, w.Player, w.Bases[B]));
    }

    [Fact]
    public void EachLinkIsDirectionalAndPairingIsConsumedOnlyAfterAStoredWrite()
    {
        var w = new CrossBaseWorld();
        w.Open(Outpost);
        w.Do(LedgerAction.PrepareLink);
        w.Open(Root);
        var t = Assert.Single(w.Do(LedgerAction.ScanLinkTargets).LinkTargets, row => row.Prepared);
        w.FailNextLedgerWrite = true;
        Assert.Equal(StockStatus.Unavailable, w.Do(LedgerAction.LinkBase, t.TargetId).Status);
        Assert.Empty(w.Do().BaseLinks);
        Assert.Equal(t, Assert.Single(w.Do(LedgerAction.ScanLinkTargets).LinkTargets, row => row.Prepared));
        Assert.Equal(StockStatus.BaseLinked, w.Do(LedgerAction.LinkBase, t.TargetId).Status);
        Assert.Empty(w.Do().PreparedBase);
        Assert.NotEqual(StockStatus.BaseLinked, w.Do(LedgerAction.LinkBase, t.TargetId).Status);
        Assert.Single(w.Do().BaseLinks);
        w.Open(Outpost);
        Assert.Empty(w.Do().BaseLinks);
    }

    [Fact]
    public void AdjacentBridgeRequiresARealChainAndDropsOutWhenAnAltarIsReplaced()
    {
        var w = new CrossBaseWorld();
        w.AddBase(B, "Outpost", 11);
        w.Props[Relay] = w.Props[Relay] with { Position = new(12, 0, 0) };
        w.Props[Chest] = w.Props[Chest] with { Position = new(18, 0, 0) };
        Assert.DoesNotContain(w.Do(LedgerAction.ScanNearby).Candidates, r => r.Entity == Chest);
        w.Link(CrossBaseLinkKind.AdjacentBase);
        Assert.Contains(w.Do(LedgerAction.ScanNearby).Candidates, r => r.Entity == Chest);
        var previous = w.Props[Relay];
        w.Props[Relay] = previous with { Position = new(12.1, 0, 0) };
        Assert.DoesNotContain(w.Do(LedgerAction.ScanNearby).Candidates, r => r.Entity == Chest);
        w.Props[Relay] = previous;
        w.Bases.Remove(B);
        w.AddBase(C, "Rebuilt", 11);
        w.Locations[Relay] = w.Locations[Chest] = C;
        Assert.Equal(BaseLinkState.BaseMissing, Assert.Single(w.Do().BaseLinks).State);
        Assert.DoesNotContain(w.Do(LedgerAction.ScanNearby).Candidates, r => r.Entity == Chest);
    }

    [Fact]
    public async Task AChangedReaderDisabledLinksAndLostPermissionsCannotUseAnOldReading()
    {
        var w = new CrossBaseWorld();
        var id = await w.BindRemote();
        var survey = new LedgerRangeRequest(w.Next(), Root, w.Visit.Visit);
        Assert.Contains(w.Props[Relay].Position, w.Server.ReadRange(Who, survey).Centers);
        w.Members[B] = new(99, []);
        Assert.False(w.Server.CanReadSurvey(Who, survey));
        w.Members[B] = new(42, []);
        var old = w.Player;
        w.Player = old with { SteamId = 0 };
        Assert.Equal(StockStatus.OpenLedger, w.Do().Status);
        w.Player = old with { PermissionsKnown = false };
        Assert.Equal(StockStatus.AccessDenied, w.Do().Status);
        w.Player = old;
        try
        {
            LedgerRules.Settings = new() { MaxBaseLinks = 0 };
            var hidden = w.Do(id: id);
            Assert.Empty(hidden.Rows);
            Assert.Null(hidden.Chest);
            Assert.Equal(BaseLinkState.Disabled, Assert.Single(hidden.BaseLinks).State);
            Assert.Equal(StockStatus.CrossBaseDisabled, w.Do(LedgerAction.ScanLinkTargets).Status);
        }
        finally { LedgerRules.Settings = new(); }
        Assert.True(Assert.Single(w.Do().Bindings).Present);
    }

    [Fact]
    public async Task DepositAndTakeUseTheLinkedChestOnlyWhileItsPathIsLive()
    {
        var w = new CrossBaseWorld();
        var id = await w.BindRemote();
        var deposit = new LedgerItemRequest(w.Next(), LedgerItemAction.Deposit, Root, Wood, 2,
            w.Slots[Who][1].Slot, SeenCount: 2, Visit: w.Visit.Visit);
        Assert.Equal(2, (await w.Server.TransferItem(Who, deposit, 4096)).Moved);
        Assert.Equal(7, w.Slots[Chest][0].Count);
        var take = new LedgerItemRequest(w.Next(), LedgerItemAction.TakeFromChest, Root, Wood, 1,
            SeenCount: 7, Visit: w.Visit.Visit, Binding: id, ChestSlot: w.Slots[Chest][0].Slot);
        Assert.Equal(1, (await w.Server.TransferItem(Who, take, 4096)).Moved);
        w.Props.Remove(Outpost);
        var denied = await w.Server.TransferItem(Who, take with { Number = w.Next() }, 4096);
        Assert.Equal(0, denied.Moved);
        Assert.Equal(6, w.Slots[Chest][0].Count);
    }

    [Fact]
    public void WireAndSearchDistinguishBaseDenialFromMissingAndRejectUnissuedIds()
    {
        var w = new CrossBaseWorld();
        var binding = new BindingRow(Guid.NewGuid(), "Ore", false, State: BindingAccess.NoAccess, BaseName: "Foundry");
        var snapshot = StockSnapshot.FromStock(1, new Dictionary<ItemId, long>(), 4096, [binding], true,
            StockStatus.Ready, homeAuth: BaseAuthState.ClaimedByYou, preparedBase: "Farm");
        var writer = new NetWriter();
        snapshot.Encode(writer);
        var reader = new NetReader(writer.WrittenSpan);
        var decoded = StockSnapshot.Decode(ref reader);
        Assert.Equal(binding, Assert.Single(decoded.Bindings));
        Assert.Equal("Farm", decoded.PreparedBase);
        Assert.Equal(BaseAuthState.ClaimedByYou, decoded.HomeAuth);
        Assert.Equal(("No access", UiTone.Warn), TerminalPanel.ChestState(binding));
        Assert.Equal(("Base missing", UiTone.Bad), TerminalPanel.ChestState(binding with { State = BindingAccess.BaseMissing }));
        var targets = w.Do(LedgerAction.ScanLinkTargets).LinkTargets;
        Assert.Single(TerminalPanel.FilterLinkTargets(targets, "farm"), t => t.Kind == CrossBaseLinkKind.Ledger);
        Assert.NotEqual(StockStatus.BaseLinked, w.Do(LedgerAction.LinkBase, Guid.NewGuid()).Status);
        Assert.Empty(w.Data);
        writer.Clear();
        w.Request(LedgerAction.LinkBase).Encode(writer);
        Assert.Throws<NetFormatException>(() =>
        {
            var input = new NetReader(writer.WrittenSpan);
            LedgerRequest.Decode(ref input);
        });
    }

    [Fact]
    public void AReplacementWithTheSameTemplateAndPositionCannotInheritALinkOnReload()
    {
        var w = new CrossBaseWorld();
        w.Link(CrossBaseLinkKind.Relay);
        w.Server.Clear();
        var original = w.Props[Relay];
        w.Props.Remove(Relay);
        var replacement = new EntityId(3020);
        w.Props[replacement] = original with { Entity = replacement, SpawnTime = null };
        w.Locations[replacement] = B;
        w.Open(Root);
        Assert.Equal(BaseLinkState.AnchorMissing, Assert.Single(w.Do().BaseLinks).State);
        Assert.DoesNotContain(w.Do(LedgerAction.ScanNearby).Candidates, r => r.Entity == Chest);
    }

    [Fact]
    public void LinkWriteFailureLeavesNoNewRemoteMarkOrLocalLink()
    {
        var w = new CrossBaseWorld();
        var target = Assert.Single(w.Do(LedgerAction.ScanLinkTargets).LinkTargets,
            t => t.Kind == CrossBaseLinkKind.Relay && t.Name == "Outpost");
        w.FailNextLedgerWrite = true;
        Assert.Equal(StockStatus.Unavailable, w.Do(LedgerAction.LinkBase, target.TargetId).Status);
        Assert.Empty(w.Data);
    }

    [Fact]
    public async Task AChestThatChangesBaseDuringPaymentNeedsANewScanEvenWithBothRoutesOpen()
    {
        var w = new CrossBaseWorld();
        w.Link();
        w.AddBase(C, "Farm", 120);
        w.Props[Third] = w.Props[Third] with { Position = new(120, 0, 0) };
        w.Link(name: "Farm");
        w.Do(LedgerAction.ScanNearby);
        w.AfterMove = () => w.Locations[Chest] = C;
        Assert.Equal(0, (await w.Change(LedgerAction.BindNearby, Chest)).Bound);
        Assert.Empty(w.Do().Bindings);
        Assert.Equal(3, w.Slots[Who][0].Count);
        Assert.Contains(w.Do(LedgerAction.ScanNearby).Candidates, r => r.Entity == Chest && r.BaseName == "Farm");
        Assert.Equal(1, (await w.Change(LedgerAction.BindNearby, Chest)).Bound);
    }

    [Fact]
    public async Task ReplacingTheOriginalAltarCannotRepurposeAnOldScan()
    {
        var w = new CrossBaseWorld();
        w.Link();
        w.Do(LedgerAction.ScanNearby);
        w.Locations[Who] = w.Locations[Root] = C;
        var reply = await w.Change(LedgerAction.BindNearby, Chest);
        Assert.Equal(0, reply.Bound);
        Assert.Empty(w.Moves);
        Assert.Equal(BaseLinkState.AnchorMissing, Assert.Single(w.Do().BaseLinks).State);
    }
}
