using System;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using GSS.Authentication.CAS.AspNetCore.Internal;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;

namespace GSS.Authentication.CAS.AspNetCore;

public class DistributedCacheTicketStore : ITicketStore
{
    // Marks an alias entry. Not valid JSON, so it can never be mistaken for a serialized ticket.
    private static readonly byte[] AliasPrefix = Encoding.UTF8.GetBytes("alias:");

    private readonly IDistributedCache _cache;
    private readonly DistributedCacheTicketStoreOptions _options;

    public DistributedCacheTicketStore(IDistributedCache cache, IOptions<DistributedCacheTicketStoreOptions> options)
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
        await _cache.RemoveAsync(cacheKey).ConfigureAwait(false);
        var holder = new AuthenticationTicketHolder(ticket);
        var value = JsonSerializer.SerializeToUtf8Bytes(holder, _options.SerializerOptions);
        var cacheOptions = CloneCacheOptions(ticket.Properties.ExpiresUtc);
        await _cache.SetAsync(cacheKey, value, cacheOptions).ConfigureAwait(false);

        // A second CAS sign-in on a browser that already has a session reaches this method, not StoreAsync: the
        // cookie handler keeps its session key and only renews the entry. The session is then still stored under
        // the first service ticket, while CAS names the new one in its logout notification. Point the new service
        // ticket at the existing key so that notification still finds the session.
        // https://github.com/dotnet/aspnetcore/issues/22135
        var serviceTicket = ticket.Properties.GetServiceTicket();
        if (!string.IsNullOrEmpty(serviceTicket) && !string.Equals(serviceTicket, key, StringComparison.Ordinal))
        {
            var aliasKey = _options.CacheKeyFactory(serviceTicket!);
            var existing = await _cache.GetAsync(aliasKey).ConfigureAwait(false);
            // Never replace a stored ticket with an alias.
            if (existing == null || existing.Length == 0 || GetAliasTarget(existing) != null)
            {
                // The alias is only read when a logout notification arrives, so a sliding expiration would let it
                // lapse while the session, read on every request, lives on. Keep it for the absolute lifetime.
                if (cacheOptions.AbsoluteExpiration != null || cacheOptions.AbsoluteExpirationRelativeToNow != null)
                {
                    cacheOptions.SlidingExpiration = null;
                }

                var alias = new byte[AliasPrefix.Length + Encoding.UTF8.GetByteCount(key)];
                AliasPrefix.CopyTo(alias, 0);
                Encoding.UTF8.GetBytes(key, 0, key.Length, alias, AliasPrefix.Length);
                await _cache.SetAsync(aliasKey, alias, cacheOptions).ConfigureAwait(false);
            }
        }
    }

    public async Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        if (string.IsNullOrEmpty(key))
            throw new ArgumentNullException(nameof(key));
        var cacheKey = _options.CacheKeyFactory(key);
        var value = await _cache.GetAsync(cacheKey).ConfigureAwait(false);
        if (value == null || value.Length == 0 || GetAliasTarget(value) != null)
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
        var value = await _cache.GetAsync(cacheKey).ConfigureAwait(false);
        var target = value == null ? null : GetAliasTarget(value);
        if (target != null)
        {
            await _cache.RemoveAsync(_options.CacheKeyFactory(target)).ConfigureAwait(false);
        }

        await _cache.RemoveAsync(cacheKey).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns the session key an alias entry points to, or null when the value is a serialized ticket.
    /// </summary>
    private static string? GetAliasTarget(byte[] value)
    {
        if (value.Length <= AliasPrefix.Length || !value.AsSpan().StartsWith(AliasPrefix))
            return null;
        return Encoding.UTF8.GetString(value, AliasPrefix.Length, value.Length - AliasPrefix.Length);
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