using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Perch.Data.Resources;
using Perch.Platform;

namespace Perch.Avalonia.Services;

/// <summary>
/// Program icons for the Resource monitor's rows: a process's executable (from <see cref="IProcessTable.ReadImagePath"/>,
/// which opens no process on Windows) through the shell's icon for that file (<see cref="IAppIconProvider"/>, cached as a
/// PNG on disk) to a small bitmap. Paint only looks up; a miss queues the process and one background worker resolves
/// the queue in order, then <see cref="Changed"/> fires on the UI thread so the view repaints. Each executable is
/// resolved once (Chrome's 25 processes share one icon) and a failure is remembered, so the row keeps its generic square
/// rather than asking again every paint.
/// </summary>
internal sealed class ProcessIconCache
{
    private const int IconPixels = 32;

    private readonly IProcessTable _table;
    private readonly IAppIconProvider _icons;
    private readonly Lock _gate = new();
    private readonly Dictionary<(int Pid, DateTime? Start), string?> _paths = new();
    private readonly Dictionary<string, IImage?> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<ResourceProc> _queue = new();
    private readonly HashSet<(int, DateTime?)> _queued = new();
    private bool _working;

    public ProcessIconCache(IProcessTable table, IAppIconProvider icons)
    {
        _table = table;
        _icons = icons;
    }

    /// <summary>Raised on the UI thread when icons have arrived.</summary>
    public event Action? Changed;

    /// <summary>The process's icon if it's resolved; null while it's being looked up or when it has none (the caller
    /// draws its generic square). Never blocks: a miss queues the lookup.</summary>
    public IImage? For(ResourceProc proc)
    {
        var key = (proc.Pid, proc.StartUtc);
        lock (_gate)
        {
            if (_paths.TryGetValue(key, out var path))
                return path is not null && _byPath.TryGetValue(path, out var image) ? image : null;
            if (_queued.Add(key)) _queue.Enqueue(proc);
            if (_working) return null;
            _working = true;
        }
        Task.Run(Drain);
        return null;
    }

    /// <summary>Resolves these processes now, on the calling thread (the render harness, which can't wait for the
    /// worker).</summary>
    internal void Prime(IEnumerable<ResourceProc> procs)
    {
        foreach (var p in procs) Resolve(p);
    }

    private void Drain()
    {
        bool any = false;
        while (true)
        {
            ResourceProc? next;
            lock (_gate)
            {
                if (!_queue.TryDequeue(out next))
                {
                    _working = false;
                    break;
                }
            }
            try { any |= Resolve(next); } catch { }
        }
        if (any) Dispatcher.UIThread.Post(() => Changed?.Invoke());
    }

    // True when it produced an icon the view doesn't have yet.
    private bool Resolve(ResourceProc proc)
    {
        var key = (proc.Pid, proc.StartUtc);
        string? path;
        try { path = _table.ReadImagePath(proc.Pid); } catch { path = null; }
        lock (_gate)
        {
            _queued.Remove(key);
            _paths[key] = path;
            if (path is null || _byPath.ContainsKey(path)) return false;
        }
        IImage? image = null;
        try
        {
            // Perch's own small cached icon PNGs are exempt from BoundedBitmap (CLAUDE.md); this runs off the UI thread.
            if (_icons.GetIconFile("", null, path, IconPixels) is { } png && File.Exists(png))
                image = new Bitmap(png);
        }
        catch { }
        lock (_gate) _byPath[path] = image;
        return image is not null;
    }
}
