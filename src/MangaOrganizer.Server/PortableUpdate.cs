using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace MangaOrganizer.Server;

internal static class PortableUpdate
{
    internal const string ApplyArgument = "--apply-portable-update";
    internal const string Manifest = ".manga-organizer-payload";
    private const long MaxExtractedBytes = 1536L * 1024 * 1024;
    private const int MaxFiles = 4096;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static string Executable => OperatingSystem.IsWindows() ? "MangaOrganizer.Server.exe" : "MangaOrganizer.Server";

    internal static string? AssetName => (OperatingSystem.IsWindows(), OperatingSystem.IsLinux(), RuntimeInformation.ProcessArchitecture) switch
    {
        (true, _, Architecture.X64) => "MangaOrganizer-win-x64.zip",
        (_, true, Architecture.X64) => "MangaOrganizer-linux-x64.tar.gz",
        (_, true, Architecture.Arm64) => "MangaOrganizer-linux-arm64.tar.gz",
        _ => null,
    };

    internal static bool Supported =>
        AssetName is not null && Environment.ProcessPath is { } process &&
        PathComparer.Equals(process, Path.Combine(AppContext.BaseDirectory, Executable)) &&
        File.Exists(Path.Combine(AppContext.BaseDirectory, Manifest));

    internal static async Task ExtractAsync(string archive, string destination, CancellationToken cancellationToken)
    {
        await using var input = File.OpenRead(archive);
        if (OperatingSystem.IsWindows())
        {
            using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            var files = zip.Entries.Where(entry => entry.Name.Length != 0).ToArray();
            if (files.Length > MaxFiles || files.Sum(entry => entry.Length) > MaxExtractedBytes)
                throw new IOException("The portable update exceeds the extraction limits.");
            foreach (var entry in files)
            {
                if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                    throw new IOException("A symbolic link was found in the portable update.");
                var path = ResolvePath(destination, entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await using var source = entry.Open();
                await using var output = new FileStream(path, FileMode.CreateNew);
                await source.CopyToAsync(output, cancellationToken);
            }
        }
        else
        {
            await using var compressed = new GZipStream(input, CompressionMode.Decompress);
            await using var tar = new TarReader(compressed);
            long bytes = 0;
            var files = 0;
            while (await tar.GetNextEntryAsync(cancellationToken: cancellationToken) is { } entry)
            {
                if (entry.EntryType == TarEntryType.Directory) continue;
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null)
                    throw new IOException("An unsupported entry was found in the portable update.");
                bytes += entry.Length;
                if (++files > MaxFiles || bytes > MaxExtractedBytes)
                    throw new IOException("The portable update exceeds the extraction limits.");
                var relative = entry.Name.StartsWith("./", StringComparison.Ordinal) ? entry.Name[2..] : entry.Name;
                var path = ResolvePath(destination, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await using (var output = new FileStream(path, FileMode.CreateNew))
                    await entry.DataStream.CopyToAsync(output, cancellationToken);
                File.SetUnixFileMode(path, entry.Mode & (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute));
            }
        }
        foreach (var relative in ReadManifest(destination))
            if (!File.Exists(ResolvePath(destination, relative))) throw new IOException("A portable update file is missing.");
    }

    internal static void Start(string stagedPayload, string[] startupArguments)
    {
        CheckInstall(AppContext.BaseDirectory, ReadManifest(stagedPayload));
        var probe = Path.Combine(AppContext.BaseDirectory, ".manga-update-" + Guid.NewGuid().ToString("N"));
        using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
        var process = PrepareProcess(stagedPayload);
        process.ArgumentList.Add(ApplyArgument);
        process.ArgumentList.Add(AppContext.BaseDirectory);
        process.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var argument in startupArguments) process.ArgumentList.Add(argument);
        // Keep the original working directory for relative server configuration.
        process.WorkingDirectory = Environment.CurrentDirectory;
        using var helper = Process.Start(process) ?? throw new IOException("Could not start the portable updater.");
    }

    internal static async Task ApplyAsync(string target, int parentId, string[] startupArguments)
    {
        var source = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        if (PathComparer.Equals(source, target)) throw new IOException("The update must be staged separately.");
        var incoming = ReadManifest(source);
        var existing = CheckInstall(target, incoming);
        try
        {
            using var parent = Process.GetProcessById(parentId);
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            await parent.WaitForExitAsync(deadline.Token);
        }
        catch (ArgumentException) { } // The server already exited.

        var backup = Path.Combine(Path.GetDirectoryName(source)!, "previous");
        var touched = new HashSet<string>(PathComparer);
        try
        {
            Directory.CreateDirectory(backup);
            foreach (var relative in existing)
            {
                var current = ResolvePath(target, relative);
                if (File.Exists(current)) Copy(current, ResolvePath(backup, relative));
            }
            foreach (var relative in incoming)
            {
                var destination = ResolvePath(target, relative);
                Copy(ResolvePath(source, relative), destination);
                touched.Add(relative);
            }
            foreach (var relative in existing.Except(incoming, PathComparer))
            {
                File.Delete(ResolvePath(target, relative));
                touched.Add(relative);
            }
            Restart(target, startupArguments);
            Console.WriteLine($"Updated Manga Organizer. Previous portable binaries: {backup}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine($"Portable update failed. Restoring the previous files from {backup}.");
            foreach (var relative in touched)
            {
                var from = ResolvePath(backup, relative);
                var destination = ResolvePath(target, relative);
                if (File.Exists(from)) Copy(from, destination);
                else File.Delete(destination);
            }
            Restart(target, startupArguments);
            throw;
        }
    }

    private static HashSet<string> CheckInstall(string target, HashSet<string> incoming)
    {
        var existing = ReadManifest(target);
        foreach (var relative in existing.Union(incoming, PathComparer))
        {
            var destination = ResolvePath(target, relative);
            if (Directory.Exists(destination) || !existing.Contains(relative) && File.Exists(destination))
                throw new IOException("The update would overwrite a file outside the installed payload.");
        }
        return existing;
    }

    private static HashSet<string> ReadManifest(string root)
    {
        var path = ResolvePath(root, Manifest);
        if (!File.Exists(path) || new FileInfo(path).Length > 512 * 1024)
            throw new IOException("The portable file manifest is missing or invalid.");
        var files = File.ReadAllLines(path).ToHashSet(PathComparer);
        if (files.Count > MaxFiles || !files.Contains(Manifest) || !files.Contains(Executable))
            throw new IOException("The portable file manifest is incomplete.");
        foreach (var relative in files) ResolvePath(root, relative);
        return files;
    }

    private static string ResolvePath(string root, string relative)
    {
        if (relative.Length is 0 or > 1024 || relative.Contains('\\') ||
            relative.Split('/').Any(part => part is "" or "." or ".." || part.Any(character => char.IsControl(character) || character is ':')))
            throw new IOException("A portable update contained an invalid path.");
        root = Path.TrimEndingDirectorySeparator(root);
        UpgradeBackup.RequireOrdinaryPath(root);
        var path = root;
        foreach (var segment in relative.Split('/'))
        {
            path = Path.Combine(path, segment);
            UpgradeBackup.RequireOrdinaryPath(path);
        }
        return path;
    }

    private static void Copy(string source, string destination)
    {
        var parent = Directory.CreateDirectory(Path.GetDirectoryName(destination)!).FullName;
        var temporary = Path.Combine(parent, ".manga-update-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.Copy(source, temporary, overwrite: false);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(source));
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static ProcessStartInfo PrepareProcess(string target) => new(Path.Combine(target, Executable)) { UseShellExecute = false };

    private static void Restart(string target, string[] startupArguments)
    {
        var start = PrepareProcess(target);
        start.WorkingDirectory = Environment.CurrentDirectory;
        foreach (var argument in startupArguments) start.ArgumentList.Add(argument);
        using var restarted = Process.Start(start) ?? throw new IOException("Could not restart Manga Organizer.");
    }
}
