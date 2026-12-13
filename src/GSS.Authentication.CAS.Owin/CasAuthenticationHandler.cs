using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Owin.Infrastructure;
using Microsoft.Owin.Logging;
using Microsoft.Owin.Security;
using Microsoft.Owin.Security.Infrastructure;
using GSS.Authentication.CAS.Proxy;

namespace GSS.Authentication.CAS.Owin
{
    public class CasAuthenticationHandler : AuthenticationHandler<CasAuthenticationOptions>
    {
        private const string State = "state";

        // The specification asks services to accept tickets of up to 256 characters (§3.3, §3.4) and sets no upper
        // limit, so allow some room above that while keeping what an anonymous caller can store small.
        private const int MaxProxyGrantingTicketLength = 1024;
        private const string StatePurposeKey = ".cas.purpose";
        private const string SignOutPurpose = "signout";
        private readonly ILogger _logger;

        public CasAuthenticationHandler(ILogger logger)
        {
            _logger = logger;
        }

        /// <summary>
        /// Calls InvokeReturnPathAsync
        /// </summary>
        /// <returns>True if the request was handled, false if the next middleware should be invoked.</returns>
        public override async Task<bool> InvokeAsync()
        {
            if (Options.SignedOutCallbackPath.HasValue && Options.SignedOutCallbackPath == Request.Path)
            {
                return await HandleSignOutCallbackAsync();
            }

            if (Options.CallbackPath.HasValue && Options.CallbackPath == Request.Path)
            {
                return await InvokeReturnPathAsync().ConfigureAwait(false);
            }

            if (Options.ProxyCallbackPath.HasValue && Options.ProxyCallbackPath == Request.Path)
            {
                return await HandleProxyCallbackAsync().ConfigureAwait(false);
            }

            return false;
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
            if (!string.Equals(Request.Method, "GET", StringComparison.OrdinalIgnoreCase))
            {
                Response.StatusCode = 405;
                return true;
            }

            var query = Request.Query;
            var proxyGrantingTicketId = query[Constants.Parameters.ProxyGrantingTicketId];
            var proxyGrantingTicketIou = query[Constants.Parameters.ProxyGrantingTicketIou];
            if (!string.IsNullOrEmpty(proxyGrantingTicketId) && !string.IsNullOrEmpty(proxyGrantingTicketIou)
                && proxyGrantingTicketId.Length <= MaxProxyGrantingTicketLength
                && proxyGrantingTicketIou.Length <= MaxProxyGrantingTicketLength)
            {
                await Options.ProxyGrantingTicketStore
                    .StoreAsync(proxyGrantingTicketIou, proxyGrantingTicketId, Request.CallCancelled)
                    .ConfigureAwait(false);
            }

            Response.StatusCode = 200;
            return true;
        }

        private Task<bool> HandleSignOutCallbackAsync()
        {
            var query = Request.Query;
            var state = query[State];
            var properties = string.IsNullOrEmpty(state) ? null : Options.StateDataFormat.Unprotect(state);
            // The callback needs no session and no correlation cookie, so anyone can send a browser here with any
            // state this application ever issued. Only a state issued for sign-out decides where to go.
            var issuedForSignOut = properties != null
                                   && properties.Dictionary.TryGetValue(StatePurposeKey, out var purpose)
                                   && string.Equals(purpose, SignOutPurpose, StringComparison.Ordinal);
            Response.Redirect(issuedForSignOut && !string.IsNullOrEmpty(properties!.RedirectUri)
                ? properties.RedirectUri
                : Options.SignedOutRedirectUri);
            return Task.FromResult(true);
        }

        private async Task<bool> InvokeReturnPathAsync()
        {
            AuthenticationTicket? ticket = null;
            Exception? exception = null;
            AuthenticationProperties? properties = null;
            try
            {
                ticket = await AuthenticateAsync().ConfigureAwait(false);
                if (ticket?.Identity is not { IsAuthenticated: true })
                {
                    exception = new InvalidOperationException("Invalid return state, unable to redirect.");
                    properties = ticket?.Properties;
                }
            }
            catch (Exception ex)
            {
                exception = ex;
            }

            if (exception != null)
            {
                var errorContext = new CasRemoteFailureContext(Context, exception) { Properties = properties };
                await Options.Provider.RemoteFailure(errorContext).ConfigureAwait(false);

                if (errorContext.Handled)
                {
                    return true;
                }

                if (errorContext.Skipped)
                {
                    return false;
                }

                Response.StatusCode = 500;

                if (errorContext.Failure != null)
                {
                    throw new Exception("An error was encountered while handling the remote login.",
                        errorContext.Failure);
                }
            }

            var context = new CasRedirectToAuthorizationEndpointContext(Context, ticket)
            {
                SignInAsAuthenticationType = Options.SignInAsAuthenticationType,
                RedirectUri = ticket?.Properties.RedirectUri
            };

            if (ticket != null)
            {
                ticket.Properties.RedirectUri = null;
            }

            await Options.Provider.RedirectToAuthorizationEndpoint(context).ConfigureAwait(false);

            if (context is { SignInAsAuthenticationType: not null, Identity: not null })
            {
                var signInIdentity = context.Identity;
                if (!string.Equals(signInIdentity.AuthenticationType, context.SignInAsAuthenticationType,
                        StringComparison.Ordinal))
                {
                    signInIdentity = new ClaimsIdentity(signInIdentity.Claims, context.SignInAsAuthenticationType,
                        signInIdentity.NameClaimType, signInIdentity.RoleClaimType);
                }

                Context.Authentication.SignIn(context.Properties, signInIdentity);
            }

            if (context is { IsRequestCompleted: false, RedirectUri: not null })
            {
                if (context.Identity == null)
                {
                    // add a redirect hint that sign-in failed in some way
                    context.RedirectUri = WebUtilities.AddQueryString(context.RedirectUri, "error", "access_denied");
                }

                Response.Redirect(context.RedirectUri);
                context.RequestCompleted();
            }

            return context.IsRequestCompleted;
        }

        /// <summary>
        /// Invoked to process incoming authentication tickets
        /// </summary>
        /// <returns></returns>
        protected override async Task<AuthenticationTicket> AuthenticateCoreAsync()
        {
            AuthenticationProperties? properties = null;
            var query = Request.Query;
            var state = query.GetValues(State)?.FirstOrDefault() ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(state))
            {
                properties = Options.StateDataFormat.Unprotect(state);
            }

            if (properties == null)
            {
                return new AuthenticationTicket(null, null);
            }

            // Anti-CSRF
            if (!ValidateCorrelationId(Options.CookieManager, properties, _logger))
            {
                return new AuthenticationTicket(null, properties);
            }

            var ticket = query.GetValues(Constants.Parameters.Ticket)?.FirstOrDefault() ?? string.Empty;

            if (string.IsNullOrEmpty(ticket))
            {
                throw new InvalidOperationException("Missing ticket parameter from query");
            }

            var service = QueryHelpers.AddQueryString(BuildRedirectUri(Options.CallbackPath.Value), State, state);
            var proxyCallbackUrl = Options.ProxyCallbackPath.HasValue
                ? BuildRedirectUri(Options.ProxyCallbackPath.Value)
                : null;
            if (proxyCallbackUrl != null && !proxyCallbackUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                _logger.WriteWarning(
                    $"ProxyCallbackPath is configured but the resulting URL '{proxyCallbackUrl}' is not HTTPS; CAS requires pgtUrl to be HTTPS and will not issue a Proxy Granting Ticket to it.");
            }

            var principal = await Options.ServiceTicketValidator
                .ValidateAsync(ticket, service, Request.CallCancelled, proxyCallbackUrl)
                .ConfigureAwait(false);

            if (principal == null)
            {
                throw new InvalidOperationException(
                    $"Missing principal from [{Options.ServiceTicketValidator.GetType().FullName}]");
            }

            var proxyGrantingTicket =
                await RedeemProxyGrantingTicketAsync(principal.Assertion.ProxyGrantingTicketIou).ConfigureAwait(false);

            if (Options.SaveTokens)
            {
                // store the service_ticket for single logout
                properties.SetServiceTicket(ticket);
                if (proxyGrantingTicket != null)
                {
                    properties.SetProxyGrantingTicket(proxyGrantingTicket);
                }
            }

            var context = new CasCreatingTicketContext(
                Context,
                principal.Identity as ClaimsIdentity ?? new ClaimsIdentity(principal.Identity),
                properties) { ProxyGrantingTicket = proxyGrantingTicket };

            await Options.Provider.CreatingTicket(context).ConfigureAwait(false);

            return new AuthenticationTicket(context.Identity, context.Properties);
        }

        /// <summary>
        /// Exchanges the PGTIOU from the validation response for the Proxy Granting Ticket that CAS delivered to
        /// the callback, and takes it out of the store. CAS calls the callback before it answers the validation
        /// request (§2.5.4), so the ticket is already there; the store only has to hold it for that long.
        /// </summary>
        private async Task<string?> RedeemProxyGrantingTicketAsync(string? proxyGrantingTicketIou)
        {
            if (string.IsNullOrEmpty(proxyGrantingTicketIou))
            {
                return null;
            }

            var store = Options.ProxyGrantingTicketStore;
            try
            {
                var proxyGrantingTicket =
                    await store.GetAsync(proxyGrantingTicketIou!, Request.CallCancelled).ConfigureAwait(false);
                if (proxyGrantingTicket == null)
                {
                    _logger.WriteWarning(
                        "CAS returned a PGTIOU but no Proxy Granting Ticket for it is in the store; in a multi-instance deployment the callback may have reached another instance, which needs a shared IProxyGrantingTicketStore.");
                    return null;
                }

                await store.RemoveAsync(proxyGrantingTicketIou!, Request.CallCancelled).ConfigureAwait(false);
                return proxyGrantingTicket;
            }
            // The user is authenticated either way: a failing store costs the proxy ticket, not the sign-in.
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.WriteWarning("Reading the Proxy Granting Ticket from the store failed; signing in without it.", exception);
                return null;
            }
        }

        /// <summary>
        /// Handles SignOut
        /// </summary>
        /// <returns></returns>
        protected override async Task ApplyResponseGrantAsync()
        {
            var signOut = Helper.LookupSignOut(Options.AuthenticationType, Options.AuthenticationMode);
            if (signOut != null)
            {
                AuthenticationTicket? ticket = null;
                var redirectContext = new CasRedirectContext(Context, ticket)
                {
                    RedirectUri = signOut.Properties.RedirectUri
                };
                await Options.Provider.RedirectToIdentityProviderForSignOut(redirectContext).ConfigureAwait(false);
                if (redirectContext.Handled)
                {
                    return;
                }

                var properties = new AuthenticationProperties { RedirectUri = Options.SignedOutRedirectUri };
                if (!string.IsNullOrWhiteSpace(signOut.Properties.RedirectUri))
                {
                    properties.RedirectUri = signOut.Properties.RedirectUri;
                }

                // Sign-in and sign-out states share one data protector. Mark this one, so the sign-out callback
                // does not follow the RedirectUri of a state that was issued for something else.
                properties.Dictionary[StatePurposeKey] = SignOutPurpose;

                var returnTo = QueryHelpers.AddQueryString(
                    BuildRedirectUriIfRelative(Options.SignedOutCallbackPath.Value), State,
                    Options.StateDataFormat.Protect(properties));
                var logoutUrl = new UriBuilder(Options.CasServerUrlBase);
                logoutUrl.Path += Constants.Paths.Logout;
                var redirectUri =
                    QueryHelpers.AddQueryString(logoutUrl.Uri.AbsoluteUri, Constants.Parameters.Service, returnTo);
                Response.Redirect(redirectUri);
            }
        }

        /// <summary>
        /// Handles SignIn
        /// </summary>
        /// <returns></returns>
        protected override async Task ApplyResponseChallengeAsync()
        {
            if (Response.StatusCode != 401)
            {
                return;
            }

            var challenge = Helper.LookupChallenge(Options.AuthenticationType, Options.AuthenticationMode);

            if (challenge != null)
            {
                if (Options.Renew && Options.Gateway)
                {
                    throw new InvalidOperationException(
                        $"'{nameof(Options.Renew)}' and '{nameof(Options.Gateway)}' cannot both be set, per the CAS protocol.");
                }

                var state = challenge.Properties;
                if (string.IsNullOrEmpty(state.RedirectUri))
                {
                    state.RedirectUri = BuildCurrentUri();
                }

                // Anti-CSRF
                GenerateCorrelationId(Options.CookieManager, state);

                var returnTo = QueryHelpers.AddQueryString(BuildRedirectUri(Options.CallbackPath.Value), State,
                    Options.StateDataFormat.Protect(state));

                var authorizationEndpoint = QueryHelpers.AddQueryString(
                    $"{Options.CasServerUrlBase.TrimEnd('/')}{Constants.Paths.Login}",
                    Constants.Parameters.Service, returnTo);

                if (Options.Renew)
                {
                    authorizationEndpoint =
                        QueryHelpers.AddQueryString(authorizationEndpoint, Constants.Parameters.Renew, "true");
                }
                else if (Options.Gateway)
                {
                    authorizationEndpoint =
                        QueryHelpers.AddQueryString(authorizationEndpoint, Constants.Parameters.Gateway, "true");
                }

                if (!string.IsNullOrWhiteSpace(Options.Method))
                {
                    authorizationEndpoint = QueryHelpers.AddQueryString(authorizationEndpoint,
                        Constants.Parameters.Method, Options.Method!.Trim());
                }

                if (!string.IsNullOrWhiteSpace(Options.Locale))
                {
                    authorizationEndpoint = QueryHelpers.AddQueryString(authorizationEndpoint,
                        Constants.Parameters.Locale, Options.Locale!.Trim());
                }

                var redirectContext = new CasRedirectContext(Context, null) { RedirectUri = authorizationEndpoint };
                await Options.Provider.RedirectToIdentityProviderForSignIn(redirectContext).ConfigureAwait(false);
                if (redirectContext.Handled)
                {
                    return;
                }

                Response.Redirect(redirectContext.RedirectUri);
            }
        }

        /// <summary>
        /// The current request as a value to come back to: its path and query, without the host, which comes
        /// from the Host header. Leading slashes and backslashes are reduced to one slash, because a browser
        /// reads a Location that starts with <c>//</c> or <c>/\</c> as a URL on another host.
        /// </summary>
        private string BuildCurrentUri()
        {
            var pathAndQuery = Request.PathBase + Request.Path + Request.QueryString;
            var leading = 0;
            while (leading < pathAndQuery.Length && pathAndQuery[leading] is '/' or '\\')
            {
                leading++;
            }

            return leading > 1 ? "/" + pathAndQuery.Substring(leading) : pathAndQuery;
        }

        private string BuildRedirectUri(string path)
        {
            var baseUrl = Options.ServiceUrlBase?.IsAbsoluteUri == true
                ? Options.ServiceUrlBase.AbsoluteUri.TrimEnd('/')
                : $"{Request.Scheme}://{Request.Host}{RequestPathBase}";
            return $"{baseUrl}{path}";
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
                : BuildRedirectUri(uriString);
        }
    }
}
