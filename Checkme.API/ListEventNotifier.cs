using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Checkme.API;

/// <summary>
/// In-process fan-out of new list versions to event-stream subscribers, keyed by list id (api-v2.md
/// <c>GET /lists/{listId}/events</c>, PLAN.md D6). One subscription per connection.
/// <see cref="Publish"/> never blocks and never throws: each subscriber has a one-slot mailbox that keeps
/// only the newest version, so a slow, stalled or broken subscriber cannot hold up or fail a write.
/// </summary>
public sealed class ListEventNotifier(ILogger<ListEventNotifier> logger)
{
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<Subscription, byte>> _subscribers = new();

    /// <summary>
    /// Registers a subscriber for <paramref name="listId"/>. Dispose the result to remove it. Null when
    /// <paramref name="client"/> has <paramref name="most"/> subscriptions to this list already.
    /// </summary>
    public Subscription? Subscribe(Guid listId, string client = "", int most = int.MaxValue)
    {
        var subscription = new Subscription(this, listId, client);
        // Retry if Remove dropped this set between GetOrAdd and the lock: a dropped set is never reused.
        while (true)
        {
            var set = _subscribers.GetOrAdd(listId, _ => new ConcurrentDictionary<Subscription, byte>());
            lock (set)
            {
                if (_subscribers.TryGetValue(listId, out var current) && ReferenceEquals(current, set))
                {
                    if (set.Keys.Count(other => other.Client == client) >= most)
                    {
                        return null; // the set is not empty, so whoever is in it removes it
                    }

                    set[subscription] = 0;
                    return subscription;
                }
            }
        }
    }

    /// <summary>Tells every subscriber of <paramref name="listId"/> that the list is now at <paramref name="version"/>.</summary>
    public void Publish(Guid listId, int version)
    {
        if (!_subscribers.TryGetValue(listId, out var set))
        {
            return;
        }

        foreach (var subscription in set.Keys)
        {
            try
            {
                subscription.Offer(version);
            }
            catch (Exception ex)
            {
                // Defensive: a subscriber must never affect the write that published.
                logger.LogWarning(ex, "Dropping a version event for a list subscriber.");
            }
        }
    }

    /// <summary>Number of open subscriptions for <paramref name="listId"/>.</summary>
    public int SubscriberCount(Guid listId) =>
        _subscribers.TryGetValue(listId, out var set) ? set.Count : 0;

    private void Remove(Subscription subscription)
    {
        if (!_subscribers.TryGetValue(subscription.ListId, out var set))
        {
            return;
        }

        lock (set)
        {
            set.TryRemove(subscription, out _);
            if (set.IsEmpty)
            {
                // Drop the empty set so the dictionary does not grow with every list ever watched.
                _subscribers.TryRemove(new KeyValuePair<Guid, ConcurrentDictionary<Subscription, byte>>(subscription.ListId, set));
            }
        }
    }

    /// <summary>One connection's subscription: a mailbox holding the newest unread version.</summary>
    public sealed class Subscription : IDisposable
    {
        private readonly ListEventNotifier _owner;
        private readonly Channel<int> _versions = Channel.CreateBounded<int>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        private int _disposed;

        internal Subscription(ListEventNotifier owner, Guid listId, string client)
        {
            _owner = owner;
            ListId = listId;
            Client = client;
        }

        public Guid ListId { get; }

        /// <summary>Whose connection it is, as the rate limit tells clients apart.</summary>
        internal string Client { get; }

        /// <summary>Versions published since the last read; only the newest is kept.</summary>
        public ChannelReader<int> Versions => _versions.Reader;

        internal void Offer(int version) => _versions.Writer.TryWrite(version);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.Remove(this);
                _versions.Writer.TryComplete();
            }
        }
    }
}
