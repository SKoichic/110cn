using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>
/// 角色列表排序（含展示位）。顺序存在每个角色 gameplay 的 <c>RosterPosition</c> 里，
/// 与 MySQL 同口径：只更新真正变序的角色行，并在同一事务里做 owner/epoch/版本围栏。
/// </summary>
public partial class SqliteStateStore
{
    public async ValueTask<IPreparedLocalEntryWrite> PrepareRosterLayoutAsync(
        LocalAccountSnapshot expected, LocalRosterLayoutCommand request, CancellationToken token)
    {
        var planned = expected with { Characters = LocalRosterLayoutRules.Apply(expected, request) };
        if (planned.Characters.Zip(expected.Characters).All(pair => pair.First.Revision == pair.Second.Revision))
            return new UnchangedRosterLayout(expected);
        SqliteConnection? db = null; SqliteTransaction? transaction = null;
        try
        {
            db = await OpenLocal(token); transaction = db.BeginTransaction();
            var current = LocalRosterLayoutRules.Align(await ReadLocalSnapshot(db, transaction, token), expected.Characters);
            Fence(current, expected);
            if (!LocalAssetsRules.SameAccountFacts(current with { EmptyRosterProbe = expected.EmptyRosterProbe, LastSceneTransition = expected.LastSceneTransition }, expected))
                throw new LocalEntryLeaseException();
            foreach (var character in planned.Characters.OrderBy(row => row.Id))
            {
                var previous = current.Characters.Single(row => row.Id == character.Id);
                if (character.Revision == previous.Revision) continue;
                using var update = db.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE local_entry_characters SET gameplay_json=$gameplay,revision=$next
                    WHERE account='local' AND id=$id AND revision=$revision
                        AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account='local' AND owner=$owner
                            AND epoch=$epoch AND phase=$phase AND selected_id IS NULL);
                    """;
                update.Parameters.AddWithValue("$gameplay", await SerializeGameplayAsync(db, transaction, character.Id, character.Gameplay, token));
                update.Parameters.AddWithValue("$next", character.Revision);
                update.Parameters.AddWithValue("$id", (long)character.Id);
                update.Parameters.AddWithValue("$revision", previous.Revision);
                update.Parameters.AddWithValue("$owner", expected.OwnerGuid.ToString("N"));
                update.Parameters.AddWithValue("$epoch", expected.Epoch);
                update.Parameters.AddWithValue("$phase", (int)expected.Phase);
                if (await update.ExecuteNonQueryAsync(token) != 1) throw new LocalEntryLeaseException();
            }
            var saved = LocalRosterLayoutRules.Align(await ReadLocalSnapshot(db, transaction, token), expected.Characters);
            if (!LocalAssetsRules.SameAccountFacts(saved with { EmptyRosterProbe = planned.EmptyRosterProbe, LastSceneTransition = planned.LastSceneTransition }, planned))
                throw new InvalidDataException("Roster layout readback differs from its complete plan");
            token.ThrowIfCancellationRequested();
            return new LocalWrite(db, transaction, planned);
        }
        catch (Exception ex)
        {
            try { transaction?.Dispose(); } finally { db?.Dispose(); }
            if (ex is SqliteException) throw new LocalEntryPersistenceException("Prepare", ex);
            throw;
        }
    }

    private sealed class UnchangedRosterLayout(LocalAccountSnapshot snapshot) : IPreparedLocalEntryWrite
    {
        public LocalAccountSnapshot Proposed => snapshot;
        public void Commit() { }
        public void Dispose() { }
    }
}
