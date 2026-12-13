using System.Linq;
using Microsoft.AspNetCore.Authentication;

namespace GSS.Authentication.CAS.AspNetCore;

/// <summary>
/// Reads the CAS Proxy Granting Ticket that the handler saves on <see cref="AuthenticationProperties"/> when
/// <c>SaveTokens</c> is on and CAS issued one.
/// </summary>
public static class ProxyGrantingTicketPropertiesExtensions
{
    private const string ProxyGrantingTicketKey = "proxy_granting_ticket";

    /// <summary>
    /// Returns the saved Proxy Granting Ticket, or <c>null</c> when there is none.
    /// </summary>
    public static string? GetProxyGrantingTicket(this AuthenticationProperties properties)
    {
        var ticket = properties.GetTokenValue(ProxyGrantingTicketKey);
        return string.IsNullOrWhiteSpace(ticket) ? null : ticket;
    }

    internal static void SetProxyGrantingTicket(this AuthenticationProperties properties, string ticket)
    {
        // StoreTokens replaces every token, so keep the ones already there (the service ticket).
        var tokens = properties.GetTokens().Where(token => token.Name != ProxyGrantingTicketKey).ToList();
        tokens.Add(new AuthenticationToken { Name = ProxyGrantingTicketKey, Value = ticket });
        properties.StoreTokens(tokens);
    }
}
