using Microsoft.Owin.Security;

namespace GSS.Authentication.CAS.Owin
{
    public static class AuthenticationSessionStoreExtensions
    {
        private const string ServiceTicketKey = "service_ticket";
        private const string ProxyGrantingTicketKey = "proxy_granting_ticket";

        public static void SetServiceTicket(this AuthenticationProperties properties, string ticket)
        {
            properties.Dictionary.Add(ServiceTicketKey, ticket);
        }

        public static string? GetServiceTicket(this AuthenticationProperties properties)
        {
            properties.Dictionary.TryGetValue(ServiceTicketKey, out var ticket);
            return string.IsNullOrWhiteSpace(ticket) ? null : ticket;
        }

        /// <summary>
        /// Reads the CAS Proxy Granting Ticket that the handler saves when <c>SaveTokens</c> is on and CAS
        /// issued one.
        /// </summary>
        public static string? GetProxyGrantingTicket(this AuthenticationProperties properties)
        {
            properties.Dictionary.TryGetValue(ProxyGrantingTicketKey, out var ticket);
            return string.IsNullOrWhiteSpace(ticket) ? null : ticket;
        }

        internal static void SetProxyGrantingTicket(this AuthenticationProperties properties, string ticket)
        {
            properties.Dictionary[ProxyGrantingTicketKey] = ticket;
        }
    }
}
