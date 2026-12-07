using Microsoft.UI.Dispatching;

namespace Otear.Services;

/// <summary>
/// Calls back on the UI thread when a file changes on disk, typically because another Otear window (each window
/// is its own process) saved it. A burst of events (write to a temporary file, then replace) becomes one call.
/// </summary>
internal sealed class FileWatch : IDisposable
{
    private readonly FileSystemWatcher? _watcher;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _timer;
    private bool _disposed;

    public FileWatch(string path, DispatcherQueue dispatcher, Action changed)
    {
        _dispatcher = dispatcher;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) =>
        {
            if (!_disposed) changed();
        };
        try
        {
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            };
            _watcher.Changed += (_, _) => Poke();
            _watcher.Created += (_, _) => Poke();
            _watcher.Renamed += (_, _) => Poke();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Cannot watch {path}: {ex.Message}");
        }
    }

    /// <summary>Schedules the callback (again), e.g. to retry after the file could not be read.</summary>
    public void Poke() => _dispatcher.TryEnqueue(() =>
    {
        if (_disposed) return;
        _timer.Stop();
        _timer.Start();
    });

    /// <summary>Stops watching. Call on the UI thread.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watcher?.Dispose();
        _timer.Stop();
    }
}
