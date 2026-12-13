using System;
using Microsoft.Extensions.Caching.Distributed;

namespace GSS.Authentication.CAS.Owin
{
    /// <summary>
    /// Options for <see cref="DistributedCacheProxyGrantingTicketStore"/>.
    /// </summary>
    public class DistributedCacheProxyGrantingTicketStoreOptions
    {
        /// <summary>
        /// Builds the cache key for a PGTIOU. Defaults to <c>CAS-PGT:{pgtIou}</c>.
        /// </summary>
        public Func<string, string> CacheKeyFactory { get; set; } = pgtIou => $"CAS-PGT:{pgtIou}";

        /// <summary>
        /// How long an entry is kept. Defaults to 60 seconds, absolute: CAS calls the proxy callback just before it
        /// answers the validation request, and the handler removes the entry as soon as it has read it. The expiry
        /// is what clears entries that nobody claims, so keep it short.
        /// </summary>
        public DistributedCacheEntryOptions CacheEntryOptions { get; set; } = new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60)
        };
    }
}
