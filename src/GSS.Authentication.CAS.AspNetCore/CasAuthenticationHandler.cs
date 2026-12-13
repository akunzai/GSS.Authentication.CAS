using System;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using GSS.Authentication.CAS.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GSS.Authentication.CAS.AspNetCore;

public class CasAuthenticationHandler : RemoteAuthenticationHandler<CasAuthenticationOptions>,
    IAuthenticationSignOutHandler
{
    private const string State = "state";

    // The specification asks services to accept tickets of up to 256 characters (§3.3, §3.4) and sets no upper
    // limit, so allow some room above that while keeping what an anonymous caller can store small.
    private const int MaxProxyGrantingTicketLength = 1024;
    private const string StatePurposeKey = ".cas.purpose";
    private const string SignOutPurpose = "signout";

#if NET8_0_OR_GREATER
    public CasAuthenticationHandler(
        IOptionsMonitor<CasAuthenticationOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }
#else
    public CasAuthenticationHandler(
        IOptionsMonitor<CasAuthenticationOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        ISystemClock clock)
        : base(options, logger, encoder, clock)
    {
    }
#endif

    protected new CasEvents Events
    {
        get => (CasEvents)base.Events;
        set => base.Events = value;
    }

    /// <summary>
    /// Creates a new instance of the events instance.
    /// </summary>
    /// <returns>A new instance of the events instance.</returns>
    protected override Task<object> CreateEventsAsync()
    {
        return Task.FromResult((object)new CasEvents());
    }

    public override async Task<bool> HandleRequestAsync()
    {
        if (Options.SignedOutCallbackPath.HasValue && Options.SignedOutCallbackPath == Request.Path)
        {
            return await HandleSignOutCallbackAsync();
        }

        if (Options.ProxyCallbackPath.HasValue && Options.ProxyCallbackPath == Request.Path)
        {
            return await HandleProxyCallbackAsync().ConfigureAwait(false);
        }

        return await base.HandleRequestAsync();
    }

    /// <summary>
    /// Receives the Proxy Granting Ticket (<c>pgtId</c>/<c>pgtIou</c>) CAS delivers to the <c>pgtUrl</c> callback.
    /// See CAS Protocol Specification §2.5.4/§3.3/§3.4.
    /// </summary>
    private async Task<bool> HandleProxyCallbackAsync()
    {
        // CAS delivers the ticket with a GET (§2.5.4). Nothing identifies the caller, so anyone can reach this
        // endpoint: accept only what CAS sends, and nothing longer than a ticket can reasonably be.
        // https://apereo.github.io/cas/development/protocol/CAS-Protocol-Specification.html#254-proxy-callback
        if (!HttpMethods.IsGet(Request.Method))
        {
            Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return true;
        }

        var proxyGrantingTicketId = Request.Query[Constants.Parameters.ProxyGrantingTicketId].ToString();
        var proxyGrantingTicketIou = Request.Query[Constants.Parameters.ProxyGrantingTicketIou].ToString();
        if (!string.IsNullOrEmpty(proxyGrantingTicketId) && !string.IsNullOrEmpty(proxyGrantingTicketIou)
            && proxyGrantingTicketId.Length <= MaxProxyGrantingTicketLength
            && proxyGrantingTicketIou.Length <= MaxProxyGrantingTicketLength)
        {
            await Options.ProxyGrantingTicketStore
                .StoreAsync(proxyGrantingTicketIou, proxyGrantingTicketId, Context.RequestAborted)
                .ConfigureAwait(false);
        }

        Response.StatusCode = 200;
        return true;
    }

    /// <summary>
    /// Redirect user to the identity provider for sign out
    /// </summary>
    /// <param name="properties"></param>
    public async Task SignOutAsync(AuthenticationProperties? properties)
    {
        var target = ResolveTarget(Options.ForwardSignOut);
        if (target != null)
        {
            await Context.SignOutAsync(target, properties).ConfigureAwait(false);
            return;
        }

        properties ??= new AuthenticationProperties();
        if (string.IsNullOrEmpty(properties.RedirectUri))
        {
            properties.RedirectUri = BuildRedirectUriIfRelative(Options.SignedOutRedirectUri);
            if (string.IsNullOrWhiteSpace(properties.RedirectUri))
            {
                properties.RedirectUri = BuildCurrentUri();
            }
        }

        // Sign-in and sign-out states share one data protector. Mark this one, so the sign-out callback does not
        // follow the RedirectUri of a state that was issued for something else.
        properties.Items[StatePurposeKey] = SignOutPurpose;

        var casUrl = new Uri(Options.CasServerUrlBase);
        var redirectUri = UriHelper.BuildAbsolute(
            casUrl.Scheme,
            new HostString(casUrl.Host, casUrl.Port),
            casUrl.LocalPath, Constants.Paths.Logout,
            QueryString.Create(Constants.Parameters.Service,
                QueryHelpers.AddQueryString(BuildServiceUri(Options.SignedOutCallbackPath), State,
                    Options.StateDataFormat.Protect(properties))));
        var redirectContext = new CasRedirectContext(Context, Scheme, Options, properties, redirectUri);

        await Events.RedirectToIdentityProviderForSignOut(redirectContext).ConfigureAwait(false);
        if (redirectContext.Handled)
        {
            return;
        }

        if (!Uri.IsWellFormedUriString(redirectContext.RedirectUri, UriKind.Absolute))
        {
            Logger.LogWarning("The query string for Logout is not a well-formed URI. Redirect URI: '{RedirectUrl}'",
                redirectContext.RedirectUri);
        }

        Response.Redirect(redirectContext.RedirectUri);
    }

    /// <summary>
    /// The current request as a value to come back to: its path and query. Leading slashes and backslashes are
    /// reduced to one slash, because a browser reads a Location that starts with <c>//</c> or <c>/\</c> as a URL
    /// on another host.
    /// </summary>
    private string BuildCurrentUri()
    {
        var pathAndQuery = OriginalPathBase + OriginalPath + Request.QueryString;
        var leading = 0;
        while (leading < pathAndQuery.Length && pathAndQuery[leading] is '/' or '\\')
        {
            leading++;
        }

        return leading > 1 ? "/" + pathAndQuery.Substring(leading) : pathAndQuery;
    }

    private Task<bool> HandleSignOutCallbackAsync()
    {
        var query = Request.Query;
        var state = query[State];
        var properties = Options.StateDataFormat.Unprotect(state);
        // The callback needs no session and no correlation cookie, so anyone can send a browser here with any
        // state this application ever issued. Only a state issued by SignOutAsync decides where to go.
        var issuedForSignOut = properties != null
                               && properties.Items.TryGetValue(StatePurposeKey, out var purpose)
                               && string.Equals(purpose, SignOutPurpose, StringComparison.Ordinal);
        Response.Redirect(issuedForSignOut && !string.IsNullOrEmpty(properties!.RedirectUri)
            ? properties.RedirectUri
            : Options.SignedOutRedirectUri);
        return Task.FromResult(true);
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (string.IsNullOrEmpty(properties.RedirectUri))
        {
            properties.RedirectUri = BuildCurrentUri();
        }

        var callbackUri = BuildServiceUri(Options.CallbackPath);

        // CSRF
        GenerateCorrelationId(properties);

        var state = Options.StateDataFormat.Protect(properties);
        if (!string.IsNullOrWhiteSpace(state))
        {
            callbackUri = QueryHelpers.AddQueryString(callbackUri, State, state);
        }

        var redirectUri = QueryHelpers.AddQueryString(
            $"{Options.CasServerUrlBase.TrimEnd('/')}{Constants.Paths.Login}",
            Constants.Parameters.Service, callbackUri);

        if (Options.Renew)
        {
            redirectUri = QueryHelpers.AddQueryString(redirectUri, Constants.Parameters.Renew, "true");
        }
        else if (Options.Gateway)
        {
            redirectUri = QueryHelpers.AddQueryString(redirectUri, Constants.Parameters.Gateway, "true");
        }

        if (!string.IsNullOrWhiteSpace(Options.Method))
        {
            redirectUri = QueryHelpers.AddQueryString(redirectUri, Constants.Parameters.Method, Options.Method!.Trim());
        }

        if (!string.IsNullOrWhiteSpace(Options.Locale))
        {
            redirectUri = QueryHelpers.AddQueryString(redirectUri, Constants.Parameters.Locale, Options.Locale!.Trim());
        }

        var redirectContext = new RedirectContext<CasAuthenticationOptions>(
            Context, Scheme, Options,
            properties, redirectUri);

        await Options.Events.RedirectToAuthorizationEndpoint(redirectContext).ConfigureAwait(false);
    }

    protected override async Task<HandleRequestResult> HandleRemoteAuthenticateAsync()
    {
        var query = Request.Query;
        var state = query[State];
        var properties = Options.StateDataFormat.Unprotect(state);

        if (properties == null)
        {
            return HandleRequestResult.Fail("The state was missing or invalid");
        }

        // CSRF
        if (!ValidateCorrelationId(properties))
        {
            return HandleRequestResult.Fail("Correlation failed");
        }

        var serviceTicket = query[Constants.Parameters.Ticket];

        if (string.IsNullOrEmpty(serviceTicket))
        {
            return HandleRequestResult.Fail("Missing ticket parameter from query");
        }

        var callbackUri = BuildServiceUri($"{Options.CallbackPath}?{State}={Uri.EscapeDataString(state!)}");
        var proxyCallbackUrl = Options.ProxyCallbackPath.HasValue
            ? BuildServiceUri(Options.ProxyCallbackPath)
            : null;
        if (proxyCallbackUrl != null && !proxyCallbackUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            Logger.LogWarning(
                "ProxyCallbackPath is configured but the resulting URL '{ProxyCallbackUrl}' is not HTTPS; CAS requires pgtUrl to be HTTPS and will not issue a Proxy Granting Ticket to it.",
                proxyCallbackUrl);
        }

        var principal = await Options.ServiceTicketValidator
            .ValidateAsync(serviceTicket!, callbackUri, Context.RequestAborted, proxyCallbackUrl)
            .ConfigureAwait(false);

        if (principal == null)
        {
            return HandleRequestResult.Fail($"Missing principal from [{Options.ServiceTicketValidator.GetType().FullName}]");
        }

        var proxyGrantingTicket = await RedeemProxyGrantingTicketAsync(principal.Assertion).ConfigureAwait(false);

        if (Options.SaveTokens)
        {
            // Order matters: SetServiceTicket replaces every stored token.
            properties.SetServiceTicket(serviceTicket!);
            if (proxyGrantingTicket != null)
            {
                properties.SetProxyGrantingTicket(proxyGrantingTicket);
            }
        }

        try
        {
            var ticket = await CreateTicketAsync(principal as ClaimsPrincipal ?? new ClaimsPrincipal(principal),
                properties, principal.Assertion, proxyGrantingTicket).ConfigureAwait(false);
            return HandleRequestResult.Success(ticket);
        }
        catch (Exception exception)
        {
            return HandleRequestResult.Fail(exception, properties);
        }
    }

    /// <summary>
    /// Exchanges the PGTIOU from the validation response for the Proxy Granting Ticket that CAS delivered to the
    /// callback, and takes it out of the store. CAS calls the callback before it answers the validation request
    /// (§2.5.4), so the ticket is already there; the store only has to hold it for that long.
    /// </summary>
    private async Task<string?> RedeemProxyGrantingTicketAsync(Assertion assertion)
    {
        var proxyGrantingTicketIou = assertion.ProxyGrantingTicketIou;
        if (string.IsNullOrEmpty(proxyGrantingTicketIou))
        {
            return null;
        }

        var store = Options.ProxyGrantingTicketStore;
        try
        {
            var proxyGrantingTicket =
                await store.GetAsync(proxyGrantingTicketIou!, Context.RequestAborted).ConfigureAwait(false);
            if (proxyGrantingTicket == null)
            {
                Logger.LogWarning(
                    "CAS returned a PGTIOU but no Proxy Granting Ticket for it is in the store; in a multi-instance deployment the callback may have reached another instance, which needs a shared IProxyGrantingTicketStore.");
                return null;
            }

            await store.RemoveAsync(proxyGrantingTicketIou!, Context.RequestAborted).ConfigureAwait(false);
            return proxyGrantingTicket;
        }
        // The user is authenticated either way: a failing store costs the proxy ticket, not the sign-in.
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Logger.LogWarning(exception, "Reading the Proxy Granting Ticket from the store failed; signing in without it.");
            return null;
        }
    }

    private async Task<AuthenticationTicket> CreateTicketAsync(ClaimsPrincipal principal,
        AuthenticationProperties properties, Assertion assertion, string? proxyGrantingTicket)
    {
        var context = new CasCreatingTicketContext(principal, properties, Context, Scheme, Options, Options.Backchannel,
            assertion) { ProxyGrantingTicket = proxyGrantingTicket };

        await Events.CreatingTicket(context).ConfigureAwait(false);

#if NET8_0_OR_GREATER
        ArgumentNullException.ThrowIfNull(context.Principal);
#else
        if (context.Principal == null)
        {
            throw new ArgumentNullException(nameof(context.Principal));
        }
#endif

        return new AuthenticationTicket(context.Principal, context.Properties, Scheme.Name);
    }

    /// <summary>
    /// Builds an absolute URL of this application from <see cref="CasAuthenticationOptions.ServiceUrlBase"/> when
    /// it is set, so the URL does not depend on the Host header of the current request; otherwise from the request.
    /// </summary>
    private string BuildServiceUri(string targetPath)
    {
        return Options.ServiceUrlBase != null
            ? Options.ServiceUrlBase.AbsoluteUri.TrimEnd('/') + targetPath
            : BuildRedirectUri(targetPath);
    }

    /// <summary>
    /// Build a redirect path if the given path is a relative path.
    /// </summary>
    private string BuildRedirectUriIfRelative(string uriString)
    {
        if (string.IsNullOrWhiteSpace(uriString))
        {
            return uriString;
        }

        return Uri.TryCreate(uriString, UriKind.Absolute, out _)
            ? uriString
            : BuildServiceUri(uriString);
    }
}