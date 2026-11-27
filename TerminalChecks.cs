using Kiln;
using Kiln.Testing;

namespace KilnStorageTerminal;

public sealed class TerminalChecks
{
    [KilnTest]
    public void AnUnidentifiedReaderGetsNoStock()
    {
        var reply = new LedgerCirculation().Handle(EntityId.None, new(42, LedgerAction.Read, new(1024)), StockSnapshot.MaxBytes);
        Assert.True(reply.Number == 42 && reply.Status == StockStatus.AccessDenied && reply.Rows.Length == 0);
    }

    [KilnTest]
    public void StockTotalsAndChestNamesSurviveGameTransportPadding()
    {
        var item = new ItemId(7);
        var count = (long)int.MaxValue + 1;
        BindingRow[] chests = [new(Guid.NewGuid(), "Étain", true)];
        var snapshot = StockSnapshot.FromStock(13, new Dictionary<ItemId, long> { [item] = count },
            StockSnapshot.MaxBytes, chests, true, StockStatus.Ready);
        var writer = new NetWriter();
        snapshot.Encode(writer);
        while (writer.Length % 4 != 0) writer.Byte(0);
        var reader = new NetReader(writer.WrittenSpan);
        var reply = StockSnapshot.Decode(ref reader);
        Assert.True(reply.Number == 13 && reply.Status == StockStatus.Ready && reader.End && reply.CanBind);
        Assert.True(reply.Rows.Length == 1 && reply.Rows[0] == new StockRow(item, count));
        Assert.True(reply.Bindings.Length == 1 && reply.Bindings[0] == chests[0]);
    }

    [KilnTest]
    public void ChestBindingRequestSurvivesGameTransportPadding()
    {
        var request = new LedgerRequest(17, LedgerAction.BindNearby, new(1024), new(1025), Visit: Guid.NewGuid());
        var writer = new NetWriter();
        request.Encode(writer);
        while (writer.Length % 4 != 0) writer.Byte(0);
        var reader = new NetReader(writer.WrittenSpan);
        Assert.True(request == LedgerRequest.Decode(ref reader) && reader.End);
    }
}
