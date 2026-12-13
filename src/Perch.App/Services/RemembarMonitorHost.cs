using Avalonia.Threading;
using Perch.Data;
using Perch.Data.Remembar;

namespace Perch.Avalonia.Services;

/// <summary>
/// Feeds the overlay's Remembar strip: holds one long-lived <c>watch</c> connection to Remembar's tray and pushes
/// each snapshot's counts to the UI thread. While no tray is running it checks again every few seconds (a mutex probe,
/// no connect), so starting Remembar mid-session, or its restart for an update, is picked up on its own.
/// </summary>
/// <remarks>
/// Nothing is connected or probed until <see cref="Start"/>, which only happens while the setting is on. The pipe
/// talks to the dev Remembar from a dev Perch (see <see cref="RemembarPipe"/>). Updates coalesce into one UI post.
/// </remarks>
internal sealed class RemembarMonitorHost : IDisposable
{
    private static readonly TimeSpan NotRunningRetry = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DroppedRetry = TimeSpan.FromSeconds(1);
    private const string LogFile = "remembar.log";

    private CancellationTokenSource? _cts;
    private int _generation;                      // bumped by Start/Stop, so a post from an older run is dropped
    private sealed record Parked(int Generation, RemembarStatus Status, RemembarFeed Feed);
    private Parked _latest = new(0, RemembarStatus.Empty, RemembarFeed.Off);
    private int _postPending;
    private bool _disposed;

    /// <summary>The latest counts. <see cref="RemembarStatus.Empty"/> while off or not connected.</summary>
    public RemembarStatus Status { get; private set; } = RemembarStatus.Empty;

    /// <summary>Where the connection stands.</summary>
    public RemembarFeed Feed { get; private set; } = RemembarFeed.Off;

    /// <summary>Raised on the UI thread when <see cref="Status"/> or <see cref="Feed"/> changed.</summary>
    public event Action? Changed;

    /// <summary>Starts watching. Idempotent; call on the UI thread.</summary>
    public void Start()
    {
        if (_disposed || _cts is not null) return;
        var cts = _cts = new CancellationTokenSource();
        int generation = Interlocked.Increment(ref _generation);
        Publish(generation, RemembarStatus.Empty, RemembarFeed.Connecting);
        _ = Task.Run(() => RunAsync(generation, cts.Token));
    }

    /// <summary>Stops watching and clears the state, so turning the setting off empties the strip at once.</summary>
    public void Stop()
    {
        if (_cts is not { } cts) return;
        _cts = null;
        int generation = Interlocked.Increment(ref _generation);
        cts.Cancel();
        Volatile.Write(ref _latest, new Parked(generation, RemembarStatus.Empty, RemembarFeed.Off));
        Status = RemembarStatus.Empty;
        Feed = RemembarFeed.Off;
        Changed?.Invoke();
    }

    /// <summary>Sends one of the strip's actions (open, quick add, new note) off the UI thread; a failure is logged.</summary>
    public void Send(string command) => _ = Task.Run(async () =>
    {
        var (ok, error) = await RemembarPipe.SendAsync(command).ConfigureAwait(false);
        if (!ok) DiagnosticLog.Append(LogFile, $"{command} failed: {error}");
    });

    private async Task RunAsync(int generation, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            bool live = false;
            var end = await RemembarPipe.WatchAsync(line =>
            {
                if (RemembarStatus.Parse(line) is not { } status) return;
                live = true;
                Publish(generation, status, RemembarFeed.Live);
            }, token).ConfigureAwait(false);
            if (end == RemembarWatchEnd.Cancelled || token.IsCancellationRequested) return;

            Publish(generation, RemembarStatus.Empty, RemembarFeed.NotRunning);
            if (end == RemembarWatchEnd.Dropped && live) DiagnosticLog.Append(LogFile, "watch dropped; reconnecting");
            try { await Task.Delay(end == RemembarWatchEnd.Dropped ? DroppedRetry : NotRunningRetry, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    // Parks the newest state and makes sure one post to the UI thread is on its way.
    private void Publish(int generation, RemembarStatus status, RemembarFeed feed)
    {
        Volatile.Write(ref _latest, new Parked(generation, status, feed));
        if (Interlocked.Exchange(ref _postPending, 1) == 0)
            Dispatcher.UIThread.Post(Flush);
    }

    private void Flush()
    {
        Interlocked.Exchange(ref _postPending, 0);
        var (generation, status, feed) = Volatile.Read(ref _latest);
        if (_disposed || generation != Volatile.Read(ref _generation)) return;
        if (status.Equals(Status) && feed == Feed) return;
        Status = status;
        Feed = feed;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
    }
}
