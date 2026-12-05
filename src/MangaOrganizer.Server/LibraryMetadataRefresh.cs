using System.Threading.Channels;

namespace MangaOrganizer.Server;

internal sealed record MetadataRefreshLink(int ProviderId, string Title, MetadataArtwork? Artwork, bool Pending);
internal sealed record MetadataRefreshRow(string SeriesKey, string? Title, string Status, MetadataRefreshField[] Fields,
    MetadataRefreshLink? Link = null, string? Message = null);
internal sealed record MetadataRefreshStatus(Guid Id, string Mode, string State, int Total, LibraryMetadataSourceInfo[] Sources,
    MetadataRefreshRow[] Rows, string? Error = null);

internal sealed class LibraryMetadataRefresh(LibraryStore store, MetadataAgent agent, IEnumerable<ILibraryMetadataSource> sources,
    ILogger<LibraryMetadataRefresh> logger) : BackgroundService
{
    private sealed record Proposal(LinkedMetadata Original, Dictionary<string, MetadataSourceReading> Sources, int? AniListId);
    private sealed record MatchChange(string Key, int? ProviderId);
    private sealed record SaveChoice(string Key, Dictionary<string, string> Fields, bool Link);

    private sealed class Batch(Guid owner, Guid root, string mode, string[] keys, ILibraryMetadataSource[] selected)
    {
        public readonly Guid Id = Guid.NewGuid();
        public readonly Guid Owner = owner;
        public readonly Guid Root = root;
        public readonly string Mode = mode;
        public readonly string[] Keys = keys;
        public readonly ILibraryMetadataSource[] Sources = selected;
        public readonly Dictionary<string, MetadataRefreshRow> Rows = [];
        public readonly Dictionary<string, Proposal> Proposals = [];
        public SaveChoice[] Selections = [];
        public MatchChange? Match;
        public string? Error;
        public string State = "checking";
    }

    private readonly object gate = new();
    private readonly Dictionary<Guid, Batch> batches = [];
    private readonly Dictionary<string, ILibraryMetadataSource> registry = sources.ToDictionary(source => source.Info.Id);
    private readonly Channel<Batch> pending = Channel.CreateUnbounded<Batch>(new() { SingleReader = true });

    public LibraryMetadataSourceInfo[] Sources => registry.Values.Select(source => source.Info).ToArray();
    public bool ValidSources(string?[]? ids) => ids is { Length: > 0 } && ids.Length <= registry.Count &&
        ids.Distinct().Count() == ids.Length && ids.All(id => id is not null && registry.ContainsKey(id));

    public MetadataRefreshStatus? Read(Guid owner, Guid root)
    {
        lock (gate)
            return batches.GetValueOrDefault(root) is { } batch && batch.Owner == owner ? Snapshot(batch) : null;
    }

    public MetadataRefreshStatus? Start(Guid owner, Guid root, string mode, string[] keys, string[] sourceIds)
    {
        lock (gate)
        {
            if (batches.GetValueOrDefault(root) is { State: "checking" or "applying" }) return null;
            var batch = new Batch(owner, root, mode, keys, sourceIds.Select(id => registry[id]).ToArray());
            batches[root] = batch;
            pending.Writer.TryWrite(batch);
            return Snapshot(batch);
        }
    }

    public MetadataRefreshStatus? ChangeMatch(Guid owner, Guid root, Guid id, string key, int? providerId)
    {
        lock (gate)
        {
            if (FindReady(owner, root, id) is not { } batch || !batch.Proposals.ContainsKey(key) ||
                !batch.Sources.Any(source => source.Info.CanLink && source.Info.Id == "anilist")) return null;
            batch.Error = null;
            batch.Match = new(key, providerId);
            batch.State = "checking";
            pending.Writer.TryWrite(batch);
            return Snapshot(batch);
        }
    }

    public MetadataRefreshStatus? Apply(Guid owner, Guid root, Guid id, MetadataRefreshSelection[] requested)
    {
        lock (gate)
        {
            if (FindReady(owner, root, id) is not { } batch || requested.Length > batch.Proposals.Count) return null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var selections = new List<SaveChoice>(requested.Length);
            foreach (var item in requested)
            {
                if (item?.SeriesKey is not { } key || !seen.Add(key) || !batch.Proposals.ContainsKey(key) ||
                    !batch.Rows.TryGetValue(key, out var row) || item.Fields is null || item.Fields.Count > row.Fields.Length ||
                    item.Link && row.Link is not { Pending: true }) return null;
                foreach (var (field, source) in item.Fields)
                    if (source is null || row.Link is { Pending: true } && source == "anilist" && !item.Link ||
                        !row.Fields.Any(candidate => candidate.Key == field && candidate.Candidates.ContainsKey(source))) return null;
                if (item.Fields.Count != 0 || item.Link) selections.Add(new(key, item.Fields, item.Link));
            }
            if (selections.Count == 0) return null;
            batch.Error = null;
            batch.Selections = selections.ToArray();
            batch.State = "applying";
            pending.Writer.TryWrite(batch);
            return Snapshot(batch);
        }
    }

    private Batch? FindReady(Guid owner, Guid root, Guid id) => batches.GetValueOrDefault(root) is { State: "ready" } batch &&
        batch.Owner == owner && batch.Id == id ? batch : null;

    private static MetadataRefreshStatus Snapshot(Batch batch) => new(batch.Id, batch.Mode, batch.State, batch.Keys.Length,
        batch.Sources.Select(source => source.Info).ToArray(), batch.Rows.Values.ToArray(), batch.Error);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var batch in pending.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                if (batch.Match is { } change) await RefreshMatch(batch, change, stoppingToken);
                else if (batch.State == "checking") await Check(batch, stoppingToken);
                else await Save(batch, stoppingToken);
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
        var useArchives = batch.Sources.Any(source => source.Info.Id == "comicinfo");
        foreach (var key in batch.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (title, original) = store.ReadLibraryMetadata(batch.Root, key, useArchives);
            var row = new MetadataRefreshRow(key, title, "skipped", []);
            if (original is null) row = row with { Message = "This series is no longer in the Library." };
            else if (!seen.Add(original.Id)) row = row with { Message = "This series shares metadata with another selected entry." };
            else
            {
                var readings = new Dictionary<string, MetadataSourceReading>();
                var errors = new List<string>();
                foreach (var source in batch.Sources)
                {
                    try
                    {
                        if (await ReadSource(source, original, null, cancellationToken) is { } reading) readings[source.Info.Id] = reading;
                    }
                    catch (MetadataLookupException error) { errors.Add(error.Message); }
                }
                var proposal = new Proposal(original, readings, null);
                batch.Proposals.Add(key, proposal);
                row = Review(batch, key, proposal, errors.Count > 0 ? string.Join(" ", errors) : null);
            }
            lock (gate) batch.Rows.Add(key, row);
        }
        lock (gate) batch.State = "ready";
    }

    private static async ValueTask<MetadataSourceReading?> ReadSource(ILibraryMetadataSource source, LinkedMetadata original, int? id,
        CancellationToken cancellationToken)
    {
        try { return await source.Read(original, id, cancellationToken); }
        catch (MetadataLookupException error) when (error.RetryAt is { } resume)
        {
            var delay = resume - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellationToken);
            return await source.Read(original, id, cancellationToken);
        }
    }

    private async Task RefreshMatch(Batch batch, MatchChange match, CancellationToken cancellationToken)
    {
        try
        {
            var proposal = batch.Proposals[match.Key];
            var id = match.ProviderId ?? proposal.Original.Metadata.ProviderId;
            if (id is { } chosen && store.ReadLinkedProviderMetadata(chosen) is not null &&
                chosen != proposal.Original.Metadata.ProviderId)
                throw new MetadataLookupException("That AniList listing is already linked to a different Library series.");
            var reading = await ReadSource(registry["anilist"], proposal.Original, id, cancellationToken);
            var readings = new Dictionary<string, MetadataSourceReading>(proposal.Sources);
            if (reading is null) readings.Remove("anilist");
            else readings["anilist"] = reading;
            proposal = proposal with { Sources = readings, AniListId = id != proposal.Original.Metadata.ProviderId ? id : null };
            lock (gate)
            {
                batch.Proposals[match.Key] = proposal;
                batch.Rows[match.Key] = Review(batch, match.Key, proposal, null);
            }
        }
        catch (MetadataLookupException error)
        {
            lock (gate) batch.Error = error.Message;
        }
        finally
        {
            lock (gate)
            {
                batch.Match = null;
                batch.State = "ready";
            }
        }
    }

    private static MetadataRefreshRow Review(Batch batch, string key, Proposal proposal, string? message)
    {
        var original = proposal.Original;
        var coverUrl = $"/api/library/roots/{batch.Root}/series/{key}/cover";
        var fields = MetadataRefreshPlan.Compare(original, proposal.Sources.Values.ToArray(), batch.Mode == "missing", coverUrl);
        var aniList = proposal.Sources.GetValueOrDefault("anilist")?.Metadata;
        MetadataRefreshLink? link = null;
        if (batch.Sources.Any(source => source.Info.Id == "anilist") && (aniList?.ProviderId ?? original.Metadata.ProviderId) is { } id)
        {
            var details = (aniList ?? original.Metadata).ProviderDetails;
            link = new(id, aniList?.Title ?? original.Metadata.Title,
                MetadataAgent.CoverUrl(details?.CoverUrl) is { } url ? new(url, MetadataAgent.CoverUrl(details?.CoverLargeUrl)) : null,
                proposal.AniListId is not null);
        }
        var status = fields.Length > 0 || link is { Pending: true } ? "ready" : message is not null ? "failed" :
            proposal.Sources.Count == 0 ? "skipped" : "unchanged";
        if (message is null && status == "skipped") message = "The selected sources supplied no metadata for this series.";
        return new(key, original.Metadata.Title, status, fields, link, message);
    }

    private async Task Save(Batch batch, CancellationToken cancellationToken)
    {
        foreach (var selection in batch.Selections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var proposal = batch.Proposals[selection.Key];
            var choices = selection.Fields.ToDictionary(item => item.Key, item => proposal.Sources[item.Value]);
            var updated = MetadataRefreshPlan.Apply(proposal.Original.Metadata, choices);
            if (selection.Link) updated = updated with { ProviderId = proposal.AniListId };
            var applied = false;
            string? message = null;
            try
            {
                SeriesCoverPicture? artwork = null;
                if (choices.TryGetValue("cover", out var cover))
                {
                    var details = cover.Metadata.ProviderDetails!;
                    var image = await agent.DownloadCover(details.CoverLargeUrl, details.CoverUrl!, cancellationToken);
                    if (image is null) throw new MetadataLookupException("Could not save the selected cover. Try again.");
                    artwork = new(image, null, "AniList cover");
                }
                var fromFiles = choices.Values.FirstOrDefault(choice => choice.Origin.Source == "comicinfo");
                if (fromFiles is not null)
                {
                    var current = await registry["comicinfo"].Read(proposal.Original, null, cancellationToken);
                    if (current is null || !MetadataRefreshPlan.SameReading(fromFiles.Metadata, current.Metadata))
                        throw new MetadataLookupException("The ComicInfo values changed. Prepare a new preview.");
                }
                applied = store.ApplyMetadataRefresh(batch.Root, selection.Key, proposal.Original, updated,
                    choices.ContainsKey("tags"), artwork, fromFiles is not null);
                if (!applied) message = "The saved metadata, cover, files, or series association changed. Prepare a new preview.";
            }
            catch (MetadataLookupException error) { message = error.Message; }
            catch (Microsoft.Data.Sqlite.SqliteException error)
            {
                logger.LogWarning(error, "Could not update library metadata for {Series}", selection.Key);
                message = "The metadata could not be saved. Try again.";
            }
            lock (gate) batch.Rows[selection.Key] = batch.Rows[selection.Key] with { Status = applied ? "updated" : "failed", Message = message };
        }
        lock (gate)
        {
            foreach (var row in batch.Rows.Values.Where(row => row.Status == "ready").ToArray())
                batch.Rows[row.SeriesKey] = row with { Status = "unchanged" };
            batch.Proposals.Clear();
            batch.Selections = [];
            batch.State = "complete";
        }
    }
}
