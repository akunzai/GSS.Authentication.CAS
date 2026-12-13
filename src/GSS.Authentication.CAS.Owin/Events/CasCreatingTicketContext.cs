using System.Security.Claims;
using Microsoft.Owin;
using Microsoft.Owin.Security;
using Microsoft.Owin.Security.Provider;

// ReSharper disable once CheckNamespace
namespace GSS.Authentication.CAS.Owin
{
    public class CasCreatingTicketContext : BaseContext
    {
        public CasCreatingTicketContext(
            IOwinContext context,
            ClaimsIdentity identity,
            AuthenticationProperties properties) : base(context)
        {
            Identity = identity;
            Properties = properties;
        }

        public ClaimsIdentity Identity { get; set; }

        public AuthenticationProperties Properties { get; set; }

        /// <summary>
        /// The Proxy Granting Ticket CAS issued for this sign-in, or <c>null</c> when none was requested
        /// (<see cref="CasAuthenticationOptions.ProxyCallbackPath"/> unset) or none arrived. The handler has
        /// already taken it out of <see cref="CasAuthenticationOptions.ProxyGrantingTicketStore"/>; keep it
        /// wherever the application needs it to request proxy tickets later.
        /// </summary>
        public string? ProxyGrantingTicket { get; set; }
    }
}
