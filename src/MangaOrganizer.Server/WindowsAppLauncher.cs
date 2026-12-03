using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace MangaOrganizer.Server;

internal static class WindowsAppLauncher
{
    internal const string Executable = "MangaOrganizer.exe";
    internal const string BackgroundSetting = "MANGA_ORGANIZER_WINDOWS_BACKGROUND";
    private const string ServerLog = "server.log";
    private const int OpenWebUi = 101;
    private const int Stop = 102;
    private const int Start = 103;
    private const int OpenServerLog = 104;

    internal static bool IsLauncher => string.Equals(Path.GetFileName(Environment.ProcessPath), Executable, StringComparison.OrdinalIgnoreCase);
    internal static bool IsBackground => OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable(BackgroundSetting) == "1";

    internal static TextWriter? RedirectBackgroundLog(string dataDirectory, out string? logPath)
    {
        logPath = null;
        if (!IsBackground) return null;
        try
        {
            var path = Path.Combine(dataDirectory, ServerLog);
            UpgradeBackup.RequireOrdinaryPath(path);
            var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            var writer = TextWriter.Synchronized(new StreamWriter(stream) { AutoFlush = true });
            Console.SetOut(writer);
            Console.SetError(writer);
            logPath = path;
            return writer;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    [SupportedOSPlatform("windows")]
    internal static int Run(string[] args)
    {
        var directory = AppContext.BaseDirectory;
        var name = WindowsServerControl.Name(directory);
        var interactive = args.Length == 0;
        try
        {
            if (args is ["--status"]) return WindowsServerControl.QueryAsync(name).GetAwaiter().GetResult() is null ? 1 : 0;
            if (!interactive && args is not ["--start"] and not ["--stop"]) return 1;

            using var launcher = new Mutex(false, @"Global\" + name + "-launcher");
            if (!TryTakeLock(launcher)) return interactive ? 0 : 1;
            try
            {
                var state = WindowsServerControl.QueryAsync(name).GetAwaiter().GetResult();
                if (args is ["--start"] && state is not null) return 0;
                if (args is ["--stop"]) return state is null || StopAsync(name, state).GetAwaiter().GetResult() ? 0 : 1;
                if (state is not null)
                {
                    var actions = new List<(int Id, string Text)> { (OpenWebUi, "Open WebUI") };
                    if (File.Exists(state.LogPath)) actions.Add((OpenServerLog, "Open server log"));
                    actions.Add((Stop, "Stop server"));
                    var choice = WindowsLauncherDialog.Show("Server running", "Manga Organizer is running.", actions.ToArray());
                    if (choice == OpenWebUi) return OpenBrowser(state);
                    if (choice == OpenServerLog) return OpenLog(state.LogPath);
                    if (choice != Stop) return 0;
                    if (!StopAsync(name, state).GetAwaiter().GetResult())
                        return Report(interactive, "The server is still running", "Try opening Manga Organizer again after it finishes stopping.");

                    if (WindowsLauncherDialog.Show("Server stopped", "You can start Manga Organizer again from this window.",
                            (Start, "Start server")) != Start) return 0;
                }

                if (WindowsServerControl.Updating(name))
                    return Report(interactive, "An update is installing", "Open Manga Organizer after the update finishes.");

                state = StartAsync(directory, name).GetAwaiter().GetResult();
                if (state is null)
                    return Report(interactive, "The server is unavailable", $"Check the server log and open Manga Organizer again.\n\n{LogPath()}");
                return interactive ? OpenBrowser(state) : 0;
            }
            finally { launcher.ReleaseMutex(); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            return Report(interactive, "Manga Organizer could not complete the action", error.Message);
        }
    }

    private static bool TryTakeLock(Mutex launcher)
    {
        try { return launcher.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    private static async Task<WindowsServerState?> StartAsync(string directory, string name)
    {
        var start = new ProcessStartInfo(Path.Combine(directory, PortableUpdate.Executable))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = directory,
        };
        start.Environment[BackgroundSetting] = "1";
        using var server = Process.Start(start) ?? throw new IOException("Could not start the server process.");
        var timeout = Stopwatch.StartNew();
        do
        {
            if (await WindowsServerControl.QueryAsync(name) is { } ready) return ready;
            if (server.HasExited) return null;
            await Task.Delay(250);
        } while (timeout.Elapsed < TimeSpan.FromSeconds(45));
        return null;
    }

    private static async Task<bool> StopAsync(string name, WindowsServerState state)
    {
        Process server;
        try { server = Process.GetProcessById(state.ProcessId); }
        catch (ArgumentException) { return true; }
        using (server)
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
        {
            var reply = await WindowsServerControl.QueryAsync(name, state.ProcessId);
            if (reply is not null && reply.ProcessId != state.ProcessId) return false;
            try { await server.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { return false; }
            return true;
        }
    }

    [SupportedOSPlatform("windows")]
    private static int OpenBrowser(WindowsServerState state)
    {
        if (!Uri.TryCreate(state.Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            return Report(true, "The WebUI address is unavailable", $"Check the server log for the listening address.\n\n{state.LogPath ?? LogPath()}");
        using var browser = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        return 0;
    }

    [SupportedOSPlatform("windows")]
    private static int OpenLog(string? path)
    {
        if (!File.Exists(path)) return Report(true, "The server log is unavailable", "The server could not find its log file.");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe")) { UseShellExecute = false };
        start.ArgumentList.Add(path);
        using var viewer = Process.Start(start);
        return 0;
    }

    [SupportedOSPlatform("windows")]
    private static int Report(bool interactive, string heading, string message)
    {
        if (interactive) WindowsLauncherDialog.Show(heading, message);
        return 1;
    }

    private static string LogPath() => Path.Combine(Environment.GetEnvironmentVariable("MANGA_ORGANIZER_DATA_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MangaOrganizer"), ServerLog);
}
