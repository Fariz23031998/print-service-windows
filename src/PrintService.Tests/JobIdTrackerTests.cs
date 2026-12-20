using PrintService.Printing;
using Xunit;

namespace PrintService.Tests;

public class JobIdTrackerTests
{
    [Fact]
    public void Duplicate_queued_id_is_skipped()
    {
        var tracker = new JobIdTracker();

        Assert.Equal(EnqueueResult.Queued, tracker.TryBegin("a"));
        Assert.Equal(EnqueueResult.AlreadyQueued, tracker.TryBegin("a"));
    }

    [Fact]
    public void Printed_id_returns_already_printed()
    {
        var tracker = new JobIdTracker();
        tracker.TryBegin("a");
        tracker.Finish("a", printed: true);

        Assert.Equal(EnqueueResult.AlreadyPrinted, tracker.TryBegin("a"));
    }

    [Fact]
    public void Failed_id_can_be_queued_again()
    {
        var tracker = new JobIdTracker();
        tracker.TryBegin("a");
        tracker.Finish("a", printed: false);

        Assert.Equal(EnqueueResult.Queued, tracker.TryBegin("a"));
    }

    [Fact]
    public void Printed_ids_expire_after_retention()
    {
        var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
        var tracker = new JobIdTracker(retention: TimeSpan.FromHours(1), clock: () => now);
        tracker.TryBegin("a");
        tracker.Finish("a", printed: true);

        now = now.AddMinutes(61);

        Assert.Equal(EnqueueResult.Queued, tracker.TryBegin("a"));
    }

    [Fact]
    public void Oldest_printed_ids_are_dropped_past_capacity()
    {
        var tracker = new JobIdTracker(capacity: 2);
        foreach (var id in new[] { "a", "b", "c" })
        {
            tracker.TryBegin(id);
            tracker.Finish(id, printed: true);
        }

        Assert.Equal(EnqueueResult.Queued, tracker.TryBegin("a"));
        Assert.Equal(EnqueueResult.AlreadyPrinted, tracker.TryBegin("b"));
        Assert.Equal(EnqueueResult.AlreadyPrinted, tracker.TryBegin("c"));
    }
}
