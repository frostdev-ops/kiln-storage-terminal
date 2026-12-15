using Kiln;

namespace KilnStorageTerminal;

/// <summary>Server-side /ledger commands for authorizing bases that have no Kiln BaseMembers record
/// (for example, an outpost holding only Flame Relays and chests on a server without a base-claim plugin).</summary>
internal static class LedgerCrossBaseCommands
{
    internal static string Status(ILedgerEnvironment env, EntityId playerEntity)
    {
        if (!ResolvePlayerBase(env, playerEntity, requireEdit: false, out var player, out var home, out var error))
            return error;

        if (LedgerRules.MaxBaseLinks == 0)
            return $"{BaseAnchor.From(home).DisplayName} · Cross-base links are disabled by the host (maxBaseLinks = 0).";

        BaseClaimStore? claims;
        try { claims = CrossBasePolicy.ReadClaims(env); }
        catch (InvalidDataException) { return "Flamebound Ledger base authorization data could not be read."; }

        var label = BaseAnchor.From(home).DisplayName;
        if (!env.BaseMembersAvailable)
            return $"{label}: cross-base ownership checks are unavailable right now (Kiln base members are offline or unreadable).";

        var access = CrossBasePolicy.EvaluateBaseAccess(env, player, home, requireEdit: false, claims);
        string source = access switch
        {
            BaseAccessKind.AllowedByKiln => "Kiln base members (you are authorized)",
            BaseAccessKind.AllowedByClaim => "Flamebound Ledger authorization (you are authorized)",
            BaseAccessKind.Unclaimed => "unassigned (the host or an admin can use /ledger authorize here)",
            BaseAccessKind.Denied => "owned by another player or your permissions do not allow cross-base access",
            _ => "unavailable right now"
        };
        return $"{label} ({home.Altars.Count} altar{(home.Altars.Count == 1 ? "" : "s")}): {source}.";
    }

    internal static string Authorize(ILedgerEnvironment env, EntityId playerEntity)
    {
        if (!ResolvePlayerBase(env, playerEntity, requireEdit: true, out var player, out var home, out var error))
            return error;
        try
        {
            var (_, message) = CrossBasePolicy.TryAuthorizeBase(env, player, home);
            return message;
        }
        catch (KilnUnavailableException) { return "Base authorization is unavailable right now."; }
        catch (InvalidDataException) { return "Flamebound Ledger base authorization data could not be read."; }
    }

    internal static string Unclaim(ILedgerEnvironment env, EntityId playerEntity)
    {
        if (!ResolvePlayerBase(env, playerEntity, requireEdit: true, out var player, out var home, out var error))
            return error;
        try
        {
            var (_, message) = CrossBasePolicy.TryUnclaimBase(env, player, home);
            return message;
        }
        catch (KilnUnavailableException) { return "Base authorization is unavailable right now."; }
        catch (InvalidDataException) { return "Flamebound Ledger base authorization data could not be read."; }
    }

    internal static string SetTrust(ILedgerEnvironment env, EntityId playerEntity, string targetName, bool allow)
    {
        if (string.IsNullOrWhiteSpace(targetName))
            return allow ? "Usage: /ledger trust <player>" : "Usage: /ledger untrust <player>";
        if (!ResolvePlayerBase(env, playerEntity, requireEdit: true, out var owner, out var home, out var error))
            return error;
        var matches = env.AllPlayers().Where(p => p.InGame &&
            string.Equals(p.Name, targetName.Trim(), StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        if (matches.Count != 1) return "Use one unambiguous online player name.";
        var target = matches[0];
        try
        {
            var (_, message) = CrossBasePolicy.TrySetTrust(env, owner, home, target, allow);
            return message;
        }
        catch (KilnUnavailableException) { return "Base authorization is unavailable right now."; }
        catch (InvalidDataException) { return "Flamebound Ledger base authorization data could not be read."; }
    }

    private static bool ResolvePlayerBase(ILedgerEnvironment env, EntityId entity, bool requireEdit,
        out LedgerPlayer player, out LedgerBase home, out string error)
    {
        player = default;
        home = null!;
        error = "";
        if (env.IsRemoteClient || entity.IsNone || !entity.IsPlayer)
        {
            error = "Run this command in game while standing inside a Flame Altar base.";
            return false;
        }
        if (!env.PlayersAvailable || !env.BasesAvailable)
        {
            error = "Base services are unavailable right now.";
            return false;
        }
        if (env.FindPlayer(entity) is not { InGame: true, PermissionsKnown: true } found)
        {
            error = "Your player permissions could not be verified on this server.";
            return false;
        }
        if (!found.Can(PlayerPermissions.AccessInventories) || (requireEdit && !found.Can(PlayerPermissions.EditBase)))
        {
            error = requireEdit
                ? "You need base-edit and inventory permissions for this action."
                : "You need inventory access for this action.";
            return false;
        }
        if (env.BaseOf(entity) is not { } currentBase)
        {
            error = "Stand inside a Flame Altar base first.";
            return false;
        }
        player = found;
        home = currentBase;
        return true;
    }
}
