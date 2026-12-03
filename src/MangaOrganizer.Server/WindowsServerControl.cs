using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace MangaOrganizer.Server;

internal sealed record WindowsServerState(int ProcessId, string? Url, string? LogPath);

internal sealed class WindowsServerControl : IAsyncDisposable
{
    private const PipeOptions LocalUserPipe = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private readonly CancellationTokenSource shutdown = new();
    private readonly Task listener;

    internal WindowsServerControl(string name, string? url, string? logPath, Action stop) =>
        listener = ListenAsync(name, new(Environment.ProcessId, url, logPath), stop, shutdown.Token);

    [SupportedOSPlatform("windows")]
    internal static string Name(string directory)
    {
        using var user = WindowsIdentity.GetCurrent();
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)).ToUpperInvariant();
        var key = SHA256.HashData(Encoding.UTF8.GetBytes($"{user.User?.Value}\n{path}"));
        return "MangaOrganizer-" + Convert.ToHexString(key);
    }

    [SupportedOSPlatform("windows")]
    internal static EventWaitHandle BeginUpdate(string directory) =>
        new(true, EventResetMode.ManualReset, @"Global\" + Name(directory) + "-update");

    [SupportedOSPlatform("windows")]
    internal static bool Updating(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(@"Global\" + name + "-update", out var marker)) return false;
        using (marker) return marker.WaitOne(0);
    }

    internal static string? BrowserAddress(IEnumerable<string> addresses)
    {
        foreach (var address in addresses)
        {
            var local = address.Replace("://*:", "://127.0.0.1:").Replace("://+:", "://127.0.0.1:");
            if (!Uri.TryCreate(local, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) continue;
            return uri.Host switch
            {
                "0.0.0.0" => new UriBuilder(uri) { Host = "127.0.0.1" }.Uri.AbsoluteUri,
                "[::]" => new UriBuilder(uri) { Host = "[::1]" }.Uri.AbsoluteUri,
                _ => uri.AbsoluteUri,
            };
        }
        return null;
    }

    internal static async Task<WindowsServerState?> QueryAsync(string name, int stopProcessId = 0)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, LocalUserPipe);
        try
        {
            await pipe.ConnectAsync(350, timeout.Token);
            var request = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(request, stopProcessId);
            await pipe.WriteAsync(request, timeout.Token);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            var reply = await reader.ReadLineAsync(timeout.Token);
            if (reply is null) return null;
            var state = JsonSerializer.Deserialize<WindowsServerState>(reply);
            await pipe.WriteAsync(new byte[] { 1 }, timeout.Token);
            return state;
        }
        catch (Exception error) when (error is TimeoutException or IOException or OperationCanceledException or JsonException) { return null; }
    }

    private static async Task ListenAsync(string name, WindowsServerState state, Action stop, CancellationToken shutdown)
    {
        var reply = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(state) + "\n");
        var request = new byte[sizeof(int)];
        var acknowledgement = new byte[1];
        while (!shutdown.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, LocalUserPipe);
                await pipe.WaitForConnectionAsync(shutdown);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                await pipe.ReadExactlyAsync(request, deadline.Token);
                var requestedProcess = BinaryPrimitives.ReadInt32LittleEndian(request);
                await pipe.WriteAsync(reply, deadline.Token);
                // Keep the pipe open until the client has received the response.
                await pipe.ReadExactlyAsync(acknowledgement, deadline.Token);
                if (requestedProcess == state.ProcessId)
                {
                    stop();
                    return;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(250);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        shutdown.Cancel();
        await listener;
        shutdown.Dispose();
    }
}
