namespace MangaOrganizer.Server;

internal enum AniListProgressSyncResult { Refreshed, Unlinked, EntryMissing, LinkChanged }

internal sealed class AniListProgressSync(LibraryStore store, MetadataAgent agent)
{
    public async Task<AniListProgressSyncResult> Refresh(Guid root, string series, bool published, CancellationToken cancellationToken)
    {
        if (store.ReadReleaseProgressProvider(root, series, published) is not { } provider)
            return AniListProgressSyncResult.Unlinked;

        var progress = await agent.ReadReleaseProgress(provider, cancellationToken);
        if (progress is null) return AniListProgressSyncResult.EntryMissing;

        cancellationToken.ThrowIfCancellationRequested();
        return store.SaveReleaseProgress(root, series, published, progress)
            ? AniListProgressSyncResult.Refreshed : AniListProgressSyncResult.LinkChanged;
    }
}
