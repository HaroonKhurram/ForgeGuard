using System.Collections.Concurrent;
using SensorMonitor.Ingest.Queues;
using Xunit;

namespace SensorMonitor.Tests;

public class ThreadSafeQueueTests
{
    [Fact]
    public void Items_come_out_in_fifo_order()
    {
        var q = new ThreadSafeQueue<int>();
        q.TryEnqueue(1);
        q.TryEnqueue(2);
        q.TryEnqueue(3);

        Assert.Equal(3, q.Count);
        Assert.True(q.TryDequeue(out var a));
        Assert.True(q.TryDequeue(out var b));
        Assert.True(q.TryDequeue(out var c));
        Assert.Equal(new[] { 1, 2, 3 }, new[] { a, b, c });
        Assert.Equal(0, q.Count);
    }

    [Fact]
    public void Dequeue_on_empty_queue_returns_false()
    {
        var q = new ThreadSafeQueue<int>();
        Assert.False(q.TryDequeue(out _));
    }

    [Fact]
    public void Constructor_rejects_invalid_capacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ThreadSafeQueue<int>(0));
    }

    [Fact]
    public void Reject_policy_refuses_new_items_when_full()
    {
        var q = new ThreadSafeQueue<int>(2, OverflowPolicy.Reject);
        Assert.True(q.TryEnqueue(1));
        Assert.True(q.TryEnqueue(2));
        Assert.False(q.TryEnqueue(3));

        Assert.Equal(1, q.DroppedCount);
        Assert.True(q.TryDequeue(out var first));
        Assert.True(q.TryDequeue(out var second));
        Assert.Equal(new[] { 1, 2 }, new[] { first, second });
    }

    [Fact]
    public void DropOldest_policy_keeps_the_newest_items()
    {
        var q = new ThreadSafeQueue<int>(2, OverflowPolicy.DropOldest);
        q.TryEnqueue(1);
        q.TryEnqueue(2);
        Assert.True(q.TryEnqueue(3)); // 1 is dropped

        Assert.Equal(1, q.DroppedCount);
        Assert.Equal(2, q.Count);
        Assert.True(q.TryDequeue(out var first));
        Assert.True(q.TryDequeue(out var second));
        Assert.Equal(new[] { 2, 3 }, new[] { first, second });
    }

    [Fact]
    public void Blocking_dequeue_times_out_on_empty_queue()
    {
        var q = new ThreadSafeQueue<int>();
        Assert.False(q.TryDequeue(TimeSpan.FromMilliseconds(50), out _));
    }

    [Fact]
    public async Task Blocked_consumer_wakes_up_when_item_arrives()
    {
        var q = new ThreadSafeQueue<int>();
        var consumer = Task.Run(() =>
        {
            var ok = q.TryDequeue(TimeSpan.FromSeconds(5), out var value);
            return (ok, value);
        });

        await Task.Delay(100);
        q.TryEnqueue(42);

        var (gotItem, item) = await consumer.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(gotItem);
        Assert.Equal(42, item);
    }

    [Fact]
    public void Complete_lets_consumers_drain_then_stops()
    {
        var q = new ThreadSafeQueue<int>();
        q.TryEnqueue(1);
        q.TryEnqueue(2);
        q.Complete();

        Assert.False(q.IsCompleted);      // items still inside
        Assert.False(q.TryEnqueue(3));    // no new items accepted
        Assert.True(q.TryDequeue(out var a));
        Assert.True(q.TryDequeue(out var b));
        Assert.Equal(new[] { 1, 2 }, new[] { a, b });

        Assert.True(q.IsCompleted);
        Assert.False(q.TryDequeue(TimeSpan.FromSeconds(1), out _)); // returns immediately
    }

    [Fact]
    public async Task Complete_wakes_a_blocked_consumer()
    {
        var q = new ThreadSafeQueue<int>();
        var consumer = Task.Run(() => q.TryDequeue(TimeSpan.FromSeconds(10), out _));

        await Task.Delay(100);
        q.Complete();

        Assert.False(await consumer.WaitAsync(TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public async Task Many_producers_and_consumers_lose_nothing()
    {
        const int producers = 4;
        const int perProducer = 1000;
        var q = new ThreadSafeQueue<int>(capacity: producers * perProducer);
        var consumed = new ConcurrentBag<int>();

        var consumerTasks = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
        {
            while (!q.IsCompleted)
            {
                if (q.TryDequeue(TimeSpan.FromMilliseconds(50), out var x))
                    consumed.Add(x);
            }
        })).ToArray();

        var producerTasks = Enumerable.Range(0, producers).Select(p => Task.Run(() =>
        {
            for (var i = 0; i < perProducer; i++)
                q.TryEnqueue(p * perProducer + i);
        })).ToArray();

        await Task.WhenAll(producerTasks);
        q.Complete();
        await Task.WhenAll(consumerTasks).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(producers * perProducer, consumed.Count);
        Assert.Equal(producers * perProducer, consumed.Distinct().Count());
    }

    [Fact]
    public async Task Single_consumer_sees_each_producers_items_in_order()
    {
        const int producers = 3;
        const int perProducer = 500;
        var q = new ThreadSafeQueue<(int Producer, int Seq)>(capacity: 10_000);
        var received = new List<(int Producer, int Seq)>();

        var consumer = Task.Run(() =>
        {
            while (!q.IsCompleted)
            {
                if (q.TryDequeue(TimeSpan.FromMilliseconds(50), out var x))
                    received.Add(x);
            }
        });

        var producerTasks = Enumerable.Range(0, producers).Select(p => Task.Run(() =>
        {
            for (var i = 0; i < perProducer; i++)
                q.TryEnqueue((p, i));
        })).ToArray();

        await Task.WhenAll(producerTasks);
        q.Complete();
        await consumer.WaitAsync(TimeSpan.FromSeconds(10));

        for (var p = 0; p < producers; p++)
        {
            var seqs = received.Where(r => r.Producer == p).Select(r => r.Seq).ToList();
            Assert.Equal(Enumerable.Range(0, perProducer), seqs);
        }
    }

    [Fact]
    public void Alert_queue_works_with_alert_records()
    {
        var q = new ThreadSafeQueue<Alert>(capacity: 100);
        var alert = new Alert("pump1", DateTime.UtcNow, AlertType.SilentSensor, "no data for 60s");

        Assert.True(q.TryEnqueue(alert));
        Assert.True(q.TryDequeue(out var got));
        Assert.Equal(alert, got);
    }
}