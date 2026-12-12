using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>
/// 单机（SQLite）唯一的持久化 owner。它继承 <see cref="SqliteStateStore"/>，因此一个实例同时满足
/// 账号/入口/资产契约与全部扩展契约。MySQL 下这些契约都由同一个 <c>MySqlStateStore</c> 持有，
/// 组合根只需要按契约取同一个实例；单机保持同一形状，业务层与执行器接线不再需要按存储分支。
///
/// 尚未迁移进 SQLite 的功能仍然返回空读或抛出 <see cref="InvalidDataException"/>（业务拒绝），
/// 绝不静默丢弃玩家进度，也不会让未实现的命令穿透成未处理异常断开连接。
/// </summary>
public sealed class SqliteLocalStorage(string path,ILocalAssetCarryPolicy? carryPolicy=null) : SqliteStateStore(path,carryPolicy),
    ILocalGmOfflineGrantStore, ILocalPartyDungeonStore, ILocalEvildomWarStore, ILocalEvildomChallengeStore,
    ILocalExileStore, ILocalBlackPurgatoryStore, ILocalSocialTransferStore, ILocalClient110FriendDirectory,
    ILocalAuctionStore, ILocalAuctionMarketStore, ILocalGuildStore, ILocalGuildPanelStore, ILocalGuildFoundingStore,
    ILocalGuildLifecycleStore, ILocalGuildCargoStore, ILocalGuildServicesStore, ILocalGuildGrowthStore,
    ILocalGuildDungeonStore, ILocalGuildPartyDungeonStore, ILocalRaidRewardStore, ILocalRaidBiddingStore,
    ILocalRaidSharedAdmissionStore, ILocalRaidSharedDurableReceiptReader,
    IClient110AchievementStore, IClient110AdventureCollectionStore, IClient110MonsterCollectionStore,
    IClient110ItemDictionaryBookmarkStore, IClient110SkinStorageStore, ILocalAradGabrielStore,
    IClient110CardLotteryStore, IClient110AttendanceEventsStore, IClient110GrowthSupportStore,
    IClient110NightmareCloisterStore, IClient110ChnWeeklyMissionStore, IClient110DungeonAndLifeStore,
    IClient110AdvancedDungeonStore, IClient110AccountFriendStore, IClient110MainMissionStore,
    IClient110ReturnStore, IClient110GuildPersistence,
    ILocalClient110AccountFlagStore, ILocalAccountStoryStore, ILocalAdventurePurchaseStore, ILocalAradDailyStore,
    ILocalGmRosterMailStore, ILocalMedalGemStore, ILocalMidsummer2021Store, ILocalRosterLayoutStore,
    ILocalSirocoQuestStore
{
    private const string GuildExtensionKey = "client110:guild:extension:v1";
    private readonly object guildGate = new();
    private Client110GuildPersistenceSnapshot? guildSnapshot;

    private static InvalidDataException Unavailable(string feature)
        => new($"单机存档暂不支持{feature}");

    public Task<LocalGmOfflineGrantResult> GrantWalletAsync(LocalGmWalletGrantCommand command, CancellationToken token)
        => Task.FromResult(new LocalGmOfflineGrantResult(LocalGmOfflineGrantStatus.Rejected, Reason: "单机存档暂不支持离线 GM 发放"));
    public Task<LocalGmOfflineGrantResult> GrantMailAsync(LocalGmMailGrantCommand command, LocalItemTemplate? template, CancellationToken token)
        => Task.FromResult(new LocalGmOfflineGrantResult(LocalGmOfflineGrantStatus.Rejected, Reason: "单机存档暂不支持离线 GM 邮件"));
    public Task<(LocalAccountSnapshot Target, LocalAssetsSnapshot Assets)> ReadGmMailTargetAsync(
        LocalAccountSnapshot owner, ushort target, CancellationToken token)
        => throw Unavailable("GM 角色邮件");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGmRosterMailAsync(LocalAccountSnapshot owner,
        LocalAccountSnapshot target, LocalAssetsSnapshot before, LocalGmOfflineGrantPlan plan,
        LocalGmMailGrantCommand command, LocalItemTemplate? template, DateTimeOffset now, CancellationToken token)
        => throw Unavailable("GM 角色邮件");

    public ValueTask<IPreparedLocalPartyDungeonWrite> PreparePartyDungeonAsync(ImmutableArray<LocalPartyDungeonMemberCommit> members, CancellationToken token)
        => throw Unavailable("组队副本提交");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareAdmissionAsync(ImmutableArray<LocalEvildomWarAdmissionMember> members, CancellationToken token)
        => throw Unavailable("dnf 战 Admission");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareEntryAsync(ImmutableArray<LocalEvildomChallengeEntryMember> members, CancellationToken token)
        => throw Unavailable("异面入侵入场");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareCombatAsync(ImmutableArray<LocalEvildomChallengeCombatMember> members, CancellationToken token)
        => throw Unavailable("异面入侵战斗");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareLifeAsync(LocalEvildomChallengeLifeMember member, CancellationToken token)
        => throw Unavailable("异面入侵生命");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareReturnAsync(ImmutableArray<LocalEvildomChallengeLifeMember> members, CancellationToken token)
        => throw Unavailable("异面入侵返回");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareExileAsync(LocalExileWritePlan plan, CancellationToken token)
        => throw Unavailable("放逐者山脉");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareBlackPurgatoryAsync(ImmutableArray<LocalBlackPurgatoryMemberCommit> members, CancellationToken token)
        => throw Unavailable("黑色炼狱");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareGuildPartyDungeonAsync(LocalGuildPartyDungeonWritePlan plan, CancellationToken token)
        => throw Unavailable("公会组队副本");

    public Task<LocalSocialCharacter?> FindSocialCharacterAsync(string name, CancellationToken token)
        => Task.FromResult<LocalSocialCharacter?>(null);
    public async Task<LocalSocialParticipant> ReadSocialParticipantAsync(LocalAccountSnapshot expected, CancellationToken token)
    {
        var account = await ReadLocalEntryAsync(expected.OwnerGuid, expected.Epoch, token);
        var assets = await ReadAssetsAsync(account, token);
        return new(account, assets);
    }
    public ValueTask<IPreparedLocalSocialTransferWrite> PrepareSocialTransferAsync(LocalSocialTransferPlan plan, CancellationToken token)
        => throw Unavailable("跨账号转移");

    public Task<IReadOnlyList<LocalSocialCharacter>> ReadClient110FriendTargetsAsync(IReadOnlyList<ushort> characters, CancellationToken token)
        => Task.FromResult<IReadOnlyList<LocalSocialCharacter>>([]);

    public Task<ImmutableArray<LocalAuctionListingView>> ReadAuctionListingsAsync(CancellationToken token)
        => Task.FromResult(ImmutableArray<LocalAuctionListingView>.Empty);
    public Task<ImmutableArray<LocalAuctionExpiryCandidate>> ReadDueAuctionListingsAsync(long now, long afterListingId, CancellationToken token)
        => Task.FromResult(ImmutableArray<LocalAuctionExpiryCandidate>.Empty);
    public Task<LocalAuctionBook> ReadAuctionBookAsync(uint? itemId, CancellationToken token)
        => Task.FromResult(new LocalAuctionBook([], []));
    public Task<LocalAuctionSearchPage> ReadAuctionPageAsync(LocalAuctionSearchPlan plan, long now, CancellationToken token)
        => Task.FromResult(new LocalAuctionSearchPage(0, [], []));
    public Task<LocalAuctionMarketSnapshot> ReadAuctionMarketAsync(uint itemId, byte subtype, CancellationToken token)
        => Task.FromResult(new LocalAuctionMarketSnapshot([], []));
    public Task<LocalSocialCharacter?> FindAuctionSellerAsync(ushort characterId, CancellationToken token)
        => Task.FromResult<LocalSocialCharacter?>(null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAuctionAsync(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalAuctionPlan plan, ILocalAuctionPolicy policy, CancellationToken token)
        => throw Unavailable("拍卖上架");
    public ValueTask<IPreparedLocalAuctionExpiryWrite> PrepareAuctionExpiryAsync(LocalSocialParticipant owner, ushort characterId,
        long listingId, ILocalAuctionPolicy policy, long now, CancellationToken token)
        => throw Unavailable("拍卖到期");

    public ValueTask<LocalGuildSnapshot?> ReadGuildAsync(LocalAccountSnapshot expected, CancellationToken token)
        => ValueTask.FromResult<LocalGuildSnapshot?>(null);
    public ValueTask<bool> GuildNameAvailableAsync(LocalAccountSnapshot expected, string name, CancellationToken token)
        => ValueTask.FromResult(true);
    public ValueTask<IPreparedLocalGuildWrite> PrepareGuildCreateAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
        string name, LocalGuildDefinition definition, CancellationToken token)
        => throw Unavailable("公会创建");
    public ValueTask<LocalGuildApplicationView> ReadApplicationsAsync(LocalAccountSnapshot account, ushort opcode, CancellationToken token)
        => ValueTask.FromResult(new LocalGuildApplicationView());
    public ValueTask<IPreparedGuildApplication> PrepareApplicationAsync(LocalAccountSnapshot account, LocalGuildApplicationCommand command,
        CancellationToken token, LocalAssetsSnapshot? expectedAssets = null)
        => throw Unavailable("公会申请");
    public ValueTask<LocalGuildDirectoryPage> ReadGuildDirectoryAsync(LocalAccountSnapshot expected, LocalGuildSearch? search, CancellationToken token)
        => ValueTask.FromResult(new LocalGuildDirectoryPage(0, 0, [], []));
    public ValueTask<LocalGuildDirectoryDetail?> FindGuildDetailAsync(LocalAccountSnapshot expected, string name, CancellationToken token)
        => ValueTask.FromResult<LocalGuildDirectoryDetail?>(null);
    public ValueTask<IPreparedLocalGuildFoundingWrite> PrepareGuildFoundingAsync(LocalGuildFoundingPlan plan, CancellationToken token)
        => throw Unavailable("公会创立");
    public ValueTask<IPreparedLocalGuildLifecycleWrite> PrepareGuildLifecycleAsync(LocalGuildLifecyclePlan plan, CancellationToken token)
        => throw Unavailable("公会生命周期");
    public ValueTask<LocalGuildCargoSnapshot> ReadGuildCargoAsync(LocalAccountSnapshot expected, CancellationToken token)
        => throw Unavailable("公会金库");
    public ValueTask<IPreparedLocalGuildCargoWrite> PrepareGuildCargoAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
        LocalGuildCargoSnapshot cargo, LocalGuildCargoPlan plan, ILocalGuildCargoPolicy policy, CancellationToken token)
        => throw Unavailable("公会金库写入");
    public ValueTask<IPreparedLocalGuildServicesWrite> PrepareGuildServicesAsync(LocalAccountSnapshot expected, LocalGuildServicesPlan plan, CancellationToken token)
        => throw Unavailable("公会服务");
    public ValueTask<LocalGuildGrowthSnapshot> ReadGuildGrowthAsync(LocalAccountSnapshot expected, CancellationToken token)
        => throw Unavailable("公会成长");
    public ValueTask<IPreparedLocalGuildGrowthWrite> PrepareGuildGrowthAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
        LocalGuildGrowthSnapshot snapshot, LocalGuildGrowthCommand command, LocalGuildGrowthDefinition definition, CancellationToken token)
        => throw Unavailable("公会成长写入");
    public ValueTask<LocalGuildDungeonSnapshot> ReadGuildDungeonAsync(LocalAccountSnapshot expected, CancellationToken token)
        => throw Unavailable("公会副本状态");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonEntryAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
        LocalCharacter nextCharacter, LocalAssetsSnapshot next, LocalGuildDungeonEntryPlan plan, CancellationToken token)
        => throw Unavailable("公会副本入场");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonClearAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
        LocalCharacter nextCharacter, LocalAssetsSnapshot next, LocalGuildDungeonClearPlan plan, CancellationToken token)
        => throw Unavailable("公会副本通关");

    public ValueTask<IPreparedLocalRaidRewardCompletion> PrepareSharedRaidCompletionAsync(LocalRaidRewardCompletionRequest request, CancellationToken token)
        => throw Unavailable("团本结算");
    public Task<LocalRaidRewardCompletion?> ReadSharedRaidCompletionAsync(Guid raidId, byte stageIndex, CancellationToken token)
        => Task.FromResult<LocalRaidRewardCompletion?>(null);
    public Task<ImmutableArray<LocalRaidRewardEntitlement>> ReadSharedRaidRewardsAsync(LocalAccountSnapshot expected, CancellationToken token)
        => Task.FromResult(ImmutableArray<LocalRaidRewardEntitlement>.Empty);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareSharedRaidRewardClaimAsync(LocalRaidRewardClaim claim, CancellationToken token)
        => throw Unavailable("团本奖励领取");
    public ValueTask<IPreparedLocalRaidAttemptClose> PrepareSharedRaidFailureAsync(LocalRaidSharedRuntime runtime, CancellationToken token)
        => throw Unavailable("团本失败关闭");
    public Task<string?> ReadSharedRaidFailureAsync(LocalRaidSharedRuntime runtime, CancellationToken token)
        => Task.FromResult<string?>(null);
    public ValueTask<IPreparedLocalRaidBiddingWrite> PrepareRaidBiddingCreationAsync(LocalRaidBiddingCreation creation, CancellationToken token)
        => throw Unavailable("团本竞拍");
    public Task<LocalRaidBiddingAuction?> ReadRaidBiddingAsync(Guid raidId, CancellationToken token)
        => Task.FromResult<LocalRaidBiddingAuction?>(null);
    public Task<ImmutableArray<LocalRaidBiddingAuction>> ReadActiveRaidBiddingsPageAsync(Guid? afterRaidId, CancellationToken token)
        => Task.FromResult(ImmutableArray<LocalRaidBiddingAuction>.Empty);
    public ValueTask<IPreparedLocalRaidBiddingBidWrite> PrepareRaidBiddingBidAsync(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalRaidBiddingAuction expected, LocalRaidBiddingIntent intent, CancellationToken token)
        => throw Unavailable("团本竞拍出价");
    public ValueTask<IPreparedLocalRaidBiddingWrite> PrepareRaidBiddingAdvanceAsync(LocalRaidBiddingAuction expected, CancellationToken token)
        => throw Unavailable("团本竞拍推进");
    public Task<bool> HasPendingRaidBiddingCreditAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult(false);
    public Task<ImmutableArray<LocalRaidBiddingCredit>> ReadRaidBiddingCreditsPageAsync(LocalAccountSnapshot expected, string? afterKey, CancellationToken token)
        => Task.FromResult(ImmutableArray<LocalRaidBiddingCredit>.Empty);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareRaidBiddingCreditClaimAsync(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalRaidBiddingCredit credit, CancellationToken token)
        => throw Unavailable("团本竞拍分红");
    public ValueTask<IPreparedLocalRaidSharedAdmissionWrite> PrepareSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request, CancellationToken token)
        => throw Unavailable("团本入场");
    public Task<LocalRaidSharedAdmissionReceipt?> ReadSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request, CancellationToken token)
        => Task.FromResult<LocalRaidSharedAdmissionReceipt?>(null);
    public Task<LocalRaidSharedAdmissionReceipt?> ReadCommittedAdmissionAsync(LocalRaidSharedAdmissionRequest request, CancellationToken token)
        => Task.FromResult<LocalRaidSharedAdmissionReceipt?>(null);
    public Task<bool> ReadCommittedRevivalAsync(LocalRaidSharedRevivalPlan plan, CancellationToken token)
        => Task.FromResult(false);

    public Task<Client110AchievementProjection> ReadClient110AchievementsAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult(new Client110AchievementProjection(0, [], []));
    public ValueTask<IPreparedCommandEffect> PrepareClient110AchievementProjectionAsync(LocalAccountSnapshot account, Client110AchievementProjectCommand request, CancellationToken token)
        => throw Unavailable("成就投影");
    public Task<Client110AdventureCollectionState> ReadAdventureCollectionAsync(LocalAccountSnapshot expected, CancellationToken token)
        => Task.FromResult(Client110AdventureCollectionState.Empty);
    public ValueTask<IPreparedCommandEffect> PrepareAdventureCollectionRegisterAsync(LocalAccountSnapshot expected, Client110AdventureCollectionRegisterCommand request, CancellationToken token)
        => throw new LocalAdventureCollectionRefusal(3, "单机存档暂不支持冒险图鉴");
    public Task<Client110MonsterCollectionState> ReadMonsterCollectionAsync(LocalAccountSnapshot expected, CancellationToken token)
        => Task.FromResult(Client110MonsterCollectionState.Empty);
    public ValueTask<IPreparedCommandEffect> PrepareMonsterCollectionConvertAsync(LocalAccountSnapshot expected, Client110MonsterCollectionConvertCommand request, CancellationToken token)
        => throw new LocalMonsterCollectionRefusal(3, "单机存档暂不支持怪物图鉴");
    public ValueTask<IPreparedCommandEffect> PrepareMonsterCollectionUpgradeAsync(LocalAccountSnapshot expected, Client110MonsterCollectionUpgradeCommand request, CancellationToken token)
        => throw new LocalMonsterCollectionRefusal(3, "单机存档暂不支持怪物图鉴");
    public ValueTask<IPreparedCommandEffect> PrepareMonsterCollectionGroupRewardAsync(LocalAccountSnapshot expected, Client110MonsterCollectionGroupRewardCommand request, CancellationToken token)
        => throw new LocalMonsterCollectionRefusal(3, "单机存档暂不支持怪物图鉴");
    public ValueTask<IPreparedCommandEffect> PrepareMonsterPieceUseItemAsync(LocalAccountSnapshot expected, Client110MonsterPieceUseItemCommand request, CancellationToken token)
        => throw new LocalMonsterCollectionRefusal(3, "单机存档暂不支持怪物碎片");
    public ValueTask<IPreparedCommandEffect> PrepareMonsterPieceGrantAsync(LocalAccountSnapshot expected, Client110MonsterPieceGrantCommand request, CancellationToken token)
        => throw new LocalMonsterCollectionRefusal(3, "单机存档暂不支持怪物碎片");
    public Task<Client110ItemDictionaryBookmarkState> ReadItemDictionaryBookmarksAsync(LocalAccountSnapshot expected, CancellationToken token)
        => Task.FromResult(Client110ItemDictionaryBookmarkState.Empty);
    public Task<Client110ItemDictionaryBookmarkState> UpdateItemDictionaryBookmarksAsync(LocalAccountSnapshot expected, byte operation, short category, uint itemId, CancellationToken token)
        => throw new LocalEntryPersistenceException("Client110ItemDictionaryBookmark", new InvalidDataException("单机存档暂不支持道具词典收藏"));
    public Task<Client110SkinStorageSnapshot> ReadSkinStorageAsync(LocalAccountSnapshot expected, CancellationToken token)
        => Task.FromResult(Client110SkinStorageSnapshot.Empty(expected.Selected?.Id ?? 0));
    public ValueTask<IPreparedCommandEffect> PrepareVoucherUseAsync(LocalAccountSnapshot expected, Client110SkinVoucherUseCommand command, LocalChannelTownScene? townScene, CancellationToken token)
        => throw new Client110SkinStorageRefusal(3, "单机存档暂不支持装扮栏");
    public ValueTask<IPreparedCommandEffect> PrepareSelectAsync(LocalAccountSnapshot expected, Client110SkinSelectCommand command, CancellationToken token)
        => throw new Client110SkinStorageRefusal(3, "单机存档暂不支持装扮栏");
    public ValueTask<IPreparedCommandEffect> PrepareMakeWeaponSkinAsync(LocalAccountSnapshot expected, Client110MakeWeaponSkinCommand command, CancellationToken token)
        => throw new Client110SkinStorageRefusal(3, "单机存档暂不支持装扮栏");
    public ValueTask<IPreparedCommandEffect> PrepareEmoticonShortcutSaveAsync(LocalAccountSnapshot expected, Client110EmoticonShortcutSaveCommand command, CancellationToken token)
        => throw new Client110SkinStorageRefusal(3, "单机存档暂不支持装扮栏");
    public ValueTask<IPreparedCommandEffect> PrepareChangeEmotionAsync(LocalAccountSnapshot expected, Client110ChangeEmotionCommand command, CancellationToken token)
        => throw new Client110SkinStorageRefusal(3, "单机存档暂不支持装扮栏");
    public Task<(LocalAradGabrielState State, DateTimeOffset Now)> ReadAradGabrielAsync(LocalAccountSnapshot expected, CancellationToken token)
        => Task.FromResult((new LocalAradGabrielState(), DateTimeOffset.UtcNow));
    public ValueTask<IPreparedCommandEffect> PrepareAradGabrielTriggerAsync(LocalAccountSnapshot expected, bool forceOpen, CancellationToken token)
        => throw new LocalAradRefusal(3);
    public ValueTask<IPreparedCommandEffect> PrepareAradGabrielBuyAsync(LocalAccountSnapshot expected, uint itemId, CancellationToken token)
        => throw new LocalAradRefusal(3);
    public ValueTask<IPreparedCommandEffect> PrepareAradGabrielCloseAsync(LocalAccountSnapshot expected, CancellationToken token)
        => throw new LocalAradRefusal(3);
    public Task<Client110CardLotteryState?> ReadClient110CardLotteryAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult<Client110CardLotteryState?>(null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110CardLotteryAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, Client110CardLotteryPlan plan, CancellationToken token)
        => throw Unavailable("卡片抽奖");
    public Task<Client110AttendanceEventsState?> ReadClient110AttendanceEventsAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult<Client110AttendanceEventsState?>(null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110AttendanceEventsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, Client110AttendanceEventsPlan plan, CancellationToken token)
        => throw Unavailable("累积在线与战令活动");
    public Task<Client110GrowthSupportState?> ReadClient110GrowthSupportAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult<Client110GrowthSupportState?>(null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110GrowthSupportAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot? before, Client110GrowthSupportPlan plan, CancellationToken token)
        => throw Unavailable("成长支援");
    public Task<Client110NightmareCloisterState?> ReadClient110NightmareCloisterAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult<Client110NightmareCloisterState?>(null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110NightmareCloisterAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot? before, Client110NightmareCloisterPlan plan, CancellationToken token)
        => throw Unavailable("噩梦回廊");
    public Task<Client110ChnWeeklyMissionState?> ReadClient110ChnWeeklyMissionAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult<Client110ChnWeeklyMissionState?>(null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110ChnWeeklyMissionAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot? before, Client110ChnWeeklyMissionPlan plan, CancellationToken token)
        => throw Unavailable("周常任务");
    Task<Client110DungeonAndLifeState> IClient110DungeonAndLifeStore.ReadAsync(string account, CancellationToken token)
        => Task.FromResult(Client110DungeonAndLifeState.Empty);
    public Task<Client110DungeonAndLifeState> MutateAsync(string account, Func<Client110DungeonAndLifeState, Client110DungeonAndLifeState> mutate, CancellationToken token)
        => throw Unavailable("副本与生活");
    public Task<Client110AdvancedDungeonWeeklyState> ReadWeeklyAsync(string account, CancellationToken token)
        => Task.FromResult(Client110AdvancedDungeonWeeklyState.Empty);
    public Task<Client110AdvancedDungeonWeeklyState> MutateWeeklyAsync(string account, Func<Client110AdvancedDungeonWeeklyState, Client110AdvancedDungeonWeeklyState> mutate, CancellationToken token)
        => throw Unavailable("高级副本周常");
    public Task<Client110NoblessePersistedState> ReadNoblesseAsync(string account, CancellationToken token)
        => Task.FromResult(Client110NoblessePersistedState.Empty);
    public Task<Client110NoblessePersistedState> MutateNoblesseAsync(string account, Func<Client110NoblessePersistedState, Client110NoblessePersistedState> mutate, CancellationToken token)
        => throw Unavailable("贵族");
    public Task<Client110ElvenmerePersistedState> ReadElvenmereAsync(string account, CancellationToken token)
        => Task.FromResult(Client110ElvenmerePersistedState.Empty);
    public Task<Client110ElvenmerePersistedState> MutateElvenmereAsync(string account, Func<Client110ElvenmerePersistedState, Client110ElvenmerePersistedState> mutate, CancellationToken token)
        => throw Unavailable("精灵之森");
    public Task<LocalAssetsSnapshot?> ReadAccountCharacterAssetsAsync(string account, ushort characterId, CancellationToken token)
        => Task.FromResult<LocalAssetsSnapshot?>(null);
    public Task<bool> DeliverSystemMailToAccountCharacterAsync(string account, ushort targetCharacterId, string deliveryKey, LocalSystemMailDraft draft, uint createdUnix, CancellationToken token)
        => throw Unavailable("精灵之森邮件");
    Task<Client110AccountFriendState> IClient110AccountFriendStore.ReadAsync(string account, CancellationToken token)
        => Task.FromResult(Client110AccountFriendState.Empty);
    public Task<(string Account, string AdventureName)?> FindByAdventureNameAsync(string adventureName, CancellationToken token)
        => Task.FromResult<(string Account, string AdventureName)?>(null);
    public Task<Client110AccountFriendState> MutateSingleAsync(string account, Func<Client110AccountFriendState, Client110AccountFriendState> mutate, CancellationToken token)
        => throw Unavailable("账号好友");
    public Task<(Client110AccountFriendState First, Client110AccountFriendState Second)> MutatePairAsync(string accountA, string accountB,
        Func<Client110AccountFriendState, Client110AccountFriendState, (Client110AccountFriendState, Client110AccountFriendState)> mutate, CancellationToken token)
        => throw Unavailable("账号好友");
    public Task<Client110MainMissionState?> ReadClient110MainMissionAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult<Client110MainMissionState?>(null);
    public Task<uint> ReadClient110MainMissionFameAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult(0u);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110MainMissionAsync(LocalAccountSnapshot account, LocalAssetsSnapshot before, Client110MainMissionPlan plan, CancellationToken token)
        => throw Unavailable("主线任务");
    public Task<(bool Eligible, Client110ReturnState? State)> ReadClient110ReturnAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult((false, (Client110ReturnState?)null));
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110ReturnAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, Client110ReturnPlan plan, CancellationToken token)
        => throw Unavailable("回归系统");

    public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountFlagUpgradeAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before, LocalClient110AccountFlagPlan plan, Client110AccountFlagCatalog catalog, CancellationToken token)
        => throw Unavailable("账号属性升级");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAccountStoryAsync(LocalAccountSnapshot account,
        LocalAssetsSnapshot before, LocalAccountStoryPlan plan, CancellationToken token)
        => throw Unavailable("账号故事");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAdventurePurchaseAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before, LocalAdventurePurchasePlan plan, LocalAdventurePurchaseRules rules, CancellationToken token)
        => throw Unavailable("冒险团购买");

    public ValueTask<IPreparedLocalAssetsWrite> PrepareMedalGemEquipAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before, LocalMedalGemEquipPlan plan, CancellationToken token)
        => throw Unavailable("勋章宝石");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareMidsummer2021Async(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before, LocalMidsummer2021Plan plan, CancellationToken token)
        => throw Unavailable("仲夏活动");
    public ValueTask<IPreparedLocalEntryWrite> PrepareRosterLayoutAsync(LocalAccountSnapshot expected,
        LocalRosterLayoutCommand request, CancellationToken token)
        => throw Unavailable("角色列表排布");
    public ValueTask<ImmutableArray<LocalSirocoQuestPhase>> ReadRecentSirocoPhasesAsync(LocalAccountSnapshot account, CancellationToken token)
        => ValueTask.FromResult(ImmutableArray<LocalSirocoQuestPhase>.Empty);

    void IClient110GuildPersistence.Initialize(Func<Client110GuildPersistenceSnapshot> import)
    {
        lock (guildGate)
        {
            string? existing = ReadAsync(GuildExtensionKey, CancellationToken.None).GetAwaiter().GetResult();
            if (existing is null)
            {
                guildSnapshot = import();
                WriteBatchAsync([new(GuildExtensionKey, System.Text.Encoding.UTF8.GetString(Client110GuildSnapshotDocument.Write(guildSnapshot)))], CancellationToken.None).GetAwaiter().GetResult();
            }
            else guildSnapshot = Client110GuildSnapshotDocument.Read(System.Text.Encoding.UTF8.GetBytes(existing));
        }
    }
    Client110GuildPersistenceSnapshot IClient110GuildPersistence.Read()
    {
        lock (guildGate) return guildSnapshot ?? new();
    }
    T IClient110GuildPersistence.Mutate<T>(Func<Client110GuildPersistenceSnapshot, T> mutator)
    {
        lock (guildGate)
        {
            var current = guildSnapshot is null
                ? new Client110GuildPersistenceSnapshot()
                : Client110GuildSnapshotDocument.Read(Client110GuildSnapshotDocument.Write(guildSnapshot));
            T result = mutator(current);
            guildSnapshot = current;
            WriteBatchAsync([new(GuildExtensionKey, System.Text.Encoding.UTF8.GetString(Client110GuildSnapshotDocument.Write(guildSnapshot)))], CancellationToken.None).GetAwaiter().GetResult();
            return result;
        }
    }
}
