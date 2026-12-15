using System.Text.Json.Nodes;
using Kiln;
using Kiln.TestKit;
using Xunit;

namespace KilnStorageTerminal.Tests;

public sealed class CrossBaseLinkingTests
{
    [Fact]
    public void ManifestIncludesVerifiedNexusUrlAndGitHubUpdates()
    {
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "KilnStorageTerminal.kiln.mod.json")))!;
        Assert.Equal("https://www.nexusmods.com/enshrouded/mods/438", (string?)manifest["url"]);
        Assert.Equal("github", (string?)manifest["updates"]?["provider"]);
        Assert.Equal("frostdev-ops/kiln-storage-terminal", (string?)manifest["updates"]?["repository"]);
        Assert.Equal("kiln-storage-terminal-{version}.zip", (string?)manifest["updates"]?["asset"]);
    }

    [Fact]
    public void ServerConfigExposesCrossBaseLinkLimit()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        var file = Assert.Single(Config.All, c => c.ModId == mod.Id && c.Kind == ConfigKind.Server);
        var maxLinks = Assert.Single(file.Entries, e => e.Path == "maxBaseLinks");
        Assert.Equal((0d, 16d), (maxLinks.Min, maxLinks.Max));
    }

    [Fact]
    public void ProtocolExposesCrossBaseActionsAndBindingStates()
    {
        var actions = Enum.GetNames<LedgerAction>();
        Assert.Contains("AuthorizeBase", actions);
        Assert.Contains("PrepareLink", actions);
        Assert.Contains("ScanLinkTargets", actions);
        Assert.Contains("LinkBase", actions);
        Assert.Contains("UnlinkBase", actions);

        var statuses = Enum.GetNames<StockStatus>();
        Assert.Contains("BaseAuthorized", statuses);
        Assert.Contains("LinkPrepared", statuses);
        Assert.Contains("LinkTargets", statuses);
        Assert.Contains("BaseLinked", statuses);
        Assert.Contains("BaseUnlinked", statuses);
        Assert.Contains("BaseOwnershipNeeded", statuses);
    }

    [Fact]
    public void ModRegistersLedgerAuthorizationCommands()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        kiln.Step();
        Assert.True(mod.IsLoaded, mod.Error ?? kiln.DumpLogs());
        var player = kiln.Players.Join("Alice", rights: PlayerPermissions.AccessInventories | PlayerPermissions.EditBase);
        kiln.Step();
        var reply = kiln.RunCommand(player, "/ledger status");
        Assert.True(reply.Found, reply.Reason);
        Assert.True(reply.Ok, reply.Reason);
    }
}
