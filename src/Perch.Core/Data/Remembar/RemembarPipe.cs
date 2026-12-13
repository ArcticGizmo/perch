using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Perch.Data.Remembar;

/// <summary>How one <see cref="RemembarPipe.WatchAsync"/> run ended.</summary>
internal enum RemembarWatchEnd
{
    /// <summary>Nothing was listening: no Remembar tray for this profile.</summary>
    NoTray,
    /// <summary>It was connected, then the tray went (it exited, or restarted for an update).</summary>
    Dropped,
    /// <summary>The caller cancelled.</summary>
    Cancelled,
}

/// <summary>
/// Perch's end of Remembar's control pipe (Remembar's <c>Remembar.Ipc.ControlProtocol</c>): one JSON line each way,
/// except <c>watch</c>, which keeps the connection and receives one whole <c>TaskSnapshot</c> line per change.
/// </summary>
/// <remarks>
/// <para><b>Why the pipe and not <c>remembar watch --json</c>.</b> The CLI is a thin client of this same pipe, so
/// going direct costs nothing in contract (the snapshot line is the same public schema) and saves locating
/// <c>remembar.com</c>, a long-lived child process and its restarts. It is also what lets a dev Perch find a dev
/// Remembar with no configuration: see <see cref="PipeNameFor"/>.</para>
/// <para><b>Dev pairs with dev.</b> A Debug Remembar suffixes its pipe and single-instance names with <c>.Dev</c> so it
/// runs beside an installed one; a dev Perch (<see cref="AppProfile.IsDev"/>) talks to those, a release Perch to the
/// installed tray. So updating both dev builds is tested in isolation from the copies in daily use.</para>
/// <para>Remembar is Windows-only; elsewhere nothing is ever connected and the tray reads as not running.</para>
/// </remarks>
internal static class RemembarPipe
{
    public const string Watch = "watch";
    /// <summary>Opens Remembar's Tasks window (no task given).</summary>
    public const string Open = "open";
    /// <summary>Opens the quick-add palette (Remembar after 0.1.0).</summary>
    public const string QuickAdd = "quick-add";
    /// <summary>Opens Notes with a new note (Remembar after 0.1.0).</summary>
    public const string NewNote = "note";

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);
    private const int MaxLine = 256 * 1024;

    private static string Suffix(bool dev) => dev ? ".Dev" : "";

    /// <summary>The tray's pipe: <c>Remembar.Control[.Dev].&lt;logon session&gt;</c>. Pipes have no <c>Local\</c>
    /// namespace, so Remembar puts the session id in the name itself.</summary>
    internal static string PipeNameFor(bool dev, int sessionId) => $"Remembar.Control{Suffix(dev)}.{sessionId}";

    /// <summary>The tray's single-instance mutex. Its absence answers "no tray" at once, without a connect timeout.</summary>
    internal static string MutexNameFor(bool dev) => @"Local\Remembar.SingleInstance" + Suffix(dev);

    /// <summary>One request line.</summary>
    internal static string RequestLine(string command) => new JsonObject { ["command"] = command }.ToJsonString();

    /// <summary>
    /// Reads a reply line: <c>(true, null)</c> on success, else <c>(false, why)</c>. An older Remembar answers a command it
    /// doesn't know with its own "Unknown command" error, which comes back as the reason.
    /// </summary>
    internal static (bool Ok, string? Error) ParseReply(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return (false, "Remembar didn't answer.");
        try
        {
            if (JsonNode.Parse(line) is not JsonObject o) return (false, "Remembar's answer wasn't readable.");
            bool ok = o["ok"] is JsonValue v && v.TryGetValue(out bool b) && b;
            if (ok) return (true, null);
            string? error = o["error"] is JsonValue e && e.TryGetValue(out string? s) ? s : null;
            return (false, string.IsNullOrWhiteSpace(error) ? "Remembar couldn't do that." : error);
        }
        catch (JsonException)
        {
            return (false, "Remembar's answer wasn't readable.");
        }
    }

    /// <summary>
    /// Asks the tray to <c>watch</c> and hands each line it sends to <paramref name="onLine"/> (on a pool thread) until
    /// the tray goes or <paramref name="ct"/> is cancelled. Never throws.
    /// </summary>
    public static async Task<RemembarWatchEnd> WatchAsync(Action<string> onLine, CancellationToken ct)
    {
        NamedPipeClientStream? pipe = await ConnectAsync(ct).ConfigureAwait(false);
        if (pipe is null) return ct.IsCancellationRequested ? RemembarWatchEnd.Cancelled : RemembarWatchEnd.NoTray;
        await using (pipe)
        {
            try
            {
                await WriteLineAsync(pipe, RequestLine(Watch), ct).ConfigureAwait(false);
                var reader = new LineReader(pipe);
                while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                    if (line.Length > 0) onLine(line);
                return RemembarWatchEnd.Dropped;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return RemembarWatchEnd.Cancelled; }
            catch (Exception) when (!ct.IsCancellationRequested) { return RemembarWatchEnd.Dropped; }
        }
    }

    /// <summary>Sends one command and reads its reply. Never throws; a failure comes back as its reason.</summary>
    public static async Task<(bool Ok, string? Error)> SendAsync(string command, CancellationToken ct = default)
    {
        try
        {
            await using NamedPipeClientStream? pipe = await ConnectAsync(ct).ConfigureAwait(false);
            if (pipe is null) return (false, "Remembar isn't running.");
            await WriteLineAsync(pipe, RequestLine(command), ct).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ReplyTimeout);
            string? reply;
            try { reply = await new LineReader(pipe).ReadLineAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (false, "Remembar didn't answer in time."); }
            return ParseReply(reply);
        }
        catch (Exception e)
        {
            return (false, e.Message);
        }
    }

    /// <summary>Whether this profile's Remembar tray is running (its single-instance mutex exists).</summary>
    public static bool TrayRunning()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            if (!Mutex.TryOpenExisting(MutexNameFor(AppProfile.IsDev), out Mutex? mutex)) return false;
            mutex.Dispose();
            return true;
        }
        // It exists but we may not open it: something's running, so let the connect decide.
        catch (UnauthorizedAccessException) { return true; }
        catch (Exception) { return false; }
    }

    // Null when there's no tray to talk to. CurrentUserOnly also checks the server is ours, so a pipe squatted under
    // the name by another user is refused rather than handed a request.
    private static async Task<NamedPipeClientStream?> ConnectAsync(CancellationToken ct)
    {
        if (!TrayRunning()) return null;
        int session;
        using (var self = System.Diagnostics.Process.GetCurrentProcess()) session = self.SessionId;
        var pipe = new NamedPipeClientStream(".", PipeNameFor(AppProfile.IsDev, session), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(ConnectTimeout, ct).ConfigureAwait(false);
            return pipe;
        }
        catch (Exception)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            return null;
        }
    }

    private static async Task WriteLineAsync(Stream pipe, string line, CancellationToken ct)
    {
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), ct).ConfigureAwait(false);
        await pipe.FlushAsync(ct).ConfigureAwait(false);
    }

    // Newline-framed UTF-8 lines, keeping whatever followed the last newline for the next read.
    private sealed class LineReader(Stream stream)
    {
        private readonly byte[] _buffer = new byte[4096];
        private readonly MemoryStream _pending = new();

        public async Task<string?> ReadLineAsync(CancellationToken ct)
        {
            while (true)
            {
                if (TakeLine() is { } line) return line;
                int n = await stream.ReadAsync(_buffer, ct).ConfigureAwait(false);
                if (n == 0) return null;
                _pending.Write(_buffer, 0, n);
                if (_pending.Length > MaxLine) throw new InvalidDataException("Line too long.");
            }
        }

        private string? TakeLine()
        {
            byte[] data = _pending.GetBuffer();
            int length = (int)_pending.Length;
            int nl = Array.IndexOf(data, (byte)'\n', 0, length);
            if (nl < 0) return null;
            string line = Encoding.UTF8.GetString(data, 0, nl).TrimEnd('\r');
            int rest = length - nl - 1;
            Buffer.BlockCopy(data, nl + 1, data, 0, rest);
            _pending.SetLength(rest);
            return line;
        }
    }
}
