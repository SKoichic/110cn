using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public partial class SqliteStateStore : ILocalAdventureStore
{
    private LocalAdventureEconomyCatalog? _adventureEconomy;

    /// <summary>冒险团经济目录来自 PVF，不是玩家存档；绑定后随每次账号快照投影。</summary>
    public void BindAdventureEconomy(LocalAdventureEconomyCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var prior=Interlocked.CompareExchange(ref _adventureEconomy,catalog,null);
        if(prior is not null&&!ReferenceEquals(prior,catalog))
            throw new InvalidOperationException("Adventure economy catalog is already bound");
    }

    public async Task<bool> AdventureNameAvailableAsync(LocalAccountSnapshot account,string name,CancellationToken token)
    {
        if(!LocalAdventureRules.ValidName(name))return false;
        using var db=await OpenLocal(token);
        using var transaction=db.BeginTransaction(deferred:true);
        var actual=await ReadLocalSnapshot(db,transaction,token);
        Fence(actual,account);
        using var command=db.CreateCommand();
        command.Transaction=transaction;
        command.CommandText="SELECT account FROM local_account_adventure WHERE name_key=$key";
        command.Parameters.AddWithValue("$key",LocalEntryRules.NameKey(name));
        var owner=await command.ExecuteScalarAsync(token) as string;
        token.ThrowIfCancellationRequested();
        transaction.Commit();
        return owner is null || owner==LocalAccountSnapshot.LocalAccount;
    }

    public async ValueTask<IPreparedLocalEntryWrite> PrepareChallengeSelectionAsync(LocalAccountSnapshot account,ushort category,
        LocalAdventureDirectory directory,CancellationToken token)
    {
        SqliteConnection? db=null;SqliteTransaction? transaction=null;
        try
        {
            db=await OpenLocal(token);transaction=db.BeginTransaction();
            var actual=await ReadLocalSnapshot(db,transaction,token);
            Fence(actual,account);
            if(actual.Phase!=LocalEntryPhase.TownReady||actual.Selected==null||actual.Adventure.Name==null||
                !directory.UnlockedCategories(actual.Adventure.Level,actual.MaxLevelCharacterCount).Contains(category))
                throw new LocalEntryLeaseException();
            var next=actual.Adventure with {SelectedChallengeCategory=category};
            await SaveAdventureAsync(db,transaction,next,token);
            token.ThrowIfCancellationRequested();
            return new LocalWrite(db,transaction,account with {Adventure=next});
        }
        catch(Exception ex)
        {
            try{transaction?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException sqlite && sqlite.SqliteErrorCode==19)throw new LocalEntryNameTakenException();
            if(ex is SqliteException)throw new LocalEntryPersistenceException("Prepare",ex);
            throw;
        }
    }

    public async ValueTask<IPreparedLocalEntryWrite> PrepareAdventureAsync(LocalAccountSnapshot account,LocalAdventureState next,
        LocalAdventureCandidate? candidate,LocalAdventureDirectory directory,CancellationToken token,ushort? removeProfession=null)
    {
        SqliteConnection? db=null;SqliteTransaction? transaction=null;
        try
        {
            db=await OpenLocal(token);transaction=db.BeginTransaction();
            var actual=LocalRosterLayoutRules.Align(await ReadLocalSnapshot(db,transaction,token),account.Characters);
            Fence(actual,account);
            if(!actual.Adventure.SameEconomy(next))throw new InvalidDataException("Adventure registration cannot change the wallet");
            if(removeProfession is {} removed)
            {
                if(actual.Phase!=LocalEntryPhase.TownReady||actual.Selected==null||actual.Adventure.Name==null||candidate!=null||
                    !directory.Groups.ContainsKey(removed)||!actual.Adventure.Representatives.ContainsKey(removed)||
                    !(actual.Adventure with {Representatives=actual.Adventure.Representatives.Remove(removed)}).Same(next))
                    throw new InvalidDataException("Invalid adventure representative removal");
            }
            else if(candidate is null)
            {
                if(actual.Adventure.Name!=null||!LocalAdventureRules.ValidName(next.Name)||next.CreatedDate==0||
                    !(actual.Adventure with {Name=next.Name,CreatedDate=next.CreatedDate}).Same(next))
                    throw new InvalidDataException("Invalid initial adventure name transition");
            }
            else
            {
                var member=actual.Characters.SingleOrDefault(c=>c.Id==candidate.Character);
                if(actual.Phase!=LocalEntryPhase.TownReady||actual.Selected==null)
                    throw new LocalEntryLeaseException();
                if(member==null||directory.Profession(member) is not {} key||directory.Candidate(member,candidate.Token)!=candidate||
                    !(actual.Adventure with {Representatives=actual.Adventure.Representatives.SetItem(key,member.Id)}).Same(next))
                    throw new LocalAdventureCandidateChangedException();
            }
            await SaveAdventureAsync(db,transaction,next,token);
            token.ThrowIfCancellationRequested();
            return new LocalWrite(db,transaction,account with {Adventure=next});
        }
        catch(Exception ex)
        {
            try{transaction?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException sqlite && sqlite.SqliteErrorCode==19)throw new LocalEntryNameTakenException();
            if(ex is SqliteException)throw new LocalEntryPersistenceException("Prepare",ex);
            throw;
        }
    }

    public async ValueTask<IPreparedLocalEntryWrite> PrepareAradDailyAsync(LocalAccountSnapshot account,LocalAradDailyCommand command,
        LocalAradDailyPlan plan,CancellationToken token)
    {
        // 与 MySQL 同口径：用同一份命令重算计划，只落库冒险团状态（阿拉德每日不动物品）。
        SqliteConnection? db=null;SqliteTransaction? transaction=null;
        try
        {
            db=await OpenLocal(token);transaction=db.BeginTransaction();
            var actual=await ReadLocalSnapshot(db,transaction,token);
            Fence(actual,account);
            if(actual.Selected?.Revision!=account.Selected?.Revision||LocalAradDailyRules.Plan(actual,command) is not {} confirmed
                ||!confirmed.State.Same(plan.State)||confirmed.Award!=plan.Award)
                throw new LocalEntryLeaseException();
            await SaveAdventureAsync(db,transaction,confirmed.State,token);
            token.ThrowIfCancellationRequested();
            return new LocalWrite(db,transaction,account with {Adventure=confirmed.State});
        }
        catch(Exception ex)
        {
            try{transaction?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException sqlite)throw new LocalEntryPersistenceException("Prepare",sqlite);
            throw;
        }
    }

    private static async Task<LocalAdventureState> ReadSavedAdventureAsync(SqliteConnection db,SqliteTransaction transaction,CancellationToken token)
    {
        using var exists=db.CreateCommand();
        exists.Transaction=transaction;
        exists.CommandText="SELECT 1 FROM sqlite_schema WHERE type='table' AND name='local_account_adventure'";
        if(await exists.ExecuteScalarAsync(token) is null)return LocalAdventureState.Empty;
        using var command=db.CreateCommand();
        command.Transaction=transaction;
        command.CommandText="SELECT state_json FROM local_account_adventure WHERE account='local'";
        if(await command.ExecuteScalarAsync(token) is not string json)return LocalAdventureState.Empty;
        if(json.Length is <2 or >65536)throw new InvalidDataException("Invalid saved adventure account size");
        var state=JsonSerializer.Deserialize<LocalAdventureState>(json)??throw new InvalidDataException("Missing adventure state");
        if(state.Arad==null || state.Arad.Claim is {} claim&&(claim.Day<=0||claim.Day>DateOnly.MaxValue.DayNumber||claim.Owner==Guid.Empty||
            claim.Epoch<=0||claim.Character==0||claim.Position<0||claim.Award==0) ||
            (state.Name==null)!=(state.CreatedDate==0) || state.Name!=null&&!LocalAdventureRules.ValidName(state.Name) ||
            state.Representatives==null||state.Representatives.Count>100||state.Representatives.Values.Any(id=>id==0))
            throw new InvalidDataException("Invalid saved adventure account");
        LocalAccountStoryRules.Validate(state);
        LocalStormWrathWeeklyRules.Validate(state.StormWrathWeek);
        return state;
    }

    private static async Task SaveAdventureAsync(SqliteConnection db,SqliteTransaction transaction,LocalAdventureState state,CancellationToken token)
    {
        string json=JsonSerializer.Serialize(state);
        if(json.Length is <2 or >65536)throw new InvalidDataException("Adventure account exceeds its saved state budget");
        using var command=db.CreateCommand();
        command.Transaction=transaction;
        command.CommandText="""
            INSERT INTO local_account_adventure(account,name_key,state_json) VALUES('local',$key,$state)
            ON CONFLICT(account) DO UPDATE SET name_key=excluded.name_key,state_json=excluded.state_json;
            """;
        command.Parameters.AddWithValue("$key",state.Name==null?DBNull.Value:LocalEntryRules.NameKey(state.Name));
        command.Parameters.AddWithValue("$state",json);
        if(await command.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
    }
}
