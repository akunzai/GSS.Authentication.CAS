# Proxy tickets (CAS 2.0/3.0)

Proxying lets this application call a back-end service *as the signed-in user*, without holding their
credentials. CAS issues a Proxy Granting Ticket (PGT) during ticket validation; the application later exchanges
it for a Proxy Ticket (PT) scoped to one target service.

See CAS Protocol Specification §2.5.4 (`pgtUrl`), §2.6 (`/proxyValidate`) and §2.7 (`/proxy`).

## Requesting a Proxy Granting Ticket

Set `ProxyCallbackPath` and the handler adds `pgtUrl` to its validation request.

```csharp
.AddCAS(options =>
{
    options.CasServerUrlBase = "https://cas.example.org/cas";
    // must be reachable by the CAS server over HTTPS
    options.ProxyCallbackPath = "/proxy-callback-cas";
});
```

Two things arrive separately and have to be correlated:

- the real **PGT** is delivered by CAS in a separate call to `ProxyCallbackPath`
- the **PGTIOU** comes back inside the validation response, and lands on `Assertion.ProxyGrantingTicketIou`

`IProxyGrantingTicketStore` ties them together. The handler stores the PGT when the callback arrives, and as soon
as the validation response names its PGTIOU it reads the PGT back and removes the entry. CAS calls the callback
before it answers the validation request, so the store only has to hold a PGT for that moment.

> [!IMPORTANT]
> CAS will not issue a PGT to a non-HTTPS `pgtUrl`. If the resulting URL is not HTTPS the handler logs a
> warning and CAS silently declines.

## Reading the Proxy Granting Ticket

The handler hands the PGT to the application in two ways:

- `CasCreatingTicketContext.ProxyGrantingTicket`, in the `OnCreatingTicket` event, on every sign-in that got one.
- With `SaveTokens` on, it is also saved with the session and read back with
  `AuthenticationProperties.GetProxyGrantingTicket()`:

```csharp
var result = await HttpContext.AuthenticateAsync();
var proxyGrantingTicket = result.Properties?.GetProxyGrantingTicket();
```

A PGT lets its holder act as the user towards other services. With `SaveTokens` it travels in the authentication
cookie unless the cookie handler has a `SessionStore`
(see [Single Sign-Out](single-sign-out.md)); prefer a session store when you use proxy tickets.

> [!NOTE]
> Up to 6.0.x the application had to look the PGT up in the store itself. The handler now removes the entry
> once it has read it, so a later `ProxyGrantingTicketStore.GetAsync` returns `null`: read the PGT from the
> context or the saved tokens instead.

## The Proxy Granting Ticket store

Anyone who can reach the application can call `ProxyCallbackPath`; CAS does not sign the call. The handler
therefore accepts only a `GET`, ignores a `pgtId` or `pgtIou` longer than 1024 characters, and the default
`InMemoryProxyGrantingTicketStore`:

- keeps an entry for 60 seconds,
- holds at most about 10,000 entries and drops new ones while it is full,
- keeps the first PGT stored for a PGTIOU and ignores a later one.

Both limits can be changed: `new InMemoryProxyGrantingTicketStore(TimeSpan.FromSeconds(30), 1_000)`.

These limits bound memory; they do not authenticate the caller. Someone who floods the callback can keep the
store full, and sign-ins during that time get no PGT (the handler logs it and signs the user in without one).
Rate-limit `ProxyCallbackPath`, or allow only the CAS server to reach it, at the reverse proxy.

### Multiple instances

The default store lives in one process. Behind a load balancer the callback and the validation response can
reach different instances, and the handler then logs that it found no PGT for the PGTIOU. Share the store
through a distributed cache instead:

```csharp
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
```

Register it and point the CAS options at it:

```csharp
builder.Services.AddStackExchangeRedisCache(options => options.Configuration = "...");
builder.Services.AddSingleton<IProxyGrantingTicketStore, DistributedCacheProxyGrantingTicketStore>();
builder.Services.AddOptions<CasAuthenticationOptions>(CasDefaults.AuthenticationType)
    .Configure<IProxyGrantingTicketStore>((options, store) => options.ProxyGrantingTicketStore = store);
```

This example has no entry cap of its own: the 60-second expiry and the cache server's memory policy bound it.
Give the cache a memory limit, or rate-limit `ProxyCallbackPath` at the proxy, if the callback is reachable from
untrusted networks.

## Getting a Proxy Ticket

```csharp
var provider = new CasProxyTicketProvider(options);
var proxyTicket = await provider.GetProxyTicketAsync(proxyGrantingTicket, "https://backend.example.org/api");
```

Pass the ticket to the target service as the `ticket` query parameter, exactly as CAS would.

## Validating an incoming Proxy Ticket

A service receiving a PT validates it against a proxy endpoint rather than the plain service endpoint:

| Validator | Endpoint |
| --------- | -------- |
| `Cas20ProxyTicketValidator` | `/proxyValidate` |
| `Cas30ProxyTicketValidator` | `/p3/proxyValidate` |

```csharp
options.ServiceTicketValidator = new Cas30ProxyTicketValidator(options);
```

With `Renew` set, the validation request carries `renew=true` here as well, so CAS rejects proxy tickets: a proxy
ticket is never issued from primary credentials. Leave `Renew` off on a service that accepts them.

`Assertion.Proxies` then carries the chain of proxying services, most-recently-visited first. Check it if the
service should only accept calls proxied through known intermediaries.

## Testing

The Keycloak CAS protocol extension used by this repository's E2E suite does not implement proxy tickets, so
`/proxy` and `/proxyValidate` are covered by unit tests only. Verify against a real Apereo CAS server before
relying on this in production.
