using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>
/// 110CN 冒险图鉴（卡片 / 装备）。状态是账号级 JSON，和消耗的图鉴材料、分组奖励在
/// 同一个 gameplay 事务里落库：材料扣减、奖励发放、图鉴进度要么一起提交要么一起回滚。
/// </summary>
public partial class SqliteStateStore
{
    private const string AdventureCollectionPrefix = "client110-adv-collection:v1:account:";
    private Client110AdventureCollectionCatalog? _adventureCollectionCatalog;
    private Func<uint, LocalItemTemplate?>? _adventureCollectionItems;

    /// <summary>绑定 PVF 冒险图鉴目录；只读资源，启动时一次绑定。</summary>
    public void InitializeClient110AdventureCollection(Client110AdventureCollectionCatalog catalog,
        Func<uint, LocalItemTemplate?>? items = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _adventureCollectionCatalog = catalog;
        _adventureCollectionItems = items;
    }

    private static string AdventureCollectionKey(string account) => AdventureCollectionPrefix + account;

    public async Task<Client110AdventureCollectionState> ReadAdventureCollectionAsync(
        LocalAccountSnapshot expected, CancellationToken token)
    {
        SqliteConnection? db = null; SqliteTransaction? transaction = null;
        try
        {
            db = await OpenAssetsDatabase(token); transaction = db.BeginTransaction(deferred: true);
            var current = await ReadLocalSnapshot(db, transaction, token);
            if (current.OwnerGuid != expected.OwnerGuid || current.Epoch != expected.Epoch
                || current.Selected?.Id != expected.Selected?.Id)
                throw new LocalEntryLeaseException();
            var state = await ReadAdventureCollectionStateAsync(db, transaction, expected.Account, token);
            token.ThrowIfCancellationRequested(); transaction.Commit(); return state;
        }
        catch (SqliteException ex) { throw new LocalEntryPersistenceException("Client110AdventureCollectionRead", ex); }
        finally { try { transaction?.Dispose(); } finally { db?.Dispose(); } }
    }

    public async ValueTask<IPreparedCommandEffect> PrepareAdventureCollectionRegisterAsync(
        LocalAccountSnapshot expected, Client110AdventureCollectionRegisterCommand request, CancellationToken token)
    {
        var catalog = _adventureCollectionCatalog ?? throw new LocalAdventureCollectionRefusal(3, "Adventure collection catalog unavailable");
        var section = catalog.Section(request.CollectionType) ?? throw new LocalAdventureCollectionRefusal(3, "Unsupported adventure collection type");
        if (request.Slot < 0 || request.Slot > ushort.MaxValue)
            throw new LocalAdventureCollectionRefusal(3, "Invalid inventory slot");
        byte location = request.InventoryLocation switch
        {
            0 => 0,
            12 => 12,
            _ => throw new LocalAdventureCollectionRefusal(3, $"Unsupported collection inventory location {request.InventoryLocation}")
        };
        ushort slot = checked((ushort)request.Slot);

        // 只读取快照：真正的 owner/epoch/资产围栏在 gameplay 提交里重新做一次。
        LocalAccountSnapshot current; LocalAssetsSnapshot before; Client110AdventureCollectionState previous;
        {
            SqliteConnection? db = null; SqliteTransaction? transaction = null;
            try
            {
                db = await OpenAssetsDatabase(token); transaction = db.BeginTransaction(deferred: true);
                current = await ReadLocalSnapshot(db, transaction, token);
                Fence(current, expected);
                if (current.Phase != LocalEntryPhase.TownReady || current.Selected is null
                    || current.Selected.Id != expected.Selected?.Id)
                    throw new LocalEntryLeaseException();
                before = await ReadAssets(db, transaction, current, token);
                previous = await ReadAdventureCollectionStateAsync(db, transaction, current.Account, token);
                token.ThrowIfCancellationRequested(); transaction.Commit();
            }
            finally { try { transaction?.Dispose(); } finally { db?.Dispose(); } }
        }

        var item = before.Items.FirstOrDefault(row => row.Location == location && row.Slot == slot && row.Count > 0)
            ?? throw new LocalAdventureCollectionRefusal(0x72, "Target item not found in slot");
        uint canonicalId = section.CanonicalItemId(item.Template.TemplateId);
        if (!section.Accepts(canonicalId))
            throw new LocalAdventureCollectionRefusal(3, $"Item {item.Template.TemplateId} is not part of collection type {request.CollectionType}");

        var (existingItems, existingGroups) = previous.ForType(request.CollectionType);
        if (existingItems.Contains(canonicalId))
            throw new LocalAdventureCollectionRefusal(0xd6, $"Item {canonicalId} is already registered");

        var nextItems = existingItems.Add(canonicalId);
        var nextGroups = existingGroups;
        var newRewards = new List<Client110AdventureCollectionReward>();
        if (section.ItemToGroups.TryGetValue(canonicalId, out var affectedGroups))
        {
            foreach (uint groupId in affectedGroups)
            {
                if (nextGroups.Contains(groupId) || !section.Groups.TryGetValue(groupId, out var group)) continue;
                if (group.NeedItemIds.Count(id => nextItems.Contains(id)) >= group.NeedCount)
                {
                    nextGroups = nextGroups.Add(groupId);
                    newRewards.AddRange(group.ItemRewards);
                }
            }
        }

        var nextState = previous.WithType(request.CollectionType, nextItems, nextGroups);
        var now = DateTimeOffset.UtcNow;
        var consume = catalog.DeleteMaterialItem
            ? ImmutableArray.Create(new LocalAssetDebit(item.InstanceId, 1, item))
            : ImmutableArray<LocalAssetDebit>.Empty;
        var grants = ImmutableArray.CreateBuilder<LocalAssetGrant>();
        var rewardTemplates = new List<(LocalItemTemplate Template, uint Count)>();
        foreach (var reward in newRewards)
        {
            if (_adventureCollectionItems?.Invoke(reward.ItemId) is { } template)
            {
                grants.Add(LocalGiftBoxRules.Grant(template, reward.Count, now));
                rewardTemplates.Add((template, reward.Count));
            }
        }

        bool touchedOrdinaryBag = false, touchedAccountCargo = false, sentRewardsByMail = false;
        IPreparedLocalAssetsWrite prepared;
        try
        {
            if (!consume.IsEmpty || grants.Count > 0)
            {
                var proposed = LocalAssetMutations.PlanChange(current, before, consume, grants.ToImmutable(), new());
                prepared = await PrepareGameplayChangeCore(current, before, current.Selected!, proposed, null, token,
                    extraWrite: (db, transaction, ct) => SaveAdventureCollectionStateAsync(db, transaction, current.Account, nextState, ct));
                touchedOrdinaryBag = location == 0 || grants.Count > 0;
                touchedAccountCargo = location == 12;
            }
            else
            {
                // 不消耗材料也没有新奖励：只写图鉴进度，但仍走 gameplay 提交以复用同一个事务与围栏。
                prepared = await PrepareGameplayChangeCore(current, before, current.Selected!, before, null, token,
                    extraWrite: (db, transaction, ct) => SaveAdventureCollectionStateAsync(db, transaction, current.Account, nextState, ct));
            }
        }
        catch (InvalidDataException) when (grants.Count > 0)
        {
            // 背包放不下：消耗源材料、把分组奖励改为系统邮件，仍在同一事务里提交图鉴进度。
            var consumedOnly = consume.IsEmpty ? before : LocalAssetMutations.PlanChange(current, before, consume, [], new());
            var target = current.Selected!;
            var mailbox = target.Gameplay.Mailbox;
            int index = 0;
            foreach (var (template, count) in rewardTemplates)
            {
                string mailKey = $"adv-collection-reward:{current.Account}:{request.CollectionType}:{canonicalId}:{index++}";
                var draft = new LocalSystemMailDraft("冒险图鉴", "冒险图鉴收集奖励",
                    "背包已满，冒险图鉴收集奖励已通过邮件发放。", 0,
                    [LocalGiftBoxRules.Grant(template, count, now)]);
                mailbox = LocalMailboxRules.Deliver(target.Id, mailbox, mailKey, draft, checked((uint)now.ToUnixTimeSeconds())).Next;
            }
            var mailed = target with { Gameplay = target.Gameplay with { Mailbox = mailbox } };
            prepared = await PrepareGameplayChangeCore(current, before, mailed, consumedOnly, null, token,
                extraWrite: (db, transaction, ct) => SaveAdventureCollectionStateAsync(db, transaction, current.Account, nextState, ct));
            touchedOrdinaryBag = location == 0 && !consume.IsEmpty;
            touchedAccountCargo = location == 12 && !consume.IsEmpty;
            sentRewardsByMail = true;
        }

        var outcome = new Client110AdventureCollectionOutcome(0, nextState, request.CollectionType, canonicalId,
            prepared.ProposedAccount, before, prepared.ProposedAssets, touchedOrdinaryBag, touchedAccountCargo, sentRewardsByMail);
        return new PreparedCollectionEffect(prepared, new CommandEffect("Client110AdventureCollection", outcome),
            new CommandEffect("Client110AdventureCollection",
                new Client110AdventureCollectionOutcome(3, previous, request.CollectionType, 0,
                    Reason: "冒险图鉴提交失败，物品与进度均未保存")));
    }

    private async Task<Client110AdventureCollectionState> ReadAdventureCollectionStateAsync(
        SqliteConnection db, SqliteTransaction transaction, string account, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM foundation_state WHERE key=$key";
        command.Parameters.AddWithValue("$key", AdventureCollectionKey(account));
        if (await command.ExecuteScalarAsync(token) is not string json) return Client110AdventureCollectionState.Empty;
        return JsonSerializer.Deserialize<Client110AdventureCollectionState>(json) ?? Client110AdventureCollectionState.Empty;
    }

    private static async Task SaveAdventureCollectionStateAsync(SqliteConnection db, SqliteTransaction transaction,
        string account, Client110AdventureCollectionState state, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO foundation_state(key,value) VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
        command.Parameters.AddWithValue("$key", AdventureCollectionKey(account));
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(state));
        if (await command.ExecuteNonQueryAsync(token) != 1) throw new LocalEntryLeaseException();
    }

    private sealed class PreparedCollectionEffect(IPreparedLocalAssetsWrite write, CommandEffect success, CommandEffect rolledBack)
        : IPreparedCommandEffect
    {
        public CommandEffect Success { get; } = success;
        public CommandEffect? Commit()
        {
            try { write.Commit(); return null; }
            catch (LocalEntryPersistenceException) { write.Dispose(); return rolledBack; }
        }
        public void Dispose() => write.Dispose();
    }
}
