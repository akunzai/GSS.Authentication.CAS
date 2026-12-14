# Sign-out and Single Sign-Out

Two separate things: the user signing out of *this* application, and CAS telling the application that a session
ended somewhere else.

## Sign-out

Signing out of the CAS scheme redirects to the CAS `/logout` endpoint and back to `SignedOutCallbackPath`
(`/signout-callback-cas` by default), which then forwards to the `RedirectUri` you passed to sign-out, or to
`SignedOutRedirectUri` (`/` by default). That `RedirectUri` is followed as given, so check a value that comes
from the request (`Url.IsLocalUrl`) before you pass it.

`OnRedirectToIdentityProviderForSignOut` can rewrite that redirect, or take it over entirely by calling
`HandleResponse()`.

```csharp
options.Events.OnRedirectToIdentityProviderForSignOut = context =>
{
    context.RedirectUri = QueryHelpers.AddQueryString(context.RedirectUri, "locale", "zh_TW");
    return Task.CompletedTask;
};
```

## Single Sign-Out

CAS notifies the application out-of-band when a session ends elsewhere, by POSTing a SAML-like `logoutRequest`
naming the service ticket. `CasSingleLogoutMiddleware` parses it and removes the matching entry from the ticket
store.

For that removal to actually end a signed-in cookie session, the same store must also be the cookie handler's
`SessionStore`, and `SaveTokens` must be on so the service ticket is available to key it by:

```csharp
builder.Services.AddDistributedMemoryCache();   // or AddStackExchangeRedisCache for multiple instances
builder.Services.AddSingleton<ITicketStore, DistributedCacheTicketStore>();
builder.Services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
    .Configure<ITicketStore>((o, t) => o.SessionStore = t);

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie()
    .AddCAS(options =>
    {
        options.CasServerUrlBase = "https://cas.example.org/cas";
        options.SaveTokens = true;
    });
// ...
app.UseCasSingleLogout();
```

Removal takes effect on the very next request presenting the cookie — cookie authentication looks the ticket up
in the store on every request, so there is no polling interval or caching delay to wait out.

Without that wiring, the cookie carries the full encrypted ticket rather than a store key, so cookie
authentication never consults the store at all: removing an entry has no effect on an already-issued cookie,
which stays valid until it expires or is re-issued.

A user who signs in through CAS again on a browser that already has a session keeps that session: ASP.NET Core
renews the existing entry instead of storing a new one. `DistributedCacheTicketStore` then also records the new
service ticket as an alias of the session, so a logout notification for either ticket removes it. This relies on
the entry being keyed by the service ticket, which is what the default `TicketIdFactory` does.

A request that was already running when the notification arrived could otherwise write the session back when it
renews it. The shipped stores (both packages) prevent that: removing a session leaves a marker for five minutes,
and a renewal carrying the same service ticket is dropped. A new sign-in has a new service ticket and is stored
as usual. A custom `ITicketStore` or `IAuthenticationSessionStore` needs its own answer to this.

The OWIN equivalent uses `IAuthenticationSessionStore` and
`DistributedCacheIAuthenticationSessionStore`; see [`owin/OwinSample`](../owin/OwinSample/).

### Restricting who is trusted

The notification carries no signature or authentication of its own — the CAS protocol defines it as "fire and
forget" (§2.3.3). `IsTrustedRequest` is a client-side hardening hook, not a protocol guarantee: it lets you
reject anything that did not come from your CAS server before the ticket store is touched. It defaults to
trusting every request.

```csharp
var trustedAddresses = await Dns.GetHostAddressesAsync(new Uri(casServerUrlBase).Host);
app.UseCasSingleLogout(options: new CasSingleLogoutOptions
{
    IsTrustedRequest = context =>
    {
        var remote = context.Connection.RemoteIpAddress;
        if (remote == null)
            return false;
        // On a dual-stack socket an IPv4 caller shows up as ::ffff:a.b.c.d
        return trustedAddresses.Contains(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote);
    }
});
```

Resolving the addresses once at startup, as above, keeps a DNS lookup off the request path, but it is a
snapshot: resolve again on a timer if the CAS server's address can change. Behind a reverse proxy, configure
forwarded headers so `RemoteIpAddress` is the real client — or check something else entirely.

The middleware looks at every form post the application receives, so it leaves alone any body larger than
1 MB: a logout request is a few hundred bytes.

A request the callback refuses is dropped without an error. The middleware logs it at debug level (verbose on
OWIN) under its own category, so turn that up when Single Sign-Out stops working.

## Testing

The E2E suite checks back-channel Single Sign-Out against Apereo CAS (`e2e/tests/apereo-slo.spec.ts`): it signs in
to the sample, logs out at the CAS server directly, and expects the sample's session to be gone. Only the
`logoutRequest` CAS posts can end it, because the browser still holds the sample's cookie.
