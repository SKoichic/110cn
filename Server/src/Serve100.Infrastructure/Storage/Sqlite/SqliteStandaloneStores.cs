using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>Host contracts that the historical SQLite store does not yet own. Reads stay empty so
/// standalone login can reach town; writes refuse instead of dropping player progress.</summary>
public sealed class SqliteStandaloneStores(SqliteStateStore store) :
    ILocalGmOfflineGrantStore, ILocalPartyDungeonStore, ILocalEvildomWarStore, ILocalEvildomChallengeStore,
    ILocalExileStore, ILocalBlackPurgatoryStore, ILocalSocialTransferStore, ILocalClient110FriendDirectory,
    ILocalAuctionStore, ILocalGuildPanelStore, ILocalGuildFoundingStore, ILocalGuildLifecycleStore,
    ILocalGuildCargoStore, ILocalGuildServicesStore, ILocalGuildGrowthStore, ILocalGuildDungeonStore,
    ILocalGuildPartyDungeonStore, ILocalRaidRewardStore, ILocalRaidBiddingStore, ILocalRaidSharedAdmissionStore,
    IClient110AchievementStore, IClient110AdventureCollectionStore, IClient110MonsterCollectionStore,
    IClient110ItemDictionaryBookmarkStore, IClient110SkinStorageStore, ILocalAradGabrielStore,
    IClient110CardLotteryStore, IClient110AttendanceEventsStore, IClient110GrowthSupportStore,
    IClient110NightmareCloisterStore, IClient110ChnWeeklyMissionStore, IClient110DungeonAndLifeStore,
    IClient110AdvancedDungeonStore, IClient110AccountFriendStore, IClient110MainMissionStore,
    IClient110ReturnStore, IClient110GuildPersistence
{
    private const string GuildExtensionKey = "client110:guild:extension:v1";
    private readonly object guildGate = new();
    private Client110GuildPersistenceSnapshot? guildSnapshot;

    private static InvalidDataException Unavailable(string feature)
        => new($"SQLite standalone storage does not yet persist {feature}");

    public Task<LocalGmOfflineGrantResult> GrantWalletAsync(LocalGmWalletGrantCommand command, CancellationToken token)
        => Task.FromResult(new LocalGmOfflineGrantResult(LocalGmOfflineGrantStatus.Rejected, Reason: "SQLite standalone GM offline grants are unavailable"));
    public Task<LocalGmOfflineGrantResult> GrantMailAsync(LocalGmMailGrantCommand command, LocalItemTemplate? template, CancellationToken token)
        => Task.FromResult(new LocalGmOfflineGrantResult(LocalGmOfflineGrantStatus.Rejected, Reason: "SQLite standalone GM offline mail is unavailable"));

    public ValueTask<IPreparedLocalPartyDungeonWrite> PreparePartyDungeonAsync(ImmutableArray<LocalPartyDungeonMemberCommit> members, CancellationToken token)
        => throw Unavailable("party dungeon commits");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareAdmissionAsync(ImmutableArray<LocalEvildomWarAdmissionMember> members, CancellationToken token)
        => throw Unavailable("evildom war admission");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareEntryAsync(ImmutableArray<LocalEvildomChallengeEntryMember> members, CancellationToken token)
        => throw Unavailable("evildom challenge entry");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareCombatAsync(ImmutableArray<LocalEvildomChallengeCombatMember> members, CancellationToken token)
        => throw Unavailable("evildom challenge combat");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareLifeAsync(LocalEvildomChallengeLifeMember member, CancellationToken token)
        => throw Unavailable("evildom challenge life");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareReturnAsync(ImmutableArray<LocalEvildomChallengeLifeMember> members, CancellationToken token)
        => throw Unavailable("evildom challenge return");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareExileAsync(LocalExileWritePlan plan, CancellationToken token)
        => throw Unavailable("exile writes");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareBlackPurgatoryAsync(ImmutableArray<LocalBlackPurgatoryMemberCommit> members, CancellationToken token)
        => throw Unavailable("black purgatory writes");
    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareGuildPartyDungeonAsync(LocalGuildPartyDungeonWritePlan plan, CancellationToken token)
        => throw Unavailable("guild party dungeon writes");

    public Task<LocalSocialCharacter?> FindSocialCharacterAsync(string name, CancellationToken token)
        => Task.FromResult<LocalSocialCharacter?>(null);
    public async Task<LocalSocialParticipant> ReadSocialParticipantAsync(LocalAccountSnapshot expected, CancellationToken token)
    {
        var account = await store.ReadLocalEntryAsync(expected.OwnerGuid, expected.Epoch, token);
        var assets = await store.ReadAssetsAsync(account, token);
        return new(account, assets);
    }
    public ValueTask<IPreparedLocalSocialTransferWrite> PrepareSocialTransferAsync(LocalSocialTransferPlan plan, CancellationToken token)
        => throw Unavailable("cross-account social transfers");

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
    public Task<LocalSocialCharacter?> FindAuctionSellerAsync(ushort characterId, CancellationToken token)
        => Task.FromResult<LocalSocialCharacter?>(null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAuctionAsync(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalAuctionPlan plan, ILocalAuctionPolicy policy, CancellationToken token)
        => throw Unavailable("auction listings");
    public ValueTask<IPreparedLocalAuctionExpiryWrite> PrepareAuctionExpiryAsync(LocalSocialParticipant owner, ushort characterId,
        long listingId, ILocalAuctionPolicy policy, long now, CancellationToken token)
        => throw Unavailable("auction expiry");

    public ValueTask<LocalGuildSnapshot?> ReadGuildAsync(LocalAccountSnapshot expected, CancellationToken token)
        => ValueTask.FromResult<LocalGuildSnapshot?>(null);
    public ValueTask<bool> GuildNameAvailableAsync(LocalAccountSnapshot expected, string name, CancellationToken token)
        => ValueTask.FromResult(true);
    public ValueTask<IPreparedLocalGuildWrite> PrepareGuildCreateAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
        string name, LocalGuildDefinition definition, CancellationToken token)
        => throw Unavailable("guild creation");
    public ValueTask<LocalGuildApplicationView> ReadApplicationsAsync(LocalAccountSnapshot account, ushort opcode, CancellationToken token)
        => ValueTask.FromResult(new LocalGuildApplicationView());
    public ValueTask<IPreparedGuildApplication> PrepareApplicationAsync(LocalAccountSnapshot account, LocalGuildApplicationCommand command,
        CancellationToken token, LocalAssetsSnapshot? expectedAssets = null)
        => throw Unavailable("guild applications");
    public ValueTask<LocalGuildDirectoryPage> ReadGuildDirectoryAsync(LocalAccountSnapshot expected, LocalGuildSearch? search, CancellationToken token)
        => ValueTask.FromResult(new LocalGuildDirectoryPage(0, 0, [], []));
    public ValueTask<LocalGuildDirectoryDetail?> FindGuildDetailAsync(LocalAccountSnapshot expected, string name, CancellationToken token)
        => ValueTask.FromResult<LocalGuildDirectoryDetail?>(null);
    public ValueTask<IPreparedLocalGuildFoundingWrite> PrepareGuildFoundingAsync(LocalGuildFoundingPlan plan, CancellationToken token)
        => throw Unavailable("guild founding");
    public ValueTask<IPreparedLocalGuildLifecycleWrite> PrepareGuildLifecycleAsync(LocalGuildLifecyclePlan plan, CancellationToken token)
        => throw Unavailable("guild lifecycle");
    public ValueTask<LocalGuildCargoSnapshot> ReadGuildCargoAsync(LocalAccountSnapshot expected, CancellationToken token)
        => throw Unavailable("guild cargo");
    public ValueTask<IPreparedLocalGuildCargoWrite> PrepareGuildCargoAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
        LocalGuildCargoSnapshot cargo, LocalGuildCargoPlan plan, ILocalGuildCargoPolicy policy, CancellationToken token)
        => throw Unavailable("guild cargo writes");
    public ValueTask<IPreparedLocalGuildServicesWrite> PrepareGuildServicesAsync(LocalAccountSnapshot expected, LocalGuildServicesPlan plan, CancellationToken token)
        => throw Unavailable("guild services");
    public ValueTask<LocalGuildGrowthSnapshot> ReadGuildGrowthAsync(LocalAccountSnapshot expected, CancellationToken token)
        => throw Unavailable("guild growth");
    public ValueTask<IPreparedLocalGuildGrowthWrite> PrepareGuildGrowthAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
        LocalGuildGrowthSnapshot snapshot, LocalGuildGrowthCommand command, LocalGuildGrowthDefinition definition, CancellationToken token)
        => throw Unavailable("guild growth writes");
    public ValueTask<LocalGuildDungeonSnapshot> ReadGuildDungeonAsync(LocalAccountSnapshot expected, CancellationToken token)
        => throw Unavailable("guild dungeon state");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonEntryAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
        LocalCharacter nextCharacter, LocalAssetsSnapshot next, LocalGuildDungeonEntryPlan plan, CancellationToken token)
        => throw Unavailable("guild dungeon entry");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareGuildDungeonClearAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before,
        LocalCharacter nextCharacter, LocalAssetsSnapshot next, LocalGuildDungeonClearPlan plan, CancellationToken token)
        => throw Unavailable("guild dungeon clear");

    public ValueTask<IPreparedLocalRaidRewardCompletion> PrepareSharedRaidCompletionAsync(LocalRaidRewardCompletionRequest request, CancellationToken token)
        => throw Unavailable("raid completion");
    public Task<LocalRaidRewardCompletion?> ReadSharedRaidCompletionAsync(Guid raidId, byte stageIndex, CancellationToken token)
        => Task.FromResult<LocalRaidRewardCompletion?>(null);
    public Task<ImmutableArray<LocalRaidRewardEntitlement>> ReadSharedRaidRewardsAsync(LocalAccountSnapshot expected, CancellationToken token)
        => Task.FromResult(ImmutableArray<LocalRaidRewardEntitlement>.Empty);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareSharedRaidRewardClaimAsync(LocalRaidRewardClaim claim, CancellationToken token)
        => throw Unavailable("raid reward claims");
    public ValueTask<IPreparedLocalRaidAttemptClose> PrepareSharedRaidFailureAsync(LocalRaidSharedRuntime runtime, CancellationToken token)
        => throw Unavailable("raid failure close");
    public Task<string?> ReadSharedRaidFailureAsync(LocalRaidSharedRuntime runtime, CancellationToken token)
        => Task.FromResult<string?>(null);
    public ValueTask<IPreparedLocalRaidBiddingWrite> PrepareRaidBiddingCreationAsync(LocalRaidBiddingCreation creation, CancellationToken token)
        => throw Unavailable("raid bidding");
    public Task<LocalRaidBiddingAuction?> ReadRaidBiddingAsync(Guid raidId, CancellationToken token)
        => Task.FromResult<LocalRaidBiddingAuction?>(null);
    public Task<ImmutableArray<LocalRaidBiddingAuction>> ReadActiveRaidBiddingsPageAsync(Guid? afterRaidId, CancellationToken token)
        => Task.FromResult(ImmutableArray<LocalRaidBiddingAuction>.Empty);
    public ValueTask<IPreparedLocalRaidBiddingBidWrite> PrepareRaidBiddingBidAsync(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalRaidBiddingAuction expected, LocalRaidBiddingIntent intent, CancellationToken token)
        => throw Unavailable("raid bids");
    public ValueTask<IPreparedLocalRaidBiddingWrite> PrepareRaidBiddingAdvanceAsync(LocalRaidBiddingAuction expected, CancellationToken token)
        => throw Unavailable("raid bidding advance");
    public Task<bool> HasPendingRaidBiddingCreditAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult(false);
    public Task<ImmutableArray<LocalRaidBiddingCredit>> ReadRaidBiddingCreditsPageAsync(LocalAccountSnapshot expected, string? afterKey, CancellationToken token)
        => Task.FromResult(ImmutableArray<LocalRaidBiddingCredit>.Empty);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareRaidBiddingCreditClaimAsync(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalRaidBiddingCredit credit, CancellationToken token)
        => throw Unavailable("raid bidding credits");
    public ValueTask<IPreparedLocalRaidSharedAdmissionWrite> PrepareSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request, CancellationToken token)
        => throw Unavailable("shared raid admission");
    public Task<LocalRaidSharedAdmissionReceipt?> ReadSharedRaidAdmissionAsync(LocalRaidSharedAdmissionRequest request, CancellationToken token)
        => Task.FromResult<LocalRaidSharedAdmissionReceipt?>(null);

    public Task<Client110AchievementProjection> ReadClient110AchievementsAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult(new Client110AchievementProjection(0, [], []));
    public ValueTask<IPreparedCommandEffect> PrepareClient110AchievementProjectionAsync(LocalAccountSnapshot account, Client110AchievementProjectCommand request, CancellationToken token)
        => throw Unavailable("110CN achievements");
    public Task<Client110AdventureCollectionState> ReadAdventureCollectionAsync(LocalAccountSnapshot expected, CancellationToken token)
        => Task.FromResult(Client110AdventureCollectionState.Empty);
    public ValueTask<IPreparedCommandEffect> PrepareAdventureCollectionRegisterAsync(LocalAccountSnapshot expected, Client110AdventureCollectionRegisterCommand request, CancellationToken token)
        => throw Unavailable("adventure collection");
    public Task<Client110MonsterCollectionState> ReadMonsterCollectionAsync(LocalAccountSnapshot expected, CancellationToken token)
        => Task.FromResult(Client110MonsterCollectionState.Empty);
    public ValueTask<IPreparedCommandEffect> PrepareMonsterCollectionConvertAsync(LocalAccountSnapshot expected, Client110MonsterCollectionConvertCommand request, CancellationToken token)
        => throw Unavailable("monster collection");
    public ValueTask<IPreparedCommandEffect> PrepareMonsterCollectionUpgradeAsync(LocalAccountSnapshot expected, Client110MonsterCollectionUpgradeCommand request, CancellationToken token)
        => throw Unavailable("monster collection");
    public ValueTask<IPreparedCommandEffect> PrepareMonsterCollectionGroupRewardAsync(LocalAccountSnapshot expected, Client110MonsterCollectionGroupRewardCommand request, CancellationToken token)
        => throw Unavailable("monster collection");
    public ValueTask<IPreparedCommandEffect> PrepareMonsterPieceUseItemAsync(LocalAccountSnapshot expected, Client110MonsterPieceUseItemCommand request, CancellationToken token)
        => throw Unavailable("monster pieces");
    public ValueTask<IPreparedCommandEffect> PrepareMonsterPieceGrantAsync(LocalAccountSnapshot expected, Client110MonsterPieceGrantCommand request, CancellationToken token)
        => throw Unavailable("monster pieces");
    public Task<Client110ItemDictionaryBookmarkState> ReadItemDictionaryBookmarksAsync(LocalAccountSnapshot expected, CancellationToken token)
        => Task.FromResult(Client110ItemDictionaryBookmarkState.Empty);
    public Task<Client110ItemDictionaryBookmarkState> UpdateItemDictionaryBookmarksAsync(LocalAccountSnapshot expected, byte operation, short category, uint itemId, CancellationToken token)
        => throw Unavailable("item dictionary bookmarks");
    public Task<Client110SkinStorageSnapshot> ReadSkinStorageAsync(LocalAccountSnapshot expected, CancellationToken token)
        => Task.FromResult(Client110SkinStorageSnapshot.Empty(expected.Selected?.Id ?? 0));
    public ValueTask<IPreparedCommandEffect> PrepareVoucherUseAsync(LocalAccountSnapshot expected, Client110SkinVoucherUseCommand command, LocalChannelTownScene? townScene, CancellationToken token)
        => throw Unavailable("skin storage");
    public ValueTask<IPreparedCommandEffect> PrepareSelectAsync(LocalAccountSnapshot expected, Client110SkinSelectCommand command, CancellationToken token)
        => throw Unavailable("skin storage");
    public ValueTask<IPreparedCommandEffect> PrepareMakeWeaponSkinAsync(LocalAccountSnapshot expected, Client110MakeWeaponSkinCommand command, CancellationToken token)
        => throw Unavailable("skin storage");
    public ValueTask<IPreparedCommandEffect> PrepareEmoticonShortcutSaveAsync(LocalAccountSnapshot expected, Client110EmoticonShortcutSaveCommand command, CancellationToken token)
        => throw Unavailable("skin storage");
    public ValueTask<IPreparedCommandEffect> PrepareChangeEmotionAsync(LocalAccountSnapshot expected, Client110ChangeEmotionCommand command, CancellationToken token)
        => throw Unavailable("skin storage");
    public Task<(LocalAradGabrielState State, DateTimeOffset Now)> ReadAradGabrielAsync(LocalAccountSnapshot expected, CancellationToken token)
        => Task.FromResult((new LocalAradGabrielState(), DateTimeOffset.UtcNow));
    public ValueTask<IPreparedCommandEffect> PrepareAradGabrielTriggerAsync(LocalAccountSnapshot expected, bool forceOpen, CancellationToken token)
        => throw Unavailable("Arad Gabriel");
    public ValueTask<IPreparedCommandEffect> PrepareAradGabrielBuyAsync(LocalAccountSnapshot expected, uint itemId, CancellationToken token)
        => throw Unavailable("Arad Gabriel");
    public ValueTask<IPreparedCommandEffect> PrepareAradGabrielCloseAsync(LocalAccountSnapshot expected, CancellationToken token)
        => throw Unavailable("Arad Gabriel");
    public Task<Client110CardLotteryState?> ReadClient110CardLotteryAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult<Client110CardLotteryState?>(null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110CardLotteryAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, Client110CardLotteryPlan plan, CancellationToken token)
        => throw Unavailable("card lottery");
    public Task<Client110AttendanceEventsState?> ReadClient110AttendanceEventsAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult<Client110AttendanceEventsState?>(null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110AttendanceEventsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, Client110AttendanceEventsPlan plan, CancellationToken token)
        => throw Unavailable("attendance events");
    public Task<Client110GrowthSupportState?> ReadClient110GrowthSupportAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult<Client110GrowthSupportState?>(null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110GrowthSupportAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot? before, Client110GrowthSupportPlan plan, CancellationToken token)
        => throw Unavailable("growth support");
    public Task<Client110NightmareCloisterState?> ReadClient110NightmareCloisterAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult<Client110NightmareCloisterState?>(null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110NightmareCloisterAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot? before, Client110NightmareCloisterPlan plan, CancellationToken token)
        => throw Unavailable("nightmare cloister");
    public Task<Client110ChnWeeklyMissionState?> ReadClient110ChnWeeklyMissionAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult<Client110ChnWeeklyMissionState?>(null);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110ChnWeeklyMissionAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot? before, Client110ChnWeeklyMissionPlan plan, CancellationToken token)
        => throw Unavailable("weekly missions");
    Task<Client110DungeonAndLifeState> IClient110DungeonAndLifeStore.ReadAsync(string account, CancellationToken token)
        => Task.FromResult(Client110DungeonAndLifeState.Empty);
    public Task<Client110DungeonAndLifeState> MutateAsync(string account, Func<Client110DungeonAndLifeState, Client110DungeonAndLifeState> mutate, CancellationToken token)
        => throw Unavailable("dungeon and life");
    public Task<Client110AdvancedDungeonWeeklyState> ReadWeeklyAsync(string account, CancellationToken token)
        => Task.FromResult(Client110AdvancedDungeonWeeklyState.Empty);
    public Task<Client110AdvancedDungeonWeeklyState> MutateWeeklyAsync(string account, Func<Client110AdvancedDungeonWeeklyState, Client110AdvancedDungeonWeeklyState> mutate, CancellationToken token)
        => throw Unavailable("advanced dungeon weekly state");
    public Task<Client110NoblessePersistedState> ReadNoblesseAsync(string account, CancellationToken token)
        => Task.FromResult(Client110NoblessePersistedState.Empty);
    public Task<Client110NoblessePersistedState> MutateNoblesseAsync(string account, Func<Client110NoblessePersistedState, Client110NoblessePersistedState> mutate, CancellationToken token)
        => throw Unavailable("noblesse state");
    public Task<Client110ElvenmerePersistedState> ReadElvenmereAsync(string account, CancellationToken token)
        => Task.FromResult(Client110ElvenmerePersistedState.Empty);
    public Task<Client110ElvenmerePersistedState> MutateElvenmereAsync(string account, Func<Client110ElvenmerePersistedState, Client110ElvenmerePersistedState> mutate, CancellationToken token)
        => throw Unavailable("elvenmere state");
    public Task<LocalAssetsSnapshot?> ReadAccountCharacterAssetsAsync(string account, ushort characterId, CancellationToken token)
        => Task.FromResult<LocalAssetsSnapshot?>(null);
    public Task<bool> DeliverSystemMailToAccountCharacterAsync(string account, ushort targetCharacterId, string deliveryKey, LocalSystemMailDraft draft, uint createdUnix, CancellationToken token)
        => throw Unavailable("elvenmere mail");
    Task<Client110AccountFriendState> IClient110AccountFriendStore.ReadAsync(string account, CancellationToken token)
        => Task.FromResult(Client110AccountFriendState.Empty);
    public Task<(string Account, string AdventureName)?> FindByAdventureNameAsync(string adventureName, CancellationToken token)
        => Task.FromResult<(string Account, string AdventureName)?>(null);
    public Task<Client110AccountFriendState> MutateSingleAsync(string account, Func<Client110AccountFriendState, Client110AccountFriendState> mutate, CancellationToken token)
        => throw Unavailable("account friends");
    public Task<(Client110AccountFriendState First, Client110AccountFriendState Second)> MutatePairAsync(string accountA, string accountB,
        Func<Client110AccountFriendState, Client110AccountFriendState, (Client110AccountFriendState, Client110AccountFriendState)> mutate, CancellationToken token)
        => throw Unavailable("account friends");
    public Task<Client110MainMissionState?> ReadClient110MainMissionAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult<Client110MainMissionState?>(null);
    public Task<uint> ReadClient110MainMissionFameAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult(0u);
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110MainMissionAsync(LocalAccountSnapshot account, LocalAssetsSnapshot before, Client110MainMissionPlan plan, CancellationToken token)
        => throw Unavailable("main missions");
    public Task<(bool Eligible, Client110ReturnState? State)> ReadClient110ReturnAsync(LocalAccountSnapshot account, CancellationToken token)
        => Task.FromResult((false, (Client110ReturnState?)null));
    public ValueTask<IPreparedLocalAssetsWrite> PrepareClient110ReturnAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, Client110ReturnPlan plan, CancellationToken token)
        => throw Unavailable("return system");

    void IClient110GuildPersistence.Initialize(Func<Client110GuildPersistenceSnapshot> import)
    {
        lock (guildGate)
        {
            string? existing = store.ReadAsync(GuildExtensionKey, CancellationToken.None).GetAwaiter().GetResult();
            if (existing is null)
            {
                guildSnapshot = import();
                store.WriteBatchAsync([new(GuildExtensionKey, System.Text.Encoding.UTF8.GetString(Client110GuildSnapshotDocument.Write(guildSnapshot)))], CancellationToken.None).GetAwaiter().GetResult();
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
            store.WriteBatchAsync([new(GuildExtensionKey, System.Text.Encoding.UTF8.GetString(Client110GuildSnapshotDocument.Write(guildSnapshot)))], CancellationToken.None).GetAwaiter().GetResult();
            return result;
        }
    }
}
