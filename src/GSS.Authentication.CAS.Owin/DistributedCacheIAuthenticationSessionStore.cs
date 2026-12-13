using System;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using GSS.Authentication.CAS.Owin.Internal;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;
using Microsoft.Owin.Security;
using Microsoft.Owin.Security.Cookies;

namespace GSS.Authentication.CAS.Owin
{
    public class DistributedCacheIAuthenticationSessionStore : IAuthenticationSessionStore
    {
        private static readonly byte[] RevokedPrefix = Encoding.UTF8.GetBytes("revoked:");

        // Long enough to outlast a request that was in flight when the session ended.
        private static readonly TimeSpan RevokedLifetime = TimeSpan.FromMinutes(5);

        private readonly IDistributedCache _cache;
        private readonly DistributedCacheIAuthenticationSessionStoreOptions _options;

        public DistributedCacheIAuthenticationSessionStore(IDistributedCache cache,
            IOptions<DistributedCacheIAuthenticationSessionStoreOptions> options)
        {
            _cache = cache;
            _options = options.Value;
        }

        public async Task<string> StoreAsync(AuthenticationTicket ticket)
        {
            var id = _options.TicketIdFactory(ticket);
            var cacheKey = _options.CacheKeyFactory(id);
            var holder = new AuthenticationTicketHolder(ticket);
            var value = JsonSerializer.SerializeToUtf8Bytes(holder, _options.SerializerOptions);
            var cacheOptions = CloneCacheOptions(ticket.Properties.ExpiresUtc);
            await _cache.SetAsync(cacheKey, value, cacheOptions).ConfigureAwait(false);
            return id;
        }

        public async Task RenewAsync(string key, AuthenticationTicket ticket)
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentNullException(nameof(key));
            var cacheKey = _options.CacheKeyFactory(key);
            // A logout notification can end the session while a request that already read it is still running. When
            // that request then renews the session (sliding expiration), writing the entry back would undo the logout.
            // The marker left by RemoveAsync names the service ticket of the ended session: the same ticket is that late
            // request, a different one is a new sign-in on the same cookie and goes ahead.
            // The check and the write are two cache calls, so a notification that lands between them is still lost.
            var current = await _cache.GetAsync(cacheKey).ConfigureAwait(false);
            var revoked = GetRevokedServiceTicket(current);
            if (revoked != null && string.Equals(revoked, ticket.Properties.GetServiceTicket(), StringComparison.Ordinal))
                return;
            var holder = new AuthenticationTicketHolder(ticket);
            var value = JsonSerializer.SerializeToUtf8Bytes(holder, _options.SerializerOptions);
            var cacheOptions = CloneCacheOptions(ticket.Properties.ExpiresUtc);
            await _cache.SetAsync(cacheKey, value, cacheOptions).ConfigureAwait(false);
        }

        public async Task<AuthenticationTicket?> RetrieveAsync(string key)
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentNullException(nameof(key));
            var cacheKey = _options.CacheKeyFactory(key);
            var value = await _cache.GetAsync(cacheKey).ConfigureAwait(false);
            if (value == null || value.Length == 0 || GetRevokedServiceTicket(value) != null)
                return null;
            var holder =
                JsonSerializer.Deserialize<AuthenticationTicketHolder>(new ReadOnlySpan<byte>(value),
                    _options.SerializerOptions);
            return (AuthenticationTicket)holder;
        }

        public async Task RemoveAsync(string key)
        {
            if (string.IsNullOrEmpty(key))
                throw new ArgumentNullException(nameof(key));
            var cacheKey = _options.CacheKeyFactory(key);
            await RevokeAsync(cacheKey, await _cache.GetAsync(cacheKey).ConfigureAwait(false))
                .ConfigureAwait(false);
        }

        /// <summary>
        /// Ends the session stored under <paramref name="cacheKey"/>. A session that carries a CAS service ticket
        /// leaves a short-lived marker naming it, so that a request which read the session before it ended cannot
        /// write it back through <see cref="RenewAsync"/>.
        /// </summary>
        private async Task RevokeAsync(string cacheKey, byte[]? value)
        {
            if (GetRevokedServiceTicket(value) != null)
                return;
            var serviceTicket = value == null || value.Length == 0 ? null : ReadServiceTicket(value);
            if (string.IsNullOrEmpty(serviceTicket))
            {
                await _cache.RemoveAsync(cacheKey).ConfigureAwait(false);
                return;
            }

            var marker = new byte[RevokedPrefix.Length + Encoding.UTF8.GetByteCount(serviceTicket)];
            RevokedPrefix.CopyTo(marker, 0);
            Encoding.UTF8.GetBytes(serviceTicket, 0, serviceTicket!.Length, marker, RevokedPrefix.Length);
            await _cache.SetAsync(cacheKey, marker,
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = RevokedLifetime }).ConfigureAwait(false);
        }

        private string? ReadServiceTicket(byte[] value)
        {
            try
            {
                var holder = JsonSerializer.Deserialize<AuthenticationTicketHolder>(new ReadOnlySpan<byte>(value),
                    _options.SerializerOptions);
                return ((AuthenticationTicket)holder).Properties.GetServiceTicket();
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException
                                          or NotSupportedException)
            {
                // Not a ticket this store can read (incomplete, or written by something else): remove it without a
                // marker. Removing an entry must not fail because of what the entry holds.
                return null;
            }
        }

        /// <summary>
        /// Returns the service ticket a revocation marker names, or null when the value is something else.
        /// </summary>
        private static string? GetRevokedServiceTicket(byte[]? value)
        {
            if (value == null || value.Length <= RevokedPrefix.Length || !StartsWith(value, RevokedPrefix))
                return null;
            return Encoding.UTF8.GetString(value, RevokedPrefix.Length, value.Length - RevokedPrefix.Length);
        }

        private static bool StartsWith(byte[] value, byte[] prefix)
        {
            for (var i = 0; i < prefix.Length; i++)
            {
                if (value[i] != prefix[i])
                    return false;
            }

            return true;
        }

        private DistributedCacheEntryOptions CloneCacheOptions(DateTimeOffset? expiresUtc)
        {
            return new DistributedCacheEntryOptions
            {
                AbsoluteExpiration = expiresUtc ?? _options.CacheEntryOptions.AbsoluteExpiration,
                AbsoluteExpirationRelativeToNow = _options.CacheEntryOptions.AbsoluteExpirationRelativeToNow,
                SlidingExpiration = _options.CacheEntryOptions.SlidingExpiration,
            };
        }
    }
}