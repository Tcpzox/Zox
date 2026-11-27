using Zox.Core.Logging;
using Xunit;

namespace Zox.Core.Tests;

public class EventSinkTests
{
    [Fact]
    public void Subscriber_receives_published_events()
    {
        var sink = new EventSink();
        var received = new List<LogEvent>();
        sink.Event += (_, e) => received.Add(e);

        sink.Info("hello");
        sink.Warn("watch out");

        Assert.Equal(2, received.Count);
        Assert.Equal(LogLevel.Info, received[0].Level);
        Assert.Equal("hello", received[0].Message);
        Assert.Equal(LogLevel.Warn, received[1].Level);
    }

    [Fact]
    public void Snapshot_returns_history_for_late_subscribers()
    {
        var sink = new EventSink();
        sink.Info("one");
        sink.Ok("two");

        var snap = sink.Snapshot();
        Assert.Equal(2, snap.Count);
        Assert.Equal("one", snap[0].Message);
        Assert.Equal("two", snap[1].Message);
    }

    [Fact]
    public void History_is_bounded()
    {
        var sink = new EventSink(historyCapacity: 50);
        for (int i = 0; i < 200; i++)
            sink.Info($"msg-{i}");

        var snap = sink.Snapshot();
        Assert.Equal(50, snap.Count);
        // oldest entries evicted: last message must be msg-199
        Assert.Equal("msg-199", snap[^1].Message);
        Assert.Equal("msg-150", snap[0].Message);
    }

    [Fact]
    public void Exceptions_in_subscribers_do_not_break_publishing()
    {
        var sink = new EventSink();
        var received = new List<LogEvent>();
        sink.Event += (_, _) => throw new InvalidOperationException("boom");
        sink.Event += (_, e) => received.Add(e);

        sink.Info("still delivered");

        Assert.Single(received);
    }

    [Fact]
    public async Task Concurrent_publishers_never_lose_or_corrupt_events()
    {
        var sink = new EventSink(historyCapacity: 10_000);
        var all = new List<LogEvent>();
        var gate = new object();
        sink.Event += (_, e) => { lock (gate) all.Add(e); };

        const int threads = 8;
        const int perThread = 250;
        var tasks = Enumerable.Range(0, threads).Select(t => Task.Run(() =>
        {
            for (int i = 0; i < perThread; i++)
                sink.Info($"t{t}-i{i}");
        })).ToArray();

        await Task.WhenAll(tasks);

        Assert.Equal(threads * perThread, all.Count);
        // every event has a well-formed timestamp and message
        Assert.All(all, e =>
        {
            Assert.False(string.IsNullOrWhiteSpace(e.Message));
            Assert.True(e.Timestamp <= DateTimeOffset.Now.AddSeconds(1));
        });
        // history snapshot is equally intact (capacity 10k > 2k events, none evicted)
        Assert.Equal(threads * perThread, sink.Snapshot().Count);
    }

    [Fact]
    public void Clear_drops_history_but_keeps_publishing()
    {
        var sink = new EventSink();
        int received = 0;
        sink.Event += (_, _) => received++;

        sink.Info("before");
        sink.Clear();
        Assert.Empty(sink.Snapshot());

        sink.Info("after");
        var snap = sink.Snapshot();
        Assert.Single(snap);
        Assert.Equal("after", snap[0].Message);
        Assert.Equal(2, received);
    }

    [Fact]
    public void Unsubscribe_stops_delivery()
    {
        var sink = new EventSink();
        var count = 0;
        EventHandler<LogEvent> handler = (_, _) => count++;
        sink.Event += handler;
        sink.Info("a");
        sink.Event -= handler;
        sink.Info("b");

        Assert.Equal(1, count);
    }
}
