using System.Collections.Concurrent;

namespace Zox.Core.Logging;

/// <summary>
/// Thread-safe log event bus. Engine threads Publish; the UI Subscribes and
/// marshals to its own dispatcher. Keeps a bounded recent-history buffer so
/// late subscribers (e.g. a page opened after startup) can backfill.
/// </summary>
public sealed class EventSink
{
    private readonly ConcurrentQueue<LogEvent> _history = new();
    private readonly object _gate = new();
    private List<EventHandler<LogEvent>>? _subscribers;
    private int _historyCount;
    private readonly int _historyCapacity;

    public EventSink(int historyCapacity = 500)
    {
        _historyCapacity = Math.Max(50, historyCapacity);
    }

    public event EventHandler<LogEvent> Event
    {
        add
        {
            lock (_gate)
            {
                _subscribers ??= new List<EventHandler<LogEvent>>();
                _subscribers.Add(value);
            }
        }
        remove
        {
            lock (_gate)
                _subscribers?.Remove(value);
        }
    }

    public void Publish(LogLevel level, string message)
    {
        var evt = new LogEvent(DateTimeOffset.Now, level, message ?? "");

        // History and its count move together under the gate, so Clear cannot
        // race a publish and leave the count disagreeing with the queue.
        lock (_gate)
        {
            _history.Enqueue(evt);
            if (++_historyCount > _historyCapacity)
            {
                if (_history.TryDequeue(out _))
                    _historyCount--;
            }
        }

        EventHandler<LogEvent>[] handlers;
        lock (_gate)
            handlers = _subscribers?.ToArray() ?? [];
        foreach (var h in handlers)
        {
            try
            {
                h(this, evt);
            }
            catch
            {
                // a broken subscriber must never break the publisher
            }
        }
    }

    public void Info(string message) => Publish(LogLevel.Info, message);
    public void Ok(string message) => Publish(LogLevel.Ok, message);
    public void Warn(string message) => Publish(LogLevel.Warn, message);
    public void Error(string message) => Publish(LogLevel.Error, message);
    public void Debug(string message) => Publish(LogLevel.Debug, message);

    /// <summary>Most recent events, oldest first, for late-subscriber backfill.</summary>
    public IReadOnlyList<LogEvent> Snapshot()
    {
        lock (_gate)
            return _history.ToArray();
    }

    /// <summary>Drop the in-memory history without disturbing subscribers.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            while (_history.TryDequeue(out _))
            {
            }
            _historyCount = 0;
        }
    }
}
