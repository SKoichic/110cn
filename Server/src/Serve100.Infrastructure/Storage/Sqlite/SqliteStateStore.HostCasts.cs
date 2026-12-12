using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAradAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAradMutation plan,CancellationToken token)
        =>throw new NotSupportedException("SQLite standalone storage does not yet persist Arad economy mutations");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareMileageItemAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalMileageItemPlan plan,CancellationToken token)
        =>throw new NotSupportedException("SQLite standalone storage does not yet persist mileage item use");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareAuraEmblemMoveAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAuraEmblemMovePlan plan,CancellationToken token)
        =>throw new NotSupportedException("SQLite standalone storage does not yet persist aura emblem moves");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareEpicDesignAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEpicDesignPlan plan,CancellationToken token)
        =>throw new NotSupportedException("SQLite standalone storage does not yet persist epic design");
    public ValueTask<IPreparedLocalAssetsWrite> PrepareBackgroundUnlockAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalBackgroundUnlockPlan plan,CancellationToken token)
        =>throw new NotSupportedException("SQLite standalone storage does not yet persist background unlocks");
    public ValueTask<IPreparedLocalEntryWrite> PrepareBackgroundSelectionAsync(LocalAccountSnapshot account,byte group,ushort id,ILocalBackgroundCatalog catalog,CancellationToken token)
        =>throw new NotSupportedException("SQLite standalone storage does not yet persist background selection");
}
