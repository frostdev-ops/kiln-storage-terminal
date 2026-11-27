using Kiln;
using Kiln.TestKit;
using Xunit;

namespace KilnStorageTerminal.Tests;

public sealed class StorageChestTests
{
    [Theory]
    [InlineData("955ba32f-08ea-414d-bd98-ac75990aef04")] // Small Magic Chest
    [InlineData("35258d2b-393e-4d04-9392-bd990be5ae61")] // Medium Magic Chest
    [InlineData("439225f1-191d-415c-a335-013419b202e7")] // Large Magic Chest
    [InlineData("bc9da485-1665-46fa-aa45-c40911719925")] // Huge Magic Chest
    [InlineData("bc834cbd-58f1-494a-97fb-0dc0248eb738")] // Enormous Magic Chest
    [InlineData("65baa890-022a-454b-9cb7-b92cb8c06cd4")] // Small Chest
    [InlineData("830be430-bb68-49b4-86d1-e546a25c99ac")] // Legacy Large Wooden Chest
    public void PlacedStorageChestsAreEligible(string template) =>
        Assert.True(LedgerCirculation.IsStorageChest(Guid.Parse(template)));

    [Theory]
    [InlineData("e5b91ecb-9b31-4186-ac00-ef348d5dcebb")] // The Small Magic Chest item, before placement
    [InlineData("7105ee61-f16b-46e1-a315-dbacc971ca18")] // Player-planted refilling banana tree
    [InlineData("657d0b33-63a5-48f2-9e10-9c4bf915c828")] // World loot chest
    [InlineData("c3db66d6-89a5-4a6c-a8e3-d9a1f6009812")] // Player
    [InlineData("31608ff9-34ff-5999-b35b-61d0db83b609")] // The ledger's own storage slot
    public void OtherInventoriesAreIneligible(string template) =>
        Assert.False(LedgerCirculation.IsStorageChest(Guid.Parse(template)));

    [Fact]
    public void RangeRequiresTheCurrentVisitAndUsesItsOwnRequestSequence()
    {
        using var kiln = new KilnHarness();
        var mod = kiln.Load<KilnStorageTerminalMod>();
        var owner = kiln.Players.Join("Reader", rights: PlayerPermissions.AccessInventories);
        var visitor = kiln.Players.Join("Visitor", rights: PlayerPermissions.None);
        kiln.Spawned.AddTemplate(LedgerCirculation.LedgerTemplate, TemplateKind.Prop);
        kiln.Step();
        kiln.As(mod, () =>
        {
            var placed = Spawn.TryEntity(LedgerCirculation.LedgerTemplate, new(3, 2, 1));
            Assert.True(placed.Ok, placed.Reason);
            var ledger = new LedgerCirculation();
            var opened = Assert.IsType<LedgerOpened>(ledger.Observe(owner.Entity, placed.Entity));
            var range = new LedgerRangeRequest(1, placed.Entity, opened.Visit);
            Assert.Equal(StockStatus.AccessDenied, ledger.ReadRange(visitor.Entity, range).Status);
            Assert.Equal(StockStatus.OpenLedger, ledger.ReadRange(owner.Entity, range with { Visit = Guid.NewGuid() }).Status);
            // TestKit supplies no station/base service. A valid request reaches that check without exposing positions.
            var reply = ledger.ReadRange(owner.Entity, range);
            Assert.Equal(StockStatus.Unavailable, reply.Status);
            Assert.Empty(reply.Centers);
            Assert.Equal(StockStatus.Busy, ledger.ReadRange(owner.Entity, range).Status);
            Assert.Equal(StockStatus.Busy, ledger.ReadRange(owner.Entity, range with { Number = 2 }).Status);
            var stock = new LedgerRequest(1, LedgerAction.Read, placed.Entity, Visit: opened.Visit);
            Assert.Equal(StockStatus.Unavailable, ledger.Handle(owner.Entity, stock, StockSnapshot.MaxBytes).Status);
        });
    }
}
