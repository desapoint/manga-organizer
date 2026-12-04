using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MangaOrganizer.Server;

internal sealed partial record ReleaseVersion(Version Number, string[] Prerelease) : IComparable<ReleaseVersion>
{
    [GeneratedRegex(@"^v?(?<number>(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))(?:-(?<label>[-0-9A-Za-z]+(?:\.[-0-9A-Za-z]+)*))?$")]
    private static partial Regex Pattern();

    internal static ReleaseVersion? Parse(string? value)
    {
        if (value is null || value.Length > 100) return null;
        var match = Pattern().Match(value);
        if (!match.Success || !Version.TryParse(match.Groups["number"].Value, out var number)) return null;
        var labels = match.Groups["label"].Success ? match.Groups["label"].Value.Split('.') : [];
        return labels.Any(label => label.Length > 1 && label[0] == '0' && label.All(char.IsAsciiDigit)) ? null : new(number, labels);
    }

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null) return 1;
        var version = Number.CompareTo(other.Number);
        if (version != 0) return version;
        if (Prerelease.Length == 0 || other.Prerelease.Length == 0)
            return (Prerelease.Length == 0).CompareTo(other.Prerelease.Length == 0);
        for (var index = 0; index < Math.Min(Prerelease.Length, other.Prerelease.Length); index++)
        {
            var left = Prerelease[index];
            var right = other.Prerelease[index];
            var leftNumeric = left.All(char.IsAsciiDigit);
            var rightNumeric = right.All(char.IsAsciiDigit);
            var comparison = leftNumeric && rightNumeric
                ? left.Length != right.Length ? left.Length.CompareTo(right.Length) : string.CompareOrdinal(left, right)
                : leftNumeric != rightNumeric ? rightNumeric.CompareTo(leftNumeric) : string.CompareOrdinal(left, right);
            if (comparison != 0) return comparison;
        }
        return Prerelease.Length.CompareTo(other.Prerelease.Length);
    }
}

internal sealed record GitHubRelease(
    [property: JsonPropertyName("tag_name")] string? Tag,
    [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt,
    string? Name, bool Prerelease, bool Draft, GitHubAsset[]? Assets, string? Body = null)
{
    internal GitHubAsset? Asset(string name) => Assets?.SingleOrDefault(asset => asset.Name == name && asset.State == "uploaded");
}

internal sealed record GitHubAsset(string? Name, long Size, string? Digest, string? State);
internal sealed record ReleaseImage(string Image);

internal sealed class GitHubReleaseFeed : IDisposable
{
    private const string RepositoryPath = "desapoint/yomifold-server";
    internal const string Repository = "https://github.com/" + RepositoryPath;
    internal const string WindowsInstaller = "MangaOrganizer-Setup-win-x64.exe";
    internal const string ContainerManifest = "MangaOrganizer-release.json";
    internal const string Changelog = "CHANGELOG.md";
    private const string ChecksumFile = "SHA256SUMS.txt";
    private const string ReleaseApi = "https://api.github.com/repos/" + RepositoryPath + "/releases";
    private const long MaxAssetBytes = 512 * 1024 * 1024;
    private readonly HttpClient client;

    public GitHubReleaseFeed() : this(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromMinutes(3),
        MaxResponseContentBufferSize = 4 * 1024 * 1024,
    }) { }

    internal GitHubReleaseFeed(HttpClient client)
    {
        this.client = client;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MangaOrganizer-Updates/1.0");
    }

    internal async Task<GitHubRelease?> FindAsync(string channel, string assetName, CancellationToken cancellationToken)
    {
        var latest = await ReadJsonAsync<GitHubRelease>("/latest", cancellationToken);
        var candidates = channel == "prerelease"
            ? await ReadJsonAsync<GitHubRelease[]>("?per_page=50", cancellationToken) ?? []
            : [];
        return candidates.Append(latest)
            .Where(release => release is { Draft: false, PublishedAt: not null } && (channel == "prerelease" || !release.Prerelease)
                && release.Asset(assetName) is not null)
            .Select(release => (Release: release, Version: ReleaseVersion.Parse(release?.Tag)))
            .Where(item => item.Version is not null && item.Release!.Prerelease == (item.Version.Prerelease.Length != 0))
            .OrderByDescending(item => item.Version)
            .Select(item => item.Release)
            .FirstOrDefault();
    }

    private async Task<T?> ReadJsonAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(ReleaseApi + path, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound && path == "/latest") return default;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: cancellationToken);
    }

    internal async Task<string?> ReadImageAsync(GitHubRelease release, CancellationToken cancellationToken)
    {
        if (release.Asset(ContainerManifest) is not { } asset) return null;
        using var buffer = new MemoryStream();
        await CopyVerifiedAsync(release, asset, buffer, 16 * 1024, cancellationToken);
        var image = JsonSerializer.Deserialize<ReleaseImage>(buffer.ToArray(), JsonSerializerOptions.Web)?.Image;
        var prefix = "ghcr.io/desapoint/manga-organizer:" + release.Tag + "@sha256:";
        if (image is null || !image.StartsWith(prefix, StringComparison.Ordinal) ||
            image.Length != prefix.Length + 64 || !image[prefix.Length..].All(char.IsAsciiHexDigit))
            throw new IOException("The release image reference was invalid.");
        return image;
    }

    internal async Task<string?> ReadChangelogAsync(GitHubRelease release, CancellationToken cancellationToken)
    {
        if (release.Asset(Changelog) is not { } asset) return release.Body;
        using var buffer = new MemoryStream();
        await CopyVerifiedAsync(release, asset, buffer, 2 * 1024 * 1024, cancellationToken);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    internal Task SaveVerifiedAsync(GitHubRelease release, GitHubAsset asset, Stream output, CancellationToken cancellationToken) =>
        CopyVerifiedAsync(release, asset, output, MaxAssetBytes, cancellationToken);

    private async Task CopyVerifiedAsync(GitHubRelease release, GitHubAsset asset, Stream output, long limit, CancellationToken cancellationToken)
    {
        if (asset.Size is <= 0 || asset.Size > limit) throw new IOException("The update package size is invalid.");
        var expected = await ReadDigestAsync(release, asset, cancellationToken);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var response = await OpenAssetAsync(release.Tag!, asset.Name!, cancellationToken);
        if (response.Content.Headers.ContentLength is long length && length != asset.Size)
            throw new IOException("The server returned a different update package size.");
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[64 * 1024];
        long count = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            count += read;
            if (count > asset.Size) throw new IOException("The update package exceeded its expected size.");
            digest.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        if (count != asset.Size || !CryptographicOperations.FixedTimeEquals(expected, digest.GetHashAndReset()))
            throw new IOException("The update package did not match its release checksum.");
    }

    private async Task<byte[]> ReadDigestAsync(GitHubRelease release, GitHubAsset asset, CancellationToken cancellationToken)
    {
        if (asset.Digest is { Length: 71 } digest && digest.StartsWith("sha256:", StringComparison.Ordinal) &&
            digest[7..].All(char.IsAsciiHexDigit))
            return Convert.FromHexString(digest[7..]);
        if (release.Asset(ChecksumFile) is not { Size: > 0 and <= 65536 })
            throw new IOException("There is no published checksum for this update.");

        using var response = await OpenAssetAsync(release.Tag!, ChecksumFile, cancellationToken);
        await response.Content.LoadIntoBufferAsync(65536, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        var matches = text.Split('\n', StringSplitOptions.TrimEntries)
            .Where(line => line.Length > 66 && line[64] == ' ' && line[65] is ' ' or '*' &&
                line[66..] == asset.Name && line[..64].All(char.IsAsciiHexDigit))
            .ToArray();
        if (matches.Length != 1) throw new IOException("There is no unique published checksum for this update.");
        return Convert.FromHexString(matches[0][..64]);
    }

    private async Task<HttpResponseMessage> OpenAssetAsync(string tag, string file, CancellationToken cancellationToken)
    {
        var url = new Uri($"{Repository}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(file)}");
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
                url.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-cloud.s3.amazonaws.com"))
                throw new IOException("The release redirected to an unexpected download host.");
            var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.IsSuccessStatusCode) return response;
            var location = response.Headers.Location;
            var status = response.StatusCode;
            response.Dispose();
            if (location is null || status is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
                HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                throw new HttpRequestException("The release download failed.", null, status);
            url = new Uri(url, location);
        }
        throw new IOException("The release sent too many download redirects.");
    }

    public void Dispose() => client.Dispose();
}
