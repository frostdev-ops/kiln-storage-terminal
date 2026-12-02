using Kiln;

namespace KilnStorageTerminal;

// A bound chest's nickname (0.8.1): the ledger's own name for it, saved with its binding on the ledger. The chest keeps its
// name in the game. Renaming is a change to the ledger's bindings, so it needs the base-editing permission binding needs.
internal sealed partial class LedgerCirculation
{
    internal StockSnapshot Rename(EntityId sender, LedgerRequest request, int byteLimit)
    {
        StockSnapshot Notice(StockStatus status) => StockSnapshot.Notice(request.Number, status);
        if (!sender.IsPlayer || request.Action != LedgerAction.Rename || request.Binding == Guid.Empty ||
            LedgerNames.Nickname(request.Nickname) is not { } nickname)
            return Notice(StockStatus.AccessDenied);
        if (!_visits.TryGetValue(sender, out var visit) || visit.Token != request.Visit || visit.Ledger.Entity != request.Ledger)
            return Notice(StockStatus.OpenLedger);
        if (visit.LastNumber is { } last && unchecked((int)(request.Number - last)) <= 0) return Notice(StockStatus.Busy);
        visit.LastNumber = request.Number;
        var now = Environment.TickCount64;
        // A bind or unbind on this ledger writes its bindings after the game's moves: a rename waits for it.
        if (now < visit.NextChange || _ledgersBusy.Contains(visit.Ledger.Entity)) return Notice(StockStatus.Busy);
        visit.NextChange = now + 250;
        try
        {
            var status = ValidateReader(sender, visit, out var ledger, out var home, out bool canBind);
            if (status != StockStatus.Ready) return Notice(status);
            if (!canBind) return Notice(StockStatus.AccessDenied);
            if (!Capabilities.Is("kiln.saves") || !Capabilities.Is("kiln.spawn") || !Capabilities.Is("kiln.items") ||
                !Capabilities.Is("stations.read"))
                return Notice(StockStatus.Unavailable);
            var links = ReadBindings(ledger);
            int at = links?.Chests.FindIndex(link => link.Id == request.Binding) ?? -1;
            if (links is null || at < 0) return Notice(StockStatus.OpenOrdinaryChest);
            var named = nickname.Length == 0 ? null : nickname;
            if (links.Chests[at].Nickname != named)
            {
                links.Chests[at] = links.Chests[at] with { Nickname = named };
                EntityData.Set(ledger.Entity, BindingsKey, links);
            }
            return Snapshot(request.Number, byteLimit, home.Id, links, canBind, StockStatus.Renamed,
                LedgerReach.Read(ledger.Position, home), request.Binding) with { Pages = CountPages(sender, ledger, links) };
        }
        catch (KilnUnavailableException) { return Notice(StockStatus.Unavailable); }
        catch (InvalidDataException) { return Notice(StockStatus.Unavailable); }
    }
}
