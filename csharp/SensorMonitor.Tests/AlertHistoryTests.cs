using SensorMonitor.Core.Collections;

namespace SensorMonitor.Tests;

public class AlertLinkedListTests
{
    [Fact]
    public void AddFirst_puts_the_newest_item_at_the_head()
    {
        var list = new AlertLinkedList<int>();
        list.AddFirst(1);
        list.AddFirst(2);
        list.AddFirst(3);

        Assert.Equal(3, list.Count);
        Assert.Equal(new[] { 3, 2, 1 }, list.ToArray());
    }

    [Fact]
    public void TryRemoveLast_removes_the_oldest_item()
    {
        var list = new AlertLinkedList<int>();
        list.AddFirst(1);
        list.AddFirst(2);
        list.AddFirst(3);

        Assert.True(list.TryRemoveLast(out var removed));
        Assert.Equal(1, removed);
        Assert.Equal(new[] { 3, 2 }, list.ToArray());
    }

    [Fact]
    public void TryRemoveLast_on_empty_list_returns_false()
    {
        var list = new AlertLinkedList<int>();
        Assert.False(list.TryRemoveLast(out _));
    }

    [Fact]
    public void Removing_the_only_item_leaves_a_usable_empty_list()
    {
        var list = new AlertLinkedList<int>();
        list.AddFirst(1);
        Assert.True(list.TryRemoveLast(out _));
        Assert.Equal(0, list.Count);
        Assert.Empty(list);

        list.AddFirst(9);
        Assert.Equal(new[] { 9 }, list.ToArray());
    }

    [Fact]
    public void Clear_empties_the_list()
    {
        var list = new AlertLinkedList<int>();
        list.AddFirst(1);
        list.AddFirst(2);
        list.Clear();
        Assert.Equal(0, list.Count);
        Assert.Empty(list);
    }
}

public class AlertHistoryTests
{
    private const int Info = 0, Warning = 1, Critical = 2;

    private sealed record TestAlert(string Machine, int Severity, string Text);

    private static AlertHistory<TestAlert> Make(int capacity = 100) =>
        new(a => a.Machine, a => a.Severity, capacity);

    private static AlertHistory<TestAlert> Sample()
    {
        var h = Make();
        h.Add(new("pump1", Info, "a"));
        h.Add(new("pump2", Warning, "b"));
        h.Add(new("pump1", Critical, "c"));
        h.Add(new("pump3", Warning, "d"));
        h.Add(new("pump1", Warning, "e"));
        return h;
    }

    private static string[] Texts(IEnumerable<TestAlert> alerts) =>
        alerts.Select(a => a.Text).ToArray();

    [Fact]
    public void Query_without_filters_returns_newest_first() =>
        Assert.Equal(new[] { "e", "d", "c", "b", "a" }, Texts(Sample().Query()));

    [Fact]
    public void Filter_by_machine_ignores_case() =>
        Assert.Equal(new[] { "e", "c", "a" }, Texts(Sample().ByMachine("PUMP1")));

    [Fact]
    public void Filter_by_exact_severity() =>
        Assert.Equal(new[] { "e", "d", "b" }, Texts(Sample().BySeverity(Warning)));

    [Fact]
    public void Filter_by_minimum_severity() =>
        Assert.Equal(new[] { "e", "d", "c", "b" }, Texts(Sample().Query(minSeverity: Warning)));

    [Fact]
    public void Machine_and_severity_filters_combine() =>
        Assert.Equal(new[] { "e", "c" }, Texts(Sample().Query("pump1", minSeverity: Warning)));

    [Fact]
    public void MaxResults_returns_only_the_newest_matches() =>
        Assert.Equal(new[] { "e", "c" }, Texts(Sample().Query("pump1", maxResults: 2)));

    [Fact]
    public void Latest_returns_the_newest_alerts() =>
        Assert.Equal(new[] { "e", "d" }, Texts(Sample().Latest(2)));

    [Fact]
    public void Unknown_machine_returns_empty_list() =>
        Assert.Empty(Sample().ByMachine("pump99"));

    [Fact]
    public void Empty_history_returns_empty_list() =>
        Assert.Empty(Make().Query());

    [Fact]
    public void Capacity_drops_the_oldest_alerts()
    {
        var h = Make(capacity: 3);
        for (var i = 1; i <= 5; i++) h.Add(new("pump1", Info, i.ToString()));

        Assert.Equal(3, h.Count);
        Assert.Equal(2, h.EvictedCount);
        Assert.Equal(new[] { "5", "4", "3" }, Texts(h.Query()));
    }

    [Fact]
    public void Invalid_arguments_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Make(capacity: 0));
        Assert.Throws<ArgumentNullException>(() => Make().Add(null!));
        Assert.Throws<ArgumentException>(() => Make().Query(minSeverity: Critical, maxSeverity: Info));
        Assert.Throws<ArgumentOutOfRangeException>(() => Make().Query(maxResults: 0));
    }

    [Fact]
    public void Many_threads_adding_and_querying_do_not_lose_alerts()
    {
        var h = Make(capacity: 10_000);

        Parallel.For(0, 1000, i =>
        {
            h.Add(new($"pump{i % 3 + 1}", i % 3, i.ToString()));
            h.Query("pump1"); // reads while others write
        });

        Assert.Equal(1000, h.Count);
        Assert.Equal(1000, h.Query().Count);
    }
}