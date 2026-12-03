using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace MangaOrganizer.Server;

internal sealed record WindowsInstallation(string Directory, int Port, bool Lan)
{
    internal const string RegistryPath = @"Software\MangaOrganizer\Install";

    internal static WindowsInstallation? Detect(string? expectedDirectory = null) =>
        OperatingSystem.IsWindows() ? ReadRegistry(expectedDirectory ?? AppContext.BaseDirectory) : null;

    [SupportedOSPlatform("windows")]
    private static WindowsInstallation? ReadRegistry(string expectedDirectory)
    {
        try
        {
            using var settings = Registry.CurrentUser.OpenSubKey(RegistryPath);
            if (settings?.GetValue("Path") is not string directory ||
                !Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)).Equals(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(expectedDirectory)), StringComparison.OrdinalIgnoreCase))
                return null;
            var port = settings.GetValue("Port") is int value && value is >= 1 and <= 65535 ? value : 8787;
            return new(directory, port, settings.GetValue("Lan") is 1);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or SecurityException)
        {
            return null;
        }
    }

    internal string Listener(bool setupOnly) => $"http://{(Lan && !setupOnly ? "0.0.0.0" : "127.0.0.1")}:{Port}";

    internal static IEnumerable<string> LocalNetworkHosts()
    {
        yield return Environment.MachineName;
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            foreach (var entry in adapter.GetIPProperties().UnicastAddresses)
                if (entry.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(entry.Address))
                    yield return entry.Address.ToString();
        }
    }
}
