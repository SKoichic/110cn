using Serve100.Game;
using Serve100.Protocol;
namespace Serve100.Host;

// N124 in the first-entry projection starts the native C15/C16 opening flow.
// Completion remains here; initialization must not start a competing run.
public static class LocalTutorialModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,LocalQuestsModule? quests=null)
        =>routes.Select(route=>route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:39 or 143}
            ?new KeyValuePair<RouteKey,IFrameHandler>(route.Key,new Handler(route.Value,quests)):route);
    public static async ValueTask ProjectCompletionAsync(LocalTutorialOutcome outcome,RouteContext context,ushort sequence,CancellationToken token)
    {
        var actor=LocalEntryModule.View(outcome.Account.Selected!);
        // 110CN 的 N23/N24 是 U32 城镇/区域加多角色表；用 100 版 12 字节 Town 会被客户端
        // 判成坏包（客户端回报 opcode 24 解析错误），教程结束就停在副本场景里。
        (ushort Opcode,byte[] Body)[] bodies=[(2,LocalActorProjection.Mode1(context,actor,full:true)),
            ..LocalSpecialAssetsModule.RuneRefresh(outcome.Account.Selected!),
            (23,context.Client110Bridge?Client110EntryPackets.Area(actor):LocalEntryPackets.Area(actor)),
            (24,context.Client110Bridge?Client110EntryPackets.Town(actor):LocalEntryPackets.Town(actor))];
        foreach(var (opcode,body) in bodies)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    }
    private sealed class Handler(IFrameHandler inner,LocalQuestsModule? quests):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(result.Outcome is "LocalDungeonCombatAccepted" or "LocalDungeonCombatReplay"
                &&account?.Selected is {Gameplay.Tutorial.Completed:false}
                &&context.Session.Snapshot.Get<LocalDungeonState>() is {Gate:LocalTutorialRules.Gate,Room:{} room,Definition:{} definition} run
                &&room.X==definition.BossX&&room.Y==definition.BossY&&run.ClearedRooms.Contains((room.X,room.Y)))
            {
                var completion=await context.Session.SubmitAsync(new LocalTutorialFinishRunCommand(run.RunId),token);
                var tutorial=completion.Outcome as LocalTutorialOutcome??throw new ProtocolException("Unexpected opening finish result");
                await context.RecordResultAsync(tutorial.Completed?"LocalTutorialCompleted":"LocalTutorialCompletionRejected",tutorial.Reason);
                if(tutorial.Completed)
                {
                    await ProjectCompletionAsync(tutorial,context,packet.Sequence,token);
                    if(quests is not null)await quests.AcceptDeferredOpeningQuestAsync(context,token);
                }
                return result;
            }
            // 客户端用 C143 结束开场（例如从教程副本返回城镇后）时，同样要接上被推迟的开场任务，
            // 否则开场任务链不会开始，客户端会一直没有可接任务。
            if(result.Outcome is "LocalTutorialCompleted"&&quests is not null)
                await quests.AcceptDeferredOpeningQuestAsync(context,token);
            return result;
        }
    }
}
