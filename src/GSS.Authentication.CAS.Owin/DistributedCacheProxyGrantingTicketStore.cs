using System;
using System.Threading;
using System.Threading.Tasks;
using GSS.Authentication.CAS.Proxy;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;

namespace GSS.Authentication.CAS.Owin
{
    /// <summary>
    /// Keeps Proxy Granting Tickets in an <see cref="IDistributedCache"/>, so the <c>pgtUrl</c> callback and the
    /// validation response that follows it can reach different instances of the application. The default
    /// <see cref="InMemoryProxyGrantingTicketStore"/> only works within one process.
    /// </summary>
    /// <remarks>
    /// The first ticket stored for a PGTIOU is kept. <see cref="IDistributedCache"/> has no "add if absent", so that
    /// check is not atomic; implement <see cref="IProxyGrantingTicketStore"/> over the cache's own conditional write
    /// (for example Redis <c>SET NX</c>) when that matters. Unlike the in-memory store this one has no entry cap:
    /// the expiry in <see cref="DistributedCacheProxyGrantingTicketStoreOptions.CacheEntryOptions"/> and the cache
    /// server's memory policy bound it.
    /// </remarks>
    public class DistributedCacheProxyGrantingTicketStore : IProxyGrantingTicketStore
    {
        private readonly IDistributedCache _cache;
        private readonly DistributedCacheProxyGrantingTicketStoreOptions _options;

        public DistributedCacheProxyGrantingTicketStore(IDistributedCache cache,
            IOptions<DistributedCacheProxyGrantingTicketStoreOptions> options)
        {
            _cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        }

        /// <inheritdoc />
        public async Task StoreAsync(string proxyGrantingTicketIou, string proxyGrantingTicket,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(proxyGrantingTicketIou))
                throw new ArgumentNullException(nameof(proxyGrantingTicketIou));
            if (string.IsNullOrEmpty(proxyGrantingTicket))
                throw new ArgumentNullException(nameof(proxyGrantingTicket));
            var cacheKey = _options.CacheKeyFactory(proxyGrantingTicketIou);
            var existing = await _cache.GetStringAsync(cacheKey, cancellationToken).ConfigureAwait(false);
            if (existing != null)
                return;
            await _cache.SetStringAsync(cacheKey, proxyGrantingTicket, _options.CacheEntryOptions, cancellationToken)
                .ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<string?> GetAsync(string proxyGrantingTicketIou, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(proxyGrantingTicketIou))
                throw new ArgumentNullException(nameof(proxyGrantingTicketIou));
            return _cache.GetStringAsync(_options.CacheKeyFactory(proxyGrantingTicketIou), cancellationToken);
        }

        /// <inheritdoc />
        public Task RemoveAsync(string proxyGrantingTicketIou, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(proxyGrantingTicketIou))
                throw new ArgumentNullException(nameof(proxyGrantingTicketIou));
            return _cache.RemoveAsync(_options.CacheKeyFactory(proxyGrantingTicketIou), cancellationToken);
        }
    }
}
