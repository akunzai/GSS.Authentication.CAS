using GSS.Authentication.CAS.Proxy;
using Microsoft.Extensions.Caching.Distributed;

namespace AspNetCoreSample;

/// <summary>
/// Keeps Proxy Granting Tickets in the distributed cache, so the <c>pgtUrl</c> callback and the validation
/// response that follows it can reach different instances of the application. The default
/// <see cref="InMemoryProxyGrantingTicketStore"/> only works within one process.
/// </summary>
public sealed class DistributedCacheProxyGrantingTicketStore : IProxyGrantingTicketStore
{
    // CAS calls the callback just before it answers the validation request, and the handler removes the
    // entry as soon as it has read it, so a minute is plenty. The expiry also clears entries nobody claims.
    private static readonly DistributedCacheEntryOptions EntryOptions = new()
    {
        AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60)
    };

    private readonly IDistributedCache _cache;

    public DistributedCacheProxyGrantingTicketStore(IDistributedCache cache) => _cache = cache;

    public async Task StoreAsync(string proxyGrantingTicketIou, string proxyGrantingTicket,
        CancellationToken cancellationToken = default)
    {
        var key = Key(proxyGrantingTicketIou);
        // Keep the first ticket stored for a PGTIOU. IDistributedCache has no "add if absent", so this check
        // is not atomic; use the cache's own conditional write (for example Redis SET NX) if that matters.
        if (await _cache.GetStringAsync(key, cancellationToken) != null)
            return;
        await _cache.SetStringAsync(key, proxyGrantingTicket, EntryOptions, cancellationToken);
    }

    public Task<string?> GetAsync(string proxyGrantingTicketIou, CancellationToken cancellationToken = default)
        => _cache.GetStringAsync(Key(proxyGrantingTicketIou), cancellationToken);

    public Task RemoveAsync(string proxyGrantingTicketIou, CancellationToken cancellationToken = default)
        => _cache.RemoveAsync(Key(proxyGrantingTicketIou), cancellationToken);

    private static string Key(string proxyGrantingTicketIou) => "CAS-PGT:" + proxyGrantingTicketIou;
}
