using System.Threading.Channels;

namespace MangaOrganizer.Server;

internal sealed record MetadataRefreshRow(string SeriesKey, string? Title, string Status, MetadataRefreshField[] Changes, string? Message = null);
internal sealed record MetadataRefreshStatus(Guid Id, string Mode, string State, int Total, MetadataRefreshRow[] Rows);

internal sealed class LibraryMetadataRefresh(LibraryStore store, MetadataAgent agent, ILogger<LibraryMetadataRefresh> logger) : BackgroundService
{
    private sealed record Proposal(string Key, LinkedMetadata Original, SeriesMetadata Updated);

    private sealed class Batch(Guid owner, Guid root, string mode, string[] keys)
    {
        public readonly Guid Id = Guid.NewGuid();
        public readonly Guid Owner = owner;
        public readonly Guid Root = root;
        public readonly string Mode = mode;
        public readonly string[] Keys = keys;
        public readonly List<MetadataRefreshRow> Rows = [];
        public readonly List<Proposal> Proposals = [];
        public string State = "checking";
    }

    private readonly object gate = new();
    private readonly Dictionary<Guid, Batch> batches = [];
    private readonly Channel<Batch> pending = Channel.CreateUnbounded<Batch>(new() { SingleReader = true });

    public MetadataRefreshStatus? Read(Guid owner, Guid root)
    {
        lock (gate)
            return batches.GetValueOrDefault(root) is { } batch && batch.Owner == owner ? Snapshot(batch) : null;
    }

    public MetadataRefreshStatus? Start(Guid owner, Guid root, string mode, string[] keys)
    {
        lock (gate)
        {
            if (batches.GetValueOrDefault(root) is { State: "checking" or "applying" }) return null;
            var batch = new Batch(owner, root, mode, keys);
            batches[root] = batch;
            pending.Writer.TryWrite(batch);
            return Snapshot(batch);
        }
    }

    public MetadataRefreshStatus? Apply(Guid owner, Guid root, Guid id)
    {
        lock (gate)
        {
            if (batches.GetValueOrDefault(root) is not { State: "ready" } batch ||
                batch.Owner != owner || batch.Id != id || batch.Proposals.Count == 0) return null;
            batch.State = "applying";
            pending.Writer.TryWrite(batch);
            return Snapshot(batch);
        }
    }

    private static MetadataRefreshStatus Snapshot(Batch batch) =>
        new(batch.Id, batch.Mode, batch.State, batch.Keys.Length, batch.Rows.ToArray());

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var batch in pending.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                if (batch.State == "checking") await Check(batch, stoppingToken);
                else Save(batch, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(error, "Could not finish a library metadata refresh for {Root}", batch.Root);
                lock (gate)
                {
                    batch.State = "failed";
                    batch.Proposals.Clear();
                }
            }
        }
    }

    private async Task Check(Batch batch, CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in batch.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (title, original) = store.ReadLibraryMetadata(batch.Root, key);
            var row = new MetadataRefreshRow(key, title, "skipped", []);
            if (original?.Metadata.ProviderId is not { } providerId)
                row = row with { Message = title is null ? "This series is no longer in the Library." : "No metadata provider is linked." };
            else if (!seen.Add(original.Id))
                row = row with { Message = "This series shares metadata with another selected entry." };
            else
            {
                try
                {
                    MetadataMatch? match;
                    try
                    {
                        match = await agent.Read(providerId, cancellationToken);
                    }
                    catch (MetadataLookupException error) when (error.RetryAt is { } resume)
                    {
                        var delay = resume - DateTimeOffset.UtcNow;
                        if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellationToken);
                        match = await agent.Read(providerId, cancellationToken);
                    }

                    if (match is null || match.ProviderId != providerId)
                        row = row with { Status = "failed", Message = "The provider did not return the linked series." };
                    else
                    {
                        var updated = MetadataRefreshPlan.Build(original.Metadata, match.ToMetadata(), batch.Mode == "all");
                        var changes = MetadataRefreshPlan.Compare(original.Metadata, updated);
                        if (changes.Length > 0) batch.Proposals.Add(new(key, original, updated));
                        row = row with { Status = changes.Length > 0 ? "ready" : "unchanged", Changes = changes };
                    }
                }
                catch (MetadataLookupException error)
                {
                    row = row with { Status = "failed", Message = error.Message };
                }
            }
            lock (gate) batch.Rows.Add(row);
        }
        lock (gate) batch.State = "ready";
    }

    private void Save(Batch batch, CancellationToken cancellationToken)
    {
        var positions = batch.Rows.Select((row, index) => (row.SeriesKey, index)).ToDictionary(row => row.SeriesKey, row => row.index);
        foreach (var proposal in batch.Proposals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool applied;
            string? message = null;
            try
            {
                applied = store.ApplyMetadataRefresh(batch.Root, proposal.Key, proposal.Original, proposal.Updated);
                if (!applied) message = "The saved metadata or series association changed. Prepare a new preview.";
            }
            catch (Microsoft.Data.Sqlite.SqliteException error)
            {
                logger.LogWarning(error, "Could not update library metadata for {Series}", proposal.Key);
                applied = false;
                message = "The metadata could not be saved. Try again.";
            }
            var index = positions[proposal.Key];
            lock (gate)
                batch.Rows[index] = batch.Rows[index] with { Status = applied ? "updated" : "failed", Message = message };
        }
        lock (gate)
        {
            batch.Proposals.Clear();
            batch.State = "complete";
        }
    }
}
