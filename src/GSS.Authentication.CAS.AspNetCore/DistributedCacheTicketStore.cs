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
    private static readonly byte[] RevokedPrefix = Encoding.UTF8.GetBytes("revoked:");

    // Long enough to outlast a request that was in flight when the session ended.
    private static readonly TimeSpan RevokedLifetime = TimeSpan.FromMinutes(5);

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
        // A logout notification can end the session while a request that already read it is still running. When
        // that request then renews the session (sliding expiration), writing the entry back would undo the logout.
        // RemoveAsync leaves a marker for that. A renewal that meets it is dropped when its service ticket is one
        // the ended session already had; a new sign-in on the same cookie brings a new one and goes ahead.
        // The check and the write are two cache calls, so a notification that lands between them is still lost.
        var current = await _cache.GetAsync(cacheKey).ConfigureAwait(false);
        var revoked = GetRevokedServiceTicket(current);
        if (revoked != null
            && await BelongsToEndedSessionAsync(key, revoked, ticket.Properties.GetServiceTicket())
                .ConfigureAwait(false))
            return;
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
        if (value == null || value.Length == 0 || GetAliasTarget(value) != null
            || GetRevokedServiceTicket(value) != null)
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
            var targetKey = _options.CacheKeyFactory(target);
            await RevokeAsync(targetKey, await _cache.GetAsync(targetKey).ConfigureAwait(false))
                .ConfigureAwait(false);
            await _cache.RemoveAsync(cacheKey).ConfigureAwait(false);
            return;
        }

        await RevokeAsync(cacheKey, value).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether a service ticket was already used by the session that ended under <paramref name="key"/>: the one
    /// the marker names, the session key itself (the first sign-in), or one from a later sign-in on the same
    /// session, which still has an alias pointing at the key.
    /// </summary>
    private async Task<bool> BelongsToEndedSessionAsync(string key, string revoked, string? serviceTicket)
    {
        if (string.IsNullOrEmpty(serviceTicket))
            return false;
        if (string.Equals(serviceTicket, revoked, StringComparison.Ordinal)
            || string.Equals(serviceTicket, key, StringComparison.Ordinal))
            return true;
        var alias = await _cache.GetAsync(_options.CacheKeyFactory(serviceTicket!)).ConfigureAwait(false);
        return alias != null && string.Equals(GetAliasTarget(alias), key, StringComparison.Ordinal);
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