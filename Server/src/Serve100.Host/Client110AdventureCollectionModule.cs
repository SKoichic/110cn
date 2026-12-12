using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed record Client110AdventureCollectionSupport(Client110AdventureCollectionCatalog? Catalog)
{
    public static Client110AdventureCollectionSupport Load(PvfResourceProvider pvf)
    {
        try { return new(Client110AdventureCollectionResources.Load(pvf)); }
        catch (FileNotFoundException) { return new(Catalog: null); }
    }
}

internal sealed class Client110AdventureCollectionModule(ILocalQuestCatalog? quests = null) : IFrameHandler
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(ILocalQuestCatalog? quests = null)
    {
        yield return new(
            new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110AdventureCollectionPackets.RequestOpcode),
            LocalSessionProjectionGate.Serialize(new Client110AdventureCollectionModule(quests)));
    }

    private readonly ILocalQuestCatalog? _quests = quests;

    // 图鉴引导任务（objective=register adventure collection equip item）以图鉴状态为准：
    // 物品已经在账号图鉴里时，直接把该角色的任务目标推进到可完成，避免"先登记后接任务"卡死。
    internal static async ValueTask TriggerCollectionQuestsAsync(RouteContext context,
        Client110AdventureCollectionState state, ILocalQuestCatalog? quests, ushort sequence, CancellationToken token)
    {
        if (quests is null) return;
        if (context.Session.Snapshot.Get<LocalAccountSnapshot>() is not { Phase: LocalEntryPhase.TownReady, Selected: { } character })
            return;
        foreach (var (id, active) in character.Gameplay.Quests.Active)
        {
            if (active.Remaining.IsDefaultOrEmpty || active.Remaining[0] == 0) continue;
            var quest = quests.Get(id);
            if (quest is null || !quest.Client110Verified || quest.Kind != LocalQuestKind.ClientAction
                || quest.ObjectiveType != "register adventure collection equip item") continue;
            var required = quest.Data.Where(value => value > 0).Select(value => (uint)value).ToArray();
            if (required.Length == 0) continue;
            if (!required.All(item => state.EquipItems.Contains(item) || state.CardItems.Contains(item))) continue;
            try
            {
                await context.Session.SubmitAsync(new LocalQuestTriggerCommand(id, 0, 0), token);
                await context.RecordResultAsync("Client110AdventureCollectionQuest", $"quest={id}; objective=collection");
                // 目标在服务端推进到 0 后必须重新投影任务列表，否则客户端仍显示未完成。
                if (context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is { } updated)
                    await Client110QuestsCommerceModule.ProjectQuestsInternalAsync(context, sequence, updated, quests, null, token);
            }
            catch (InvalidDataException error)
            {
                await context.RecordResultAsync("Client110AdventureCollectionQuestSkipped", $"quest={id}; {error.Message}");
            }
        }
    }

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
    {
        Client110AdventureCollectionRequest request;
        try
        {
            request = Client110AdventureCollectionPackets.ReadRequest(packet.Body);
        }
        catch (ProtocolException ex)
        {
            await SendAckAsync(context, packet.Sequence, Client110AdventureCollectionPackets.Reject(3), token);
            return new("Client110AdventureCollectionRejected", ex.Message);
        }

        if (request.Operation != 0)
        {
            await SendAckAsync(context, packet.Sequence, Client110AdventureCollectionPackets.Reject(3), token);
            return new("Client110AdventureCollectionRejected", $"Unsupported op={request.Operation}");
        }

        var effect = await context.Session.SubmitAsync(
            new Client110AdventureCollectionRegisterCommand(request.CollectionType, request.InventoryLocation, request.Slot),
            token);
        if (effect.Outcome is not Client110AdventureCollectionOutcome outcome)
        {
            await SendAckAsync(context, packet.Sequence, Client110AdventureCollectionPackets.Reject(3), token);
            return new("Client110AdventureCollectionRejected", "Missing outcome");
        }

        if (outcome.Error != 0)
        {
            await SendAckAsync(context, packet.Sequence, Client110AdventureCollectionPackets.Reject(outcome.Error), token);
            return new("Client110AdventureCollectionRejected", outcome.Reason ?? outcome.Error.ToString());
        }

        if (outcome.BeforeAssets is not null && outcome.Assets is not null)
        {
            if (outcome.TouchedOrdinaryBag)
                await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, packet.Sequence, outcome.BeforeAssets, outcome.Assets, token);
            if (outcome.TouchedAccountCargo)
                await Client110AssetsSkillsModule.ProjectAccountCargoChange110Async(context, packet.Sequence, outcome.BeforeAssets, outcome.Assets, token);
        }
        if (outcome.SentRewardsByMail)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalServerNoticePackets.Opcode, packet.Sequence,
                LocalServerNoticePackets.Announcement("背包已满，冒险图鉴奖励已发送至邮箱。")), token);
        }

        await SendNoticeForTypeAsync(context, packet.Sequence, request.CollectionType, outcome.State, token);
        await TriggerCollectionQuestsAsync(context, outcome.State, _quests, packet.Sequence, token);
        await SendAckAsync(context, packet.Sequence,
            Client110AdventureCollectionPackets.Ack(0, request.CollectionType, outcome.RegisteredItemId), token);
        return new("Client110AdventureCollectionRegistered", $"type={request.CollectionType}; item={outcome.RegisteredItemId}");
    }

    public static async ValueTask ProjectTownAsync(RouteContext context, ushort sequence, ILocalQuestCatalog? quests, CancellationToken token)
    {
        if (context.Session.Snapshot.Get<LocalAccountSnapshot>() is not { Phase: LocalEntryPhase.TownReady, Selected: not null })
            return;
        var effect = await context.Session.SubmitAsync(new Client110AdventureCollectionSyncCommand(), token);
        if (effect.Outcome is not Client110AdventureCollectionOutcome { Error: 0 } outcome)
            return;
        await SendNoticeForTypeAsync(context, sequence, Client110AdventureCollectionPackets.CardCollectionType, outcome.State, token);
        await SendNoticeForTypeAsync(context, sequence, Client110AdventureCollectionPackets.EquipCollectionType, outcome.State, token);
        await TriggerCollectionQuestsAsync(context, outcome.State, quests, sequence, token);
    }

    private static ValueTask SendNoticeForTypeAsync(
        RouteContext context,
        ushort sequence,
        int collectionType,
        Client110AdventureCollectionState state,
        CancellationToken token)
    {
        var (items, groups) = state.ForType(collectionType);
        return context.SendAsync(
            PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,
                0,
                Client110AdventureCollectionPackets.NoticeOpcode,
                sequence,
                Client110AdventureCollectionPackets.Notice(collectionType, items.ToArray(), groups.ToArray())),
            token);
    }

    private static ValueTask SendAckAsync(RouteContext context, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(
            PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,
                1,
                Client110AdventureCollectionPackets.RequestOpcode,
                sequence,
                body),
            token);
}
