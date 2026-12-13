using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace GSS.Authentication.CAS.Proxy
{
    /// <summary>
    /// Default, single-process <see cref="IProxyGrantingTicketStore"/>. Register a distributed implementation
    /// for multi-instance deployments, since the PGTIOU callback and the validation response that references it
    /// may land on different instances.
    /// </summary>
    /// <remarks>
    /// The store only has to hold a Proxy Granting Ticket between the <c>pgtUrl</c> callback and the validation
    /// response that follows it, so entries expire after a short time and the number of entries is capped. Anyone
    /// can call the callback, and without these limits each call would stay in memory for the life of the process.
    /// </remarks>
    public class InMemoryProxyGrantingTicketStore : IProxyGrantingTicketStore
    {
        private static readonly TimeSpan MaxTimeToLive = TimeSpan.FromDays(1);
        private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(1);

        private readonly ConcurrentDictionary<string, Entry> _tickets = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly TimeSpan _timeToLive;
        private readonly int _maxEntries;
        private long _nextSweepTicks;

        /// <summary>
        /// Creates a store that keeps an entry for 60 seconds and holds at most 10,000 entries.
        /// </summary>
        public InMemoryProxyGrantingTicketStore() : this(TimeSpan.FromSeconds(60), 10_000)
        {
        }

        /// <summary>
        /// Creates a store with the given limits.
        /// </summary>
        /// <param name="timeToLive">How long an entry is kept after it is stored; at most one day.</param>
        /// <param name="maxEntries">
        /// The most entries held at once, approximately: concurrent callers can exceed it by a few. When the store
        /// is full, new entries are dropped.
        /// </param>
        public InMemoryProxyGrantingTicketStore(TimeSpan timeToLive, int maxEntries)
        {
            if (timeToLive <= TimeSpan.Zero || timeToLive > MaxTimeToLive)
                throw new ArgumentOutOfRangeException(nameof(timeToLive));
            if (maxEntries <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxEntries));
            _timeToLive = timeToLive;
            _maxEntries = maxEntries;
        }

        /// <inheritdoc />
        /// <remarks>
        /// The first ticket stored for a PGTIOU wins: a later call with the same PGTIOU does not replace it. The
        /// call is ignored when the store is full.
        /// </remarks>
        public Task StoreAsync(string proxyGrantingTicketIou, string proxyGrantingTicket,
            CancellationToken cancellationToken = default)
        {
            var now = _clock.Elapsed;
            if (_tickets.TryGetValue(proxyGrantingTicketIou, out var existing))
            {
                if (existing.ExpiresAt > now)
                    return Task.CompletedTask;
                Remove(proxyGrantingTicketIou, existing);
            }

            if (_tickets.Count >= _maxEntries)
            {
                // A caller that keeps the store full must not make every call walk all entries: look for expired
                // ones at most once per interval, and drop the new entry in between.
                var nextSweep = Interlocked.Read(ref _nextSweepTicks);
                if (now.Ticks < nextSweep
                    || Interlocked.CompareExchange(ref _nextSweepTicks, (now + SweepInterval).Ticks, nextSweep) != nextSweep)
                {
                    return Task.CompletedTask;
                }

                foreach (var pair in _tickets)
                {
                    if (pair.Value.ExpiresAt <= now)
                        Remove(pair.Key, pair.Value);
                }

                if (_tickets.Count >= _maxEntries)
                    return Task.CompletedTask;
            }

            _tickets.TryAdd(proxyGrantingTicketIou, new Entry(proxyGrantingTicket, now + _timeToLive));
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<string?> GetAsync(string proxyGrantingTicketIou, CancellationToken cancellationToken = default)
        {
            if (!_tickets.TryGetValue(proxyGrantingTicketIou, out var entry))
                return Task.FromResult<string?>(null);
            if (entry.ExpiresAt > _clock.Elapsed)
                return Task.FromResult<string?>(entry.Ticket);
            Remove(proxyGrantingTicketIou, entry);
            return Task.FromResult<string?>(null);
        }

        /// <inheritdoc />
        public Task RemoveAsync(string proxyGrantingTicketIou, CancellationToken cancellationToken = default)
        {
            _tickets.TryRemove(proxyGrantingTicketIou, out _);
            return Task.CompletedTask;
        }

        // Removes the entry only if it is still the one that was read, so a newer entry under the same key stays.
        // This compares entries by reference: Entry must not override Equals.
        private void Remove(string key, Entry entry)
        {
            ((ICollection<KeyValuePair<string, Entry>>)_tickets).Remove(new KeyValuePair<string, Entry>(key, entry));
        }

        private sealed class Entry
        {
            public Entry(string ticket, TimeSpan expiresAt)
            {
                Ticket = ticket;
                ExpiresAt = expiresAt;
            }

            public string Ticket { get; }

            public TimeSpan ExpiresAt { get; }
        }
    }
}
