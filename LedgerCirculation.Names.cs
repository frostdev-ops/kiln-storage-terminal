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
        var now = _env.TickCount64;
        // A bind or unbind on this ledger writes its bindings after the game's moves: a rename waits for it.
        if (now < visit.NextChange || _ledgersBusy.ContainsKey(visit.Ledger.Entity)) return Notice(StockStatus.Busy);
        visit.NextChange = now + 250;
        try
        {
            var status = ValidateReader(sender, visit, out var ledger, out var home, out var reader, out bool canBind);
            if (status != StockStatus.Ready) return Notice(status);
            if (!canBind) return Notice(StockStatus.AccessDenied);
            if (!_env.SavesAvailable || !_env.SpawnAvailable || !_env.ItemsAvailable || !_env.BasesAvailable)
                return Notice(StockStatus.Unavailable);
            var links = ReadBindings(_env, ledger);
            int at = links?.Chests.FindIndex(link => link.Id == request.Binding) ?? -1;
            if (links is null || at < 0) return Notice(StockStatus.OpenOrdinaryChest);
            if (links.Chests[at].Base is not null)
            {
                var path = CrossBaseNetwork.Resolve(_env, ledger, home, reader, true, links, LedgerRules.MaxBaseLinks);
                if (Resolve(_env, links.Chests[at], path).IsNone) return Notice(StockStatus.AccessDenied);
            }
            var named = nickname.Length == 0 ? null : nickname;
            if (links.Chests[at].Nickname != named)
            {
                var updated = CloneBindings(links, ledger);
                updated.Chests[at] = updated.Chests[at] with { Nickname = named };
                _env.SetEntityData(ledger.Entity, BindingsKey, updated);
                links = updated;
            }
            var network = CrossBaseNetwork.Resolve(_env, ledger, home, reader, requireEdit: false, links, LedgerRules.MaxBaseLinks);
            return Snapshot(_env, request.Number, byteLimit, network, links, reader, canBind, StockStatus.Renamed, request.Binding,
                ActivePreparedBaseName(sender, reader)) with { Pages = CountPages(_env, sender, ledger, links) };
        }
        catch (KilnUnavailableException) { return Notice(StockStatus.Unavailable); }
        catch (InvalidDataException) { return Notice(StockStatus.Unavailable); }
    }
}
