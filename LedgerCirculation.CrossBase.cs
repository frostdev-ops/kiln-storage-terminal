using Kiln;

namespace KilnStorageTerminal;

// Server-side cross-base link lifecycle: base authorization, two-end pairing, target discovery, linking,
// and unlinking. Every operation verifies live base presence, player permissions, and ownership evidence on the server.
internal sealed partial class LedgerCirculation
{
    internal const string AnchorKey = "flamebound-ledger.link-anchor";
    internal const long PendingLinkLifetimeMs = 10 * 60 * 1000;

    private PendingLink? ActivePendingLink(EntityId sender, LedgerPlayer player)
    {
        if (!_pendingLinks.TryGetValue(sender, out var pending)) return null;
        if (pending.PlayerHandle != player.Handle ||
            !pending.Identity.Matches(PlayerIdentity.Of(player)) ||
            _env.TickCount64 > pending.ExpiresAt)
        {
            _pendingLinks.Remove(sender);
            return null;
        }
        return pending;
    }

    private string ActivePreparedBaseName(EntityId sender, LedgerPlayer player) =>
        ActivePendingLink(sender, player) is { } pending ? pending.SourceBase.DisplayName : "";

    private StockSnapshot HandleCrossBase(EntityId sender, LedgerRequest request, int byteLimit)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(request.Number, status);
        try
        {
            if (!sender.IsPlayer) return Notice(StockStatus.AccessDenied);
            if (!_env.PlayersAvailable) return Notice(StockStatus.Unavailable);
            if (_env.FindPlayer(sender) is not { InGame: true, PermissionsKnown: true } player ||
                !player.Can(PlayerPermissions.AccessInventories) || !player.Can(PlayerPermissions.EditBase))
                return Notice(StockStatus.AccessDenied);
            if (!_visits.TryGetValue(sender, out var visit) || !visit.OwnedBy(player) ||
                visit.Ledger.Entity != request.Ledger || visit.Token != request.Visit)
                return Notice(StockStatus.OpenLedger);
            if (visit.LastNumber is { } last && unchecked((int)(request.Number - last)) <= 0)
                return Notice(StockStatus.Busy);
            visit.LastNumber = request.Number;
            var now = _env.TickCount64;
            if (now < visit.NextChange || _moving.ContainsKey((sender, player.Handle)) ||
                _ledgersBusy.ContainsKey(visit.Ledger.Entity))
                return Notice(StockStatus.Busy);
            visit.NextChange = now + 250;

            var readerStatus = ValidateReader(sender, visit, out var ledger, out var home, out var livePlayer, out bool canBind);
            if (readerStatus != StockStatus.Ready) return Notice(readerStatus);
            if (!canBind) return Notice(StockStatus.AccessDenied);
            if (LedgerRules.MaxBaseLinks == 0 && request.Action != LedgerAction.UnlinkBase)
                return Notice(StockStatus.CrossBaseDisabled);

            if (request.Action != LedgerAction.ScanLinkTargets) visit.NextLink = 0;
            if (request.Action != LedgerAction.AuthorizeBase)
            {
                var access = CrossBasePolicy.CheckAccess(_env, livePlayer, home);
                if (access != StockStatus.Ready) return Notice(access);
            }
            return request.Action switch
            {
                LedgerAction.AuthorizeBase => AuthorizeHomeBase(sender, request.Number, ledger, home, livePlayer, byteLimit),
                LedgerAction.PrepareLink => PrepareCrossBaseLink(sender, request.Number, visit, ledger, home, livePlayer, byteLimit),
                LedgerAction.ScanLinkTargets => ScanLinkTargets(sender, request.Number, visit, ledger, home, livePlayer, byteLimit),
                LedgerAction.LinkBase => CompleteLinkBase(sender, request, visit, ledger, home, livePlayer, byteLimit),
                LedgerAction.UnlinkBase => UnlinkBase(sender, request, ledger, home, livePlayer, byteLimit),
                _ => Notice(StockStatus.AccessDenied)
            };
        }
        catch (KilnUnavailableException) { return Notice(StockStatus.Unavailable); }
        catch (InvalidDataException) { return Notice(StockStatus.Unavailable); }
    }

    private StockSnapshot AuthorizeHomeBase(EntityId sender, uint number, EntityInfo ledger, LedgerBase home,
        LedgerPlayer player, int byteLimit)
    {
        var (status, _) = CrossBasePolicy.TryAuthorizeBase(_env, player, home);
        if (status != StockStatus.BaseAuthorized) return StockSnapshot.Notice(number, status);
        var bindings = ReadBindings(_env, ledger);
        var network = CrossBaseNetwork.Resolve(_env, ledger, home, player, requireEdit: false, bindings, LedgerRules.MaxBaseLinks);
        return Snapshot(_env, number, byteLimit, network, bindings, player, canBind: true, StockStatus.BaseAuthorized,
            preparedBase: ActivePreparedBaseName(sender, player)) with { Pages = CountPages(_env, sender, ledger, bindings) };
    }

    private StockSnapshot PrepareCrossBaseLink(EntityId sender, uint number, Visit visit, EntityInfo ledger, LedgerBase home,
        LedgerPlayer player, int byteLimit)
    {
        if (!_env.BaseMembersAvailable) return StockSnapshot.Notice(number, StockStatus.BaseUnavailable);

        var identity = PlayerIdentity.Of(player);
        if (!identity.IsKnown) return StockSnapshot.Notice(number, StockStatus.AccessDenied);

        var anchor = BaseAnchor.From(home);
        _pendingLinks[sender] = new(Guid.NewGuid(), player.Handle, identity, visit.Ledger, anchor,
            _env.TickCount64 + PendingLinkLifetimeMs);

        var bindings = ReadBindings(_env, ledger);
        var network = CrossBaseNetwork.Resolve(_env, ledger, home, player, requireEdit: false, bindings, LedgerRules.MaxBaseLinks);
        return Snapshot(_env, number, byteLimit, network, bindings, player, canBind: true, StockStatus.LinkPrepared,
            preparedBase: anchor.DisplayName) with { Pages = CountPages(_env, sender, ledger, bindings) };
    }

    private StockSnapshot ScanLinkTargets(EntityId sender, uint number, Visit visit, EntityInfo ledger, LedgerBase home,
        LedgerPlayer player, int byteLimit)
    {
        if (!_env.BaseMembersAvailable || !_env.SpawnEntitiesAvailable)
            return StockSnapshot.Notice(number, StockStatus.BaseUnavailable);

        var bindings = ReadBindings(_env, ledger);
        var existingLinks = bindings?.Links ?? [];
        if (existingLinks.Count >= LedgerRules.MaxBaseLinks)
            return StockSnapshot.Notice(number, StockStatus.LinksFull);

        var claims = CrossBasePolicy.ReadClaims(_env);
        var index = new LiveBaseIndex(_env.AllBases());
        var candidates = new List<LinkCandidate>();
        var seenEntities = new HashSet<EntityId> { ledger.Entity };

        // 1. Active two-end prepared link from another ledger owned by this same live session.
        var pending = ActivePendingLink(sender, player);
        if (pending is not null && Inspect(_env, pending.SourceLedger) is { } sourceInfo &&
            IsLedger(sourceInfo) && _env.IsPersistent(sourceInfo.Entity) &&
            _env.BaseOf(sourceInfo.Entity) is { } sourceBase &&
            pending.SourceBase.SharesAltarWith(sourceBase) &&
            !BaseAnchor.SameBaseByAltar(sourceBase, home) &&
            CrossBasePolicy.IsAllowed(CrossBasePolicy.EvaluateBaseAccess(_env, player, sourceBase, requireEdit: true, claims)))
        {
            var anchor = BaseAnchor.From(sourceBase, pending.SourceBase.Name);
            if (!CrossBaseNetwork.IsDuplicateLink(existingLinks, CrossBaseLinkKind.Ledger, anchor, sourceInfo))
            {
                seenEntities.Add(sourceInfo.Entity);
                candidates.Add(new(pending.Token, CrossBaseLinkKind.Ledger, anchor, pending.SourceLedger,
                    anchor.DisplayName, Prepared: true));
            }
        }

        // 2. Other live bases where ownership is verified for this player (Kiln BaseMembers or Ledger BaseClaim).
        var ledgerTemplate = _env.TemplateGuid(LedgerTemplate);
        foreach (var other in index.All)
        {
            if (BaseAnchor.SameBaseByAltar(other, home)) continue;
            if (!CrossBasePolicy.IsAllowed(CrossBasePolicy.EvaluateBaseAccess(_env, player, other, requireEdit: true, claims)))
                continue;
            var anchor = BaseAnchor.From(other);
            var center = new WorldPosition((other.Min.X + other.Max.X) / 2, (other.Min.Y + other.Max.Y) / 2,
                (other.Min.Z + other.Max.Z) / 2);

            if (ledgerTemplate is { } lt)
            {
                foreach (var remoteLedger in LedgerReach.FindPropEntities(_env, lt, other, center))
                {
                    if (!IsLedger(remoteLedger) || !_env.IsPersistent(remoteLedger.Entity) ||
                        !seenEntities.Add(remoteLedger.Entity)) continue;
                    if (CrossBaseNetwork.IsDuplicateLink(existingLinks, CrossBaseLinkKind.Ledger, anchor, remoteLedger))
                        continue;
                    var witness = new Witness(remoteLedger.Entity, remoteLedger.Template!.Value, remoteLedger.SpawnTime,
                        remoteLedger.Position, _env.EntityRefOf(remoteLedger.Entity));
                    candidates.Add(new(Guid.NewGuid(), CrossBaseLinkKind.Ledger, anchor, witness, anchor.DisplayName, Prepared: false));
                }
            }

            foreach (var (relayInfo, _) in LedgerReach.FindRelays(_env, other, center).OrderBy(r => r.Info.Position.DistanceTo(ledger.Position)))
            {
                if (!seenEntities.Add(relayInfo.Entity) || !_env.IsPersistent(relayInfo.Entity)) continue;
                if (CrossBaseNetwork.IsDuplicateLink(existingLinks, CrossBaseLinkKind.Relay, anchor, relayInfo))
                    continue;
                var witness = new Witness(relayInfo.Entity, relayInfo.Template!.Value, relayInfo.SpawnTime,
                    relayInfo.Position, _env.EntityRefOf(relayInfo.Entity));
                candidates.Add(new(Guid.NewGuid(), CrossBaseLinkKind.Relay, anchor, witness, anchor.DisplayName, Prepared: false));
            }

            if (CrossBasePolicy.CanBridge(home, other) &&
                !CrossBaseNetwork.IsDuplicateLink(existingLinks, CrossBaseLinkKind.AdjacentBase, anchor, null))
                candidates.Add(new(Guid.NewGuid(), CrossBaseLinkKind.AdjacentBase, anchor, null, anchor.DisplayName, Prepared: false));
        }

        var network = CrossBaseNetwork.Resolve(_env, ledger, home, player, requireEdit: false, bindings, LedgerRules.MaxBaseLinks);
        var packet = StockSnapshot.Notice(number, StockStatus.LinkTargets) with
        {
            CanBind = true,
            BaseLinks = network.LinkRows,
            HomeAuth = network.HomeAuth,
            PreparedBase = ActivePreparedBaseName(sender, player),
            Relays = network.Reach.RelayCount,
            Reach = network.Reach.ChestRadius,
            Pages = CountPages(_env, sender, ledger, bindings)
        };
        // A base may contain disconnected chains. Offer each root and spread the first page over bases
        // before filling it with additional relays from any one base. Prepared targets retain priority.
        var ordered = candidates.GroupBy(c => (c.Base.LastBaseId, c.Kind))
            .SelectMany(group => group.Select((candidate, index) => (candidate, index)))
            .OrderBy(t => t.index).Select(t => t.candidate).ToArray();
        var duplicates = ordered.GroupBy(c => (c.DisplayName, c.Kind))
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        int start = visit.NextLink < ordered.Length ? visit.NextLink : 0;
        var page = ordered.Skip(start).Take(StockSnapshot.MaxLinkTargets);
        packet = packet.FitPicker(byteLimit, page
            .Select(c => new LinkTargetRow(c.TargetId, c.Kind,
                c.Anchor is { } witness && duplicates.Contains((c.DisplayName, c.Kind))
                    ? BaseAnchor.AtPosition(c.DisplayName, witness.Position) : c.DisplayName, c.Prepared)));
        int end = start + packet.LinkTargets.Length;
        visit.LinkCandidates = ordered[start..end];
        visit.NextLink = end < ordered.Length ? end : 0;
        visit.NextChest = 0;
        visit.ScannedHome = BaseAnchor.From(home);
        visit.Candidates = [];
        return packet with { OtherPages = ordered.Length > packet.LinkTargets.Length };
    }

    private StockSnapshot CompleteLinkBase(EntityId sender, LedgerRequest request, Visit visit, EntityInfo ledger,
        LedgerBase home, LedgerPlayer player, int byteLimit)
    {
        if (!_env.BaseMembersAvailable) return StockSnapshot.Notice(request.Number, StockStatus.BaseUnavailable);

        var candidate = Array.Find(visit.LinkCandidates, c => c.TargetId == request.Binding);
        var pending = ActivePendingLink(sender, player);
        visit.LinkCandidates = [];
        if (candidate is null || visit.ScannedHome?.SharesAltarWith(home) != true || (candidate.Prepared && pending?.Token != candidate.TargetId))
            return StockSnapshot.Notice(request.Number, StockStatus.BaseUnavailable);

        var currentBindings = ReadBindings(_env, ledger);
        var currentLinks = currentBindings?.Links ?? [];
        if (currentLinks.Count >= LedgerRules.MaxBaseLinks)
            return StockSnapshot.Notice(request.Number, StockStatus.LinksFull);

        var index = new LiveBaseIndex(_env.AllBases());
        LedgerBase? targetBase;
        EntityInfo? targetEntity = null;
        if (candidate.Kind == CrossBaseLinkKind.AdjacentBase)
        {
            var matches = index.ResolveAnchor(candidate.Base);
            targetBase = matches.Count == 1 && !BaseAnchor.SameBaseByAltar(matches[0], home) ? matches[0] : null;
            if (targetBase is null || !CrossBasePolicy.CanBridge(home, targetBase)) return StockSnapshot.Notice(request.Number, StockStatus.BaseUnavailable);
        }
        else
        {
            if (candidate.Anchor is not { } anchorWitness || Inspect(_env, anchorWitness) is not { } inspected)
                return StockSnapshot.Notice(request.Number, StockStatus.BaseUnavailable);
            if (inspected.Entity == ledger.Entity)
                return StockSnapshot.Notice(request.Number, StockStatus.OpenOrdinaryChest);
            if (candidate.Kind == CrossBaseLinkKind.Ledger && (!IsLedger(inspected) || !_env.IsPersistent(inspected.Entity)))
                return StockSnapshot.Notice(request.Number, StockStatus.BaseUnavailable);
            if (candidate.Kind == CrossBaseLinkKind.Relay && (!LedgerReach.IsRelayTemplate(inspected.TemplateName) || !_env.IsPersistent(inspected.Entity)))
                return StockSnapshot.Notice(request.Number, StockStatus.BaseUnavailable);
            targetBase = _env.BaseOf(inspected.Entity);
            if (targetBase is null || !candidate.Base.SharesAltarWith(targetBase) ||
                BaseAnchor.SameBaseByAltar(targetBase, home))
                return StockSnapshot.Notice(request.Number, StockStatus.BaseUnavailable);
            targetEntity = inspected;
        }

        // HandleCrossBase already checked the home base on this tick. Recheck the target before saving.
        var claims = CrossBasePolicy.ReadClaims(_env);
        var targetAccess = CrossBasePolicy.EvaluateBaseAccess(_env, player, targetBase, requireEdit: true, claims);
        if (targetAccess == BaseAccessKind.Unclaimed) return StockSnapshot.Notice(request.Number, StockStatus.BaseOwnershipNeeded);
        if (targetAccess == BaseAccessKind.Denied) return StockSnapshot.Notice(request.Number, StockStatus.AccessDenied);
        if (!CrossBasePolicy.IsAllowed(targetAccess)) return StockSnapshot.Notice(request.Number, StockStatus.BaseUnavailable);

        var liveTargetAnchor = BaseAnchor.From(targetBase, candidate.Base.Name);
        if (CrossBaseNetwork.IsDuplicateLink(currentLinks, candidate.Kind, liveTargetAnchor, targetEntity))
            return StockSnapshot.Notice(request.Number, StockStatus.AlreadyLinked);

        // Entity numbers change on reload. Require a saved marker as well as template and placement.
        // Multiple ledgers can share the same target, so an existing marker must survive unlink and rollback.
        ChestMark? mark = null;
        if (targetEntity is not null && _env.TryGetEntityData<ChestMark>(targetEntity.Entity, AnchorKey, out var existing))
        {
            if (existing.Id == Guid.Empty || !SamePlacement(existing.SpawnTime, existing.Position, targetEntity))
                return StockSnapshot.Notice(request.Number, StockStatus.BaseUnavailable);
            mark = existing;
        }
        var nextBindings = CloneBindings(currentBindings, ledger);
        var nextLinks = nextBindings.Links ?? [];
        var source = BaseAnchor.From(home);
        bool newMark = targetEntity is not null && mark is null;
        if (targetEntity is null)
            nextLinks.Add(new(Guid.NewGuid(), CrossBaseLinkKind.AdjacentBase, liveTargetAnchor, Source: source));
        else
        {
            mark ??= new(Guid.NewGuid(), targetEntity.SpawnTime, targetEntity.Position);
            nextLinks.Add(new(Guid.NewGuid(), candidate.Kind, liveTargetAnchor, targetEntity.Template!.Value,
                targetEntity.SpawnTime, targetEntity.Position, source, mark.Id));
        }

        nextBindings = nextBindings with { Links = nextLinks };
        if (newMark) _env.SetEntityData(targetEntity!.Entity, AnchorKey, mark!);
        try { _env.SetEntityData(ledger.Entity, BindingsKey, nextBindings); }
        catch
        {
            if (newMark) _env.RemoveEntityData(targetEntity!.Entity, AnchorKey);
            throw;
        }
        if (candidate.Prepared) _pendingLinks.Remove(sender);

        var network = CrossBaseNetwork.Resolve(_env, ledger, home, player, requireEdit: false, nextBindings, LedgerRules.MaxBaseLinks);
        return Snapshot(_env, request.Number, byteLimit, network, nextBindings, player, canBind: true, StockStatus.BaseLinked,
            preparedBase: ActivePreparedBaseName(sender, player)) with { Pages = CountPages(_env, sender, ledger, nextBindings) };
    }

    private StockSnapshot UnlinkBase(EntityId sender, LedgerRequest request, EntityInfo ledger, LedgerBase home,
        LedgerPlayer player, int byteLimit)
    {
        var currentBindings = ReadBindings(_env, ledger);
        if (currentBindings?.Links is not { Count: > 0 } existing)
            return StockSnapshot.Notice(request.Number, StockStatus.OpenOrdinaryChest);
        int idx = existing.FindIndex(l => l.Id == request.Binding);
        if (idx < 0) return StockSnapshot.Notice(request.Number, StockStatus.OpenOrdinaryChest);

        var nextBindings = CloneBindings(currentBindings, ledger);
        var nextLinks = nextBindings.Links!;
        nextLinks.RemoveAt(idx);
        nextBindings = nextBindings with { Links = nextLinks.Count == 0 ? null : nextLinks };
        _env.SetEntityData(ledger.Entity, BindingsKey, nextBindings);

        var network = CrossBaseNetwork.Resolve(_env, ledger, home, player, requireEdit: false, nextBindings, LedgerRules.MaxBaseLinks);
        return Snapshot(_env, request.Number, byteLimit, network, nextBindings, player, canBind: true, StockStatus.BaseUnlinked,
            preparedBase: ActivePreparedBaseName(sender, player)) with { Pages = CountPages(_env, sender, ledger, nextBindings) };
    }
}
