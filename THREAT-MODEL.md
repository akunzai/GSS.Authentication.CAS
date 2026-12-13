# Threat model: GSS.Authentication.CAS

<!-- threat-model-format: 1 -->

## System

A CAS 1.0/2.0/3.0 client library, shipped as three NuGet packages (`GSS.Authentication.CAS.Core`, `.AspNetCore`,
`.Owin`). A host web application registers the middleware; the library redirects browsers to a CAS server,
validates the returned service ticket over a back-channel HTTP call, and hands the resulting principal to the
host's cookie authentication. It also handles CAS back-channel Single Sign-Out and proxy tickets (PGT/PT).
The host application's developer operates it; the library has no deployment of its own.
Only `src/**` ships. `samples/**`, `owin/OwinSample/**`, `test/**`, `owin/*.Tests/**`, `e2e/**` and
`.devcontainer/**` do not ship; samples are reference code that users copy.

## Principals

- P1 Remote client: any unauthenticated party that can send HTTP requests to the host application (internet-facing).
  Controls: the whole request — path, query (`ticket`, `state`, `pgtId`, `pgtIou`), cookies, `Host` and
  forwarded headers as far as the host's proxy passes them, and the POST form field `logoutRequest`.
  Trusted for: nothing.
- P2 CAS user: a person with an account on the CAS server. Controls: what P1 controls, plus a valid service ticket
  for their own account and whatever profile attributes the CAS server lets them edit. Trusted for: their
  own session only.
- P3 Contributor: anyone who opens a pull request, including from a fork. Controls: the files of the pull request.
  Trusted for: nothing until a maintainer merges.
- P4 CAS server: the server at `CasServerUrlBase`. Controls: the validation response body and content type, the
  `/proxy` response, the PGT callback, and Single Sign-Out notifications. Trusted for: asserting the identity,
  attributes and proxy chain of a ticket. Reached over HTTPS with default certificate validation.
- P5 Application developer / operator: owns the host application. Controls: all options (`CasServerUrlBase`,
  callback paths, `ServiceUrlBase`, `SaveTokens`, `Renew`/`Gateway`/`Method`/`Locale`), event callbacks, the ticket
  and PGT stores, `IsTrustedRequest`, the data-protection keys, and the `CAS:ProtocolVersion` configuration value.
  Trusted for: everything.

## Assets

- A1 Authenticated session: the identity and claims the host application issues after ticket validation. An
  attacker who forges or redirects it acts as another user.
- A2 Session-store entries: tickets held in `IDistributedCache`, keyed by the CAS service ticket. Removing one ends
  a session; reading one discloses claims.
- A3 Proxy Granting Tickets and Proxy Tickets: let the holder call back-end services as the user.
- A4 Redirect targets: the `RedirectUri` carried in the protected `state`. Control over it is an open redirect
  under the host application's origin.
- A5 Availability of the host application's request pipeline.
- A6 Published packages: the NuGet packages and GitHub releases built by `.github/workflows/release.yml`.

## Wanted

- W1 A client signs in as another user, or without a ticket that the CAS server validated for this service.
  Where: S1, S2. Why: defeats the only purpose of the library.
- W2 A ticket or callback of one browser session completes sign-in in another (login CSRF, session fixation,
  replay of a `state`). Where: S1. Why: victim acts inside an attacker's account or the reverse.
- W3 A client chooses the target of a redirect issued by the handler after sign-in or sign-out. Where: S1.
  Why: phishing from the host's origin.
- W4 A validation or proxy response is read in a way that changes the principal name, attributes or proxy chain
  from what the CAS server asserted (wrapping, duplicate elements, namespace or content-type confusion).
  Where: S2. Why: claim injection.
- W5 A session that the documented Single Sign-Out wiring should end stays accepted, or a store entry is reachable
  under a key another party can choose. Where: S3, S4. Why: logout that does not log out.
- W6 A Proxy Granting Ticket is stored, overwritten, or returned for a party other than the user it was issued
  for. Where: S5. Why: A3.
- W7 One unauthenticated request, or a small number, exhausts memory or CPU in the host (XML/JSON parsing,
  unbounded store growth, unbounded response size). Where: S2, S3, S5. Why: A5.
- W8 A pull request from a fork reads a repository secret or changes what a release publishes. Where: S6.
  Why: A6.

## Not wanted

- N1 A forged `logoutRequest` ends a session when the application left `IsTrustedRequest` at its default and the
  sender already knows that session's service ticket. Only this case: a genuine notification that is dropped, a
  parser weakness, or any effect beyond removing that one entry is still wanted (W5, W7).
  Reason: accepted risk; the CAS protocol gives the notification no authentication, and the default is documented.
  Source: `docs/single-sign-out.md` "Restricting who is trusted"; `CasSingleLogoutOptions.IsTrustedRequest` remarks.

## Validation

- V1 A finding names the HTTP request (or CAS response), the principal that sends it, and the path through
  `src/**` to the effect, with file and line for each step.
- V2 A finding that needs an option, callback, or store that only P5 sets counts only when the default value or a
  usage shown in `docs/**` or `README.md` produces it.
- V3 A denial of service counts only when P1 causes it without authentication, or P4 causes it within the
  size and time limits the back-channel already enforces.
- V4 Behaviour claims can be checked with a unit test beside the gold-standard tests
  (`test/GSS.Authentication.CAS.Core.Tests/Cas20ServiceTicketValidationTests.cs`,
  `test/GSS.Authentication.CAS.AspNetCore.Tests/CasAuthenticationMiddlewareTests.cs`); the gate is
  `dotnet test --ignore-exit-code 8` (`docs/agents/verification.md`).

## Surfaces

### S1 Sign-in, sign-out and callback handling

- paths: `src/GSS.Authentication.CAS.AspNetCore/CasAuthenticationHandler.cs`,
  `src/GSS.Authentication.CAS.AspNetCore/CasAuthenticationOptions.cs`,
  `src/GSS.Authentication.CAS.AspNetCore/CasPostConfigureOptions.cs`,
  `src/GSS.Authentication.CAS.AspNetCore/CasExtensions.cs`,
  `src/GSS.Authentication.CAS.AspNetCore/Events/*.cs`,
  `src/GSS.Authentication.CAS.Owin/CasAuthenticationHandler.cs`,
  `src/GSS.Authentication.CAS.Owin/CasAuthenticationMiddleware.cs`,
  `src/GSS.Authentication.CAS.Owin/CasAuthenticationOptions.cs`,
  `src/GSS.Authentication.CAS.Owin/CasAuthenticationExtensions.cs`,
  `src/GSS.Authentication.CAS.Owin/Events/*.cs`
- reached by: P1, P2
- input: query parameters `ticket` and `state`, the correlation cookie, the request scheme/host/path base used to
  build the `service` URL, and the request path matched against the callback paths.
- invariants:
  - I1 The `state` query value is unprotected with the data-protection-backed `StateDataFormat` before any field
    of it is used, and a missing or invalid `state` fails the callback. Enforced:
    `src/GSS.Authentication.CAS.AspNetCore/CasAuthenticationHandler.cs` `HandleRemoteAuthenticateAsync`;
    `src/GSS.Authentication.CAS.Owin/CasAuthenticationHandler.cs` `AuthenticateCoreAsync`.
  - I2 The correlation id in `state` is checked against the correlation cookie before the ticket is sent for
    validation. Enforced: same two methods, `ValidateCorrelationId`.
  - I3 The `service` value sent for validation is rebuilt from the callback path and the same `state`, never taken
    from a query parameter. Its scheme and host come from `ServiceUrlBase` when set,
    otherwise from the request. Enforced: same two methods, `BuildServiceUri` (ASP.NET Core) and
    `BuildRedirectUri` (OWIN).
  - I4 A redirect after sign-out goes only to the `RedirectUri` of an unprotected `state` that was issued for
    sign-out, or to the configured `SignedOutRedirectUri`. Enforced: `HandleSignOutCallbackAsync` in both
    handlers, which requires the purpose entry the sign-out path adds. The `RedirectUri` itself is whatever the
    application passed to sign-out; the handler does not restrict it to local URLs.
    When the application passes none, both handlers use the current path and query, without the host, and
    reduce leading slashes and backslashes to one slash: a browser reads a `Location` that starts with `//` or
    `/\` as a URL on another host. Enforced: `BuildCurrentUri` in both handlers.
  - I5 No identity is signed in unless the validator returned a non-null principal. Enforced:
    `HandleRemoteAuthenticateAsync` (ASP.NET Core); `AuthenticateCoreAsync` and `InvokeReturnPathAsync` (OWIN).
- sinks: sign-in of the returned identity; `Response.Redirect`; the back-channel validation request.

### S2 Ticket validation and response parsing

- paths: `src/GSS.Authentication.CAS.Core/Validation/*.cs`, `src/GSS.Authentication.CAS.Core/Security/*.cs`,
  `src/GSS.Authentication.CAS.Core/*.cs`
- reached by: P1 and P2 (the `ticket` value), P4 (the response)
- input: the ticket string placed into the validation URL; the response body and media type from the CAS server.
- invariants:
  - I6 `ticket`, `service` and `pgtUrl` are each escaped with `Uri.EscapeDataString` before they enter the
    validation URL. Enforced: `src/GSS.Authentication.CAS.Core/Validation/CasServiceTicketValidator.cs`
    `ValidateAsync`.
  - I7 A CAS 2.0/3.0 response yields a principal only from an `authenticationSuccess` element with a non-blank
    `user`; an `authenticationFailure` throws. Enforced:
    `src/GSS.Authentication.CAS.Core/Validation/Cas20ServiceTicketValidator.cs` `BuildPrincipal`,
    `BuildPrincipalFromJson`.
  - I8 A CAS 1.0 response yields a principal only when its first line is exactly `yes`. Enforced:
    `src/GSS.Authentication.CAS.Core/Validation/Cas10ServiceTicketValidator.cs` `BuildPrincipal`.
  - I9 A non-success HTTP status from the CAS server never yields a principal. Enforced:
    `CasServiceTicketValidator.cs` `ValidateAsync`.
  - I10 On ASP.NET Core the default back-channel client buffers at most 10 MB and applies `BackchannelTimeout`.
    A validator or `CasProxyTicketProvider` built without a client gets one with the same 10 MB limit and a
    60-second timeout. Text from a CAS response is cut to one bounded line before it goes into an exception
    message, and the message for a non-2xx validation answer names neither the ticket nor the service.
    Enforced: `src/GSS.Authentication.CAS.AspNetCore/CasPostConfigureOptions.cs` `PostConfigure`.
- sinks: construction of `Assertion` / `CasPrincipal`; XML and JSON parsing; exception messages that reach logs.

### S3 Single Sign-Out notification

- paths: `src/GSS.Authentication.CAS.AspNetCore/CasSingleLogout*.cs`,
  `src/GSS.Authentication.CAS.Owin/CasSingleLogout*.cs`
- reached by: P1, P4
- input: any POST to any path of the host with media type `application/x-www-form-urlencoded`
  (parameters such as `charset` are ignored); the form field
  `logoutRequest` (XML).
- invariants:
  - I11 The request body is read only for a POST with the form content type for which `IsTrustedRequest` returned
    true. Enforced: `CasSingleLogoutMiddleware.cs` `Invoke` in both packages.
  - I12 The only store operation the notification can cause is `RemoveAsync` of the `SessionIndex` text; a
    malformed document removes nothing. Enforced: `CasSingleLogoutMiddleware.cs` `Invoke`,
    `ExtractServiceTicketFromLogoutRequest`.
    The document is parsed with DTDs prohibited, and a form body above 1 MB is not read: by declared length on
    both stacks, and on OWIN also by a bounded read-ahead when no length is declared. On ASP.NET Core a body
    without a declared length is not checked: the server's request body limit and the application's
    `FormOptions` are its only bounds.
- sinks: `XDocument.Load` over an `XmlReader` that prohibits DTDs; session-store `RemoveAsync`.

### S4 Session ticket store

- paths: `src/GSS.Authentication.CAS.AspNetCore/DistributedCacheTicketStore*.cs`,
  `src/GSS.Authentication.CAS.AspNetCore/ServiceTicketPropertiesExtensions.cs`,
  `src/GSS.Authentication.CAS.AspNetCore/Internal/*.cs`,
  `src/GSS.Authentication.CAS.Owin/DistributedCacheIAuthenticationSessionStore*.cs`,
  `src/GSS.Authentication.CAS.Owin/AuthenticationSessionStoreExtensions.cs`,
  `src/GSS.Authentication.CAS.Owin/Internal/*.cs`
- reached by: P2 (through the cookie handler), P4 (through S3)
- input: the store key carried in the session cookie; the service ticket in the authentication properties; the
  serialized ticket read back from the cache.
- invariants:
  - I13 With `SaveTokens` on, `StoreAsync` stores a ticket under its CAS service ticket, so the `SessionIndex` of a
    logout notification addresses exactly that entry. Enforced:
    `src/GSS.Authentication.CAS.AspNetCore/DistributedCacheTicketStoreOptions.cs` `TicketIdFactory`;
    `src/GSS.Authentication.CAS.Owin/DistributedCacheIAuthenticationSessionStoreOptions.cs` `TicketIdFactory`.
    On ASP.NET Core a later sign-in on the same session keeps the first key, so `RenewAsync` adds an alias entry
    from the new service ticket to that key and `RemoveAsync` follows it. Enforced:
    `src/GSS.Authentication.CAS.AspNetCore/DistributedCacheTicketStore.cs`.
    `RemoveAsync` leaves a marker naming the removed session's service ticket for five minutes, and `RenewAsync`
    does not write a ticket with that service ticket back, so a request that was in flight when the notification
    arrived cannot restore the session. Enforced: `RevokeAsync` and `RenewAsync` in both stores. The check and
    the write are separate cache calls: a notification that lands between them is still lost.
  - I14 A cache entry never outlives the ticket's `ExpiresUtc` when one is set. Enforced: `CloneCacheOptions` in
    both stores.
- sinks: `IDistributedCache` set, get and remove; JSON deserialization into an `AuthenticationTicket`.

### S5 Proxy tickets

- paths: `src/GSS.Authentication.CAS.Core/Proxy/*.cs`
- reached by: P1 (the `ProxyCallbackPath` endpoint, handled in the S1 files), P4, P5 (the provider API)
- input: query parameters `pgtId` and `pgtIou` on the proxy callback; the `/proxy` response body; the
  `proxyGrantingTicket` and `targetService` arguments the application passes.
- invariants:
  - I15 `pgt` and `targetService` are escaped with `Uri.EscapeDataString` before they enter the `/proxy` URL.
    Enforced: `src/GSS.Authentication.CAS.Core/Proxy/CasProxyTicketProvider.cs` `GetProxyTicketAsync`.
  - I16 A proxy ticket is returned only from a `proxySuccess` element with a non-blank `proxyTicket`; a
    `proxyFailure` or any other response throws. Enforced: same method.
  - I20 The proxy callback writes to the PGT store only for a `GET` whose `pgtId` and `pgtIou` are each at most
    1024 characters. Enforced: `HandleProxyCallbackAsync` in both handlers.
  - I21 The default PGT store keeps an entry for a limited time, holds a capped number of entries, and never
    replaces the PGT already stored for a PGTIOU. Enforced:
    `src/GSS.Authentication.CAS.Core/Proxy/InMemoryProxyGrantingTicketStore.cs` `StoreAsync`, `GetAsync`.
    The callback is still unauthenticated: a caller who knows a PGTIOU before CAS delivers it can plant a PGT for
    it, and a caller who keeps the store full denies PGTs to everyone until entries expire.
    `DistributedCacheProxyGrantingTicketStore` (both packages) keeps the time limit and first-write-wins, but its
    check is not atomic and it has no entry cap: the cache server's memory policy is the bound.
  - I22 After ticket validation the handler reads the PGT for the returned PGTIOU and removes the entry, so a
    PGT does not stay in the store. Enforced: `RedeemProxyGrantingTicketAsync` in both handlers.
- sinks: the PGT store `StoreAsync`; the back-channel `/proxy` request.

### S6 Build and release pipeline

- paths: `.github/workflows/*.yml`, `.github/dependabot.yml`, `Directory.Packages.props`, `Directory.Build.props`,
  `src/Directory.Build.props`, `nuget.config`, `global.json`, `mise.toml`
- reached by: P3
- input: pull-request contents, branch and tag names, dependency updates.
- invariants:
  - I17 The build workflow that runs pull-request code holds a read-only token. Enforced:
    `.github/workflows/build.yml` `permissions: read-all`.
  - I18 Publishing (GitHub release and NuGet) runs only for a `v*` tag whose commit is on `main` and whose name
    matches the package version, after the build and tests pass, in the `release` environment (required reviewer,
    `v*` tags only), with `id-token: write` scoped to that job. Enforced: `.github/workflows/release.yml` jobs
    `gate` and `publish`; the tag ruleset "Protect release tags" and the environment are repository settings.
  - I19 Package versions are set centrally, never in a project file. Enforced: `Directory.Packages.props`.
  - I23 In `build-owin.yml` the job that builds and tests pull request code holds a read-only token; the job
    that pushes the regenerated `web.config` back to the branch is the only one with `contents: write` and runs
    no code from the pull request. `lint.yml` grants `checks: write` and nothing else that writes. Enforced: the
    `permissions` blocks of those workflows.
- sinks: NuGet publish; GitHub release creation; workflow steps that interpolate event data into a shell.

## Global invariants

- G1 Nothing a remote client sends is trusted as identity: a principal exists only as the result of a back-channel
  validation call to `CasServerUrlBase`. Enforced:
  `src/GSS.Authentication.CAS.Core/Validation/CasServiceTicketValidator.cs` `ValidateAsync`.
- G2 All endpoint URLs for the CAS server derive from the configured `CasServerUrlBase`, never from request data.
  Enforced: `src/GSS.Authentication.CAS.Core/CasOptionsExtensions.cs` `GetBaseUri`.
