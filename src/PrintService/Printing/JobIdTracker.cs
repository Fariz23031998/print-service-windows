namespace PrintService.Printing;

public enum EnqueueResult
{
    Queued,
    AlreadyQueued,
    AlreadyPrinted,
}

/// <summary>
/// Remembers job ids that are queued/printing and ids printed recently, so a job the server
/// replays (lost result, reconnect) is not printed twice. Failed ids are forgotten so retries print.
/// </summary>
public sealed class JobIdTracker
{
    private readonly object _gate = new();
    private readonly HashSet<string> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _printed = new(StringComparer.Ordinal);
    private readonly Queue<(string Id, DateTime At)> _printedOrder = new();
    private readonly int _capacity;
    private readonly TimeSpan _retention;
    private readonly Func<DateTime> _clock;

    public JobIdTracker(int capacity = 500, TimeSpan? retention = null, Func<DateTime>? clock = null)
    {
        _capacity = capacity;
        _retention = retention ?? TimeSpan.FromHours(1);
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public EnqueueResult TryBegin(string jobId)
    {
        lock (_gate)
        {
            Prune(_clock());
            if (_printed.ContainsKey(jobId)) return EnqueueResult.AlreadyPrinted;
            return _active.Add(jobId) ? EnqueueResult.Queued : EnqueueResult.AlreadyQueued;
        }
    }

    public void Finish(string jobId, bool printed)
    {
        lock (_gate)
        {
            _active.Remove(jobId);
            if (!printed) return;
            var now = _clock();
            _printed[jobId] = now;
            _printedOrder.Enqueue((jobId, now));
            Prune(now);
        }
    }

    private void Prune(DateTime now)
    {
        while (_printedOrder.Count > 0)
        {
            var (id, at) = _printedOrder.Peek();
            if (_printedOrder.Count <= _capacity && now - at <= _retention) break;
            _printedOrder.Dequeue();
            if (_printed.TryGetValue(id, out var stamped) && stamped == at)
            {
                _printed.Remove(id);
            }
        }
    }
}
