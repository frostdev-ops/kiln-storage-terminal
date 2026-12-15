using Kiln;

namespace KilnStorageTerminal;

public sealed class KilnStorageTerminalMod : Mod
{
    private readonly LedgerCirculation _ledger = new();
    private readonly RelayFlame _flame = new();
    private LedgerParticleView? _particles;
    private LedgerViewSettings? _views;
    private NetChannel? _channel;
    private TerminalPanel? _terminal;
    private LedgerOpened? _clientVisit;
    private bool _loggedTransferStatus;

    public override void OnLoad()
    {
        // The host's rules (binding limit, chest reach, cross-base link limit). Each reading carries them.
        LedgerRules.Settings = Config.Register<LedgerServerSettings>(ConfigKind.Server).Value;
        LedgerCirculation.Log = Log;
        // "8" (0.6.0): bindings say when their chest is missing, readings carry the host's rules and the shown item.
        // "9" (0.8.1): a reading can carry one bound chest's stacks, bindings carry nicknames, a take names one chest slot.
        // "10" (0.8.2): stock, chest and backpack rows carry the item's look (category, rarity, level) for tips and the inspector;
        // an item request can move a backpack stack onto another backpack slot (Rearrange), and the backpack says whether it can.
        // "11" (0.10.0): cross-base linking (BaseLinks, LinkTargets, BaseLinkLimit, HomeAuth, PreparedBase, BindingAccess, BaseName).
        _channel = Network.Channel("kiln-storage-terminal:ledger", "11", maxMessageBytes: StockSnapshot.MaxBytes)
            .Register<LedgerRequest>((q, ctx) => _ = ReplyStock(ctx, q.Visit, () => Read(ctx.Player, q, ctx.Channel.MaxMessageBytes)), NetDirection.ToServer)
            .Register<LedgerItemRequest>((q, ctx) => _ = ReplyStock(ctx, q.Visit, () => _ledger.TransferItem(ctx.Player, q, ctx.Channel.MaxMessageBytes)), NetDirection.ToServer)
            .Register<LedgerRangeRequest>((q, ctx) => _ = ReplyRange(ctx, q), NetDirection.ToServer)
            .Register<StockSnapshot>((reply, _) => _terminal?.Receive(reply), NetDirection.ToClient)
            .Register<BackpackSnapshot>((bag, _) => _terminal?.Receive(bag), NetDirection.ToClient)
            .Register<LedgerRangeSnapshot>((reply, _) => _terminal?.ReceiveRange(reply), NetDirection.ToClient)
            .Register<LedgerOpened>((notice, _) => Open(notice), NetDirection.ToClient)
            .Register<LedgerParticlePulse>((pulse, _) => ReceiveParticles(pulse), NetDirection.ToClient);

        // The station event is optional on clients and in the offline host. All requests resolve live bases
        // independently, so the event can only evict a stale preparation earlier.
        if (Capabilities.Is("stations.events"))
            Events.On<BasesChangedEvent>(_ => _ledger.OnBasesChanged());
        Context.Tick.Pre += TickFlame;
        if (Client.IsClient)
        {
            var settings = Config.Register<LedgerClientSettings>(ConfigKind.Client);
            _particles = new(settings);
            _views = new(settings, Context.Scheduler.Post);
            Client.Tick += _particles.Tick;
            _terminal = new TerminalPanel(Request, RequestRange, RequestItem, () => _particles?.Visible ?? true,
                () => Context.Scheduler.Post(() => _particles?.Toggle()), _views);
            _terminal.Start();
        }
        Log.Info("Flamebound Ledger loaded.");
    }

    [Command("ledger status", Description = "Show cross-base ownership and authorization for the Flame Altar base you stand in.",
        Permission = CommandPermission.Everyone)]
    private string LedgerStatusCommand(CommandContext ctx) =>
        LedgerCrossBaseCommands.Status(_ledger.Env, ctx.Source.Player);

    [Command("ledger authorize", Description = "Authorize the Flame Altar base you stand in for your Flamebound Ledger cross-base links.",
        Permission = CommandPermission.Everyone)]
    private string LedgerAuthorizeCommand(CommandContext ctx) =>
        LedgerCrossBaseCommands.Authorize(_ledger.Env, ctx.Source.Player);

    [Command("ledger unclaim", Description = "Release your Flamebound Ledger authorization for the Flame Altar base you stand in.",
        Permission = CommandPermission.Everyone)]
    private string LedgerUnclaimCommand(CommandContext ctx) =>
        LedgerCrossBaseCommands.Unclaim(_ledger.Env, ctx.Source.Player);

    [Command("ledger trust", Description = "Allow an online player to use your Flamebound Ledger claim in the base you stand in.",
        Permission = CommandPermission.Everyone)]
    private string LedgerTrustCommand(CommandContext ctx, string player) =>
        LedgerCrossBaseCommands.SetTrust(_ledger.Env, ctx.Source.Player, player, allow: true);

    [Command("ledger untrust", Description = "Remove an online player from your Flamebound Ledger claim in the base you stand in.",
        Permission = CommandPermission.Everyone)]
    private string LedgerUntrustCommand(CommandContext ctx, string player) =>
        LedgerCrossBaseCommands.SetTrust(_ledger.Env, ctx.Source.Player, player, allow: false);

    private void TickFlame(in TickInfo tick) => _flame.Tick(SendParticles);

    private void SendParticles(EntityId player, LedgerParticlePulse pulse)
    {
        if (Client.IsHosting && player == Client.LocalPlayer)
            ReceiveParticles(pulse);
        else
            _channel?.SendTo(player, pulse);
    }

    private void ReceiveParticles(LedgerParticlePulse pulse)
    {
        uint session = Client.ClientWorldSession;
        long receivedAt = Environment.TickCount64;
        Client.Post(() =>
        {
            if (Client.InGame && Client.ClientWorldSession == session &&
                Environment.TickCount64 - receivedAt < RelayFlame.PulseMs) _particles?.DrawPulse(pulse);
        });
    }

    [Subscribe]
    private void OnInteraction(InteractionResultEvent e)
    {
        if (!e.Accepted || Client.IsRemote || _ledger.Observe(e.Guest, e.Host) is not { } notice) return;
        if (!_loggedTransferStatus)
        {
            if (CheckedTransfers.Available)
                Log.Info("Ledger drag-and-drop is available on this host.");
            else
                Log.Warn("Ledger drag-and-drop is off: Kiln's checked inventory moves are not available on this host right now.");
            _loggedTransferStatus = true;
        }
        if (Client.IsHosting && e.Guest == Client.LocalPlayer)
        {
            uint session = Client.ServerWorldSession;
            Client.Post(() =>
            {
                if (Client.IsHosting && session == Client.ServerWorldSession && e.Guest == Client.LocalPlayer) Open(notice);
            });
        }
        else if (_channel?.SendTo(e.Guest, notice) == false)
            Log.Debug("Ledger reader disconnected before the ledger opened.");
    }

    [Subscribe]
    private void OnServerStarted(ServerStartedEvent e)
    {
        _ledger.Clear();
        _flame.Clear();
    }

    private void Open(LedgerOpened notice)
    {
        Volatile.Write(ref _clientVisit, notice);
        _terminal?.Open(notice.Ledger);
    }

    private Task<StockSnapshot> Read(EntityId player, LedgerRequest request, int limit) =>
        request.Action switch
        {
            LedgerAction.TakeChest or LedgerAction.QuickStack => _ledger.Transfer(player, request, limit),
            LedgerAction.Rename => Task.FromResult(_ledger.Rename(player, request, limit)),
            LedgerAction.BindNearby or LedgerAction.BindAllNearby or LedgerAction.Unbind or LedgerAction.UnbindAll or
                LedgerAction.TakeBack =>
                _ledger.ChangeBindings(player, request, limit),
            _ => Task.FromResult(_ledger.Handle(player, request, limit))
        };

    private static bool HasInventory(StockSnapshot result) =>
        StockSnapshot.HasRows(result.Status) || result.Status == StockStatus.TooLarge;

    private async Task ReplyStock(NetContext ctx, Guid visit, Func<Task<StockSnapshot>> read)
    {
        try
        {
            var result = await read();
            if (!ctx.Reply(result) || !HasInventory(result)) return;
            foreach (var part in _ledger.Backpack(ctx.Player, visit, result, ctx.Channel.MaxMessageBytes))
                if (!ctx.Reply(part)) break;
        }
        catch (Exception e) { Log.Warn($"Ledger inventory request failed: {e.Message}"); }
    }

    private async Task<LedgerRangeSnapshot> Survey(EntityId player, LedgerRangeRequest q)
    {
        var reply = _ledger.ReadRange(player, q);
        if (reply.Status != StockStatus.Ready) return reply;
        var survey = await LedgerTerrainSurvey.Sample(reply, async () => { await Context.Scheduler.NextTick(); });
        return _ledger.CanReadSurvey(player, q) ? survey : LedgerRangeSnapshot.Notice(q.Number, StockStatus.OpenLedger);
    }

    private async Task ReplyRange(NetContext ctx, LedgerRangeRequest q)
    {
        try { ctx.Reply(await Survey(ctx.Player, q)); }
        catch (Exception e) { Log.Warn($"Ledger range survey failed: {e.Message}"); }
    }

    private bool Request(LedgerRequest q) => Route(q.Ledger, v => q with { Visit = v },
        (who, request, deliver) => HostedStock(who, request.Visit, () => Read(who, request, StockSnapshot.MaxBytes), deliver));

    private bool RequestItem(LedgerItemRequest q) => Route(q.Ledger, v => q with { Visit = v },
        (who, request, deliver) => HostedStock(who, request.Visit, () => _ledger.TransferItem(who, request, StockSnapshot.MaxBytes), deliver));

    private bool RequestRange(LedgerRangeRequest q) => Route(q.Ledger, v => q with { Visit = v },
        async (who, request, deliver) =>
        {
            var range = await Survey(who, request);
            deliver(panel => panel.ReceiveRange(range));
        });

    private async Task HostedStock(EntityId who, Guid visit, Func<Task<StockSnapshot>> read, Action<Action<TerminalPanel>> deliver)
    {
        var result = await read();
        var bag = HasInventory(result) ? _ledger.Backpack(who, visit, result, StockSnapshot.MaxBytes) : [];
        deliver(panel =>
        {
            panel.Receive(result);
            foreach (var part in bag) panel.Receive(part);
        });
    }

    private bool Route<T>(EntityId ledger, Func<Guid, T> stamp,
        Func<EntityId, T, Action<Action<TerminalPanel>>, Task> host) where T : notnull
    {
        if (Volatile.Read(ref _clientVisit) is not { } visit || visit.Ledger != ledger) return false;
        var request = stamp(visit.Visit);
        if (Client.IsRemote) return _channel?.SendToServer(request) == true;
        if (!Client.IsHosting || Client.LocalPlayer.IsNone) return false;
        var who = Client.LocalPlayer;
        var session = Client.ServerWorldSession;
        bool Current() => Client.IsHosting && session == Client.ServerWorldSession && who == Client.LocalPlayer &&
            Volatile.Read(ref _clientVisit) == visit;
        void Deliver(Action<TerminalPanel> update) => Client.Post(() =>
        {
            if (Current() && _terminal is { } panel) update(panel);
        });
        async Task Run()
        {
            try { if (Current()) await host(who, request, Deliver); }
            catch (Exception e) { Log.Warn($"Hosted ledger request failed: {e.Message}"); }
        }
        Context.Scheduler.Post(() => _ = Run());
        return true;
    }

    [Subscribe]
    private void OnPlayerLeft(PlayerLeftEvent e) => _ledger.Forget(e.Player.Entity);

    [Subscribe]
    private void OnServerStopping(ServerStoppingEvent e)
    {
        _loggedTransferStatus = false;
        _ledger.Clear();
        _flame.Clear();
    }

    public override void OnUnload()
    {
        LedgerRules.Settings = new();
        LedgerCirculation.Log = null;
        _ledger.Clear();
        Context.Tick.Pre -= TickFlame;
        _flame.Clear();
        Volatile.Write(ref _clientVisit, null);
        _terminal?.Dispose();
        _terminal = null;
        if (_particles is { } particles)
        {
            Client.Tick -= particles.Tick;
            particles.Dispose();
            _particles = null;
        }
        _views?.Dispose();
        _views = null;
        _channel?.Dispose();
    }
}
