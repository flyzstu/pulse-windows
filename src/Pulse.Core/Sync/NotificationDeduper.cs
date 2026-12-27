namespace Pulse.Core.Sync;

/// <summary>
/// Thread-safe bounded FIFO deduplicator keyed by message ID.
/// Prevents duplicate Toast popups or repeated clipboard writes across WS resumes and catch-up syncs.
/// </summary>
public sealed class NotificationDeduper
{
    private readonly int _capacity;
    private readonly object _gate = new();
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();

    public NotificationDeduper(int capacity = 500)
    {
        _capacity = Math.Max(16, capacity);
    }

    /// <summary>
    /// Returns true if the message ID has NOT been seen before (and marks it as seen).
    /// Returns false if it was already processed.
    /// </summary>
    public bool TryMarkSeen(string messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId))
        {
            return false;
        }

        lock (_gate)
        {
            if (!_seen.Add(messageId))
            {
                return false;
            }

            _order.Enqueue(messageId);
            while (_order.Count > _capacity)
            {
                var oldest = _order.Dequeue();
                _seen.Remove(oldest);
            }

            return true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _seen.Clear();
            _order.Clear();
        }
    }
}
