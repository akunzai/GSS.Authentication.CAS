using GSS.Authentication.CAS;
using GSS.Authentication.CAS.AspNetCore;
using GSS.Authentication.CAS.Proxy;
using GSS.Authentication.CAS.Validation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace AspNetCoreSample.Pages;

/// <summary>
/// Shows a CAS 2.0/3.0 proxy round trip: the signed-in user's Proxy Granting Ticket buys a Proxy Ticket for a
/// target service, and that service validates it. Here the target is this page itself; in a real application it is
/// a back-end service, which validates the ticket it receives with a proxy ticket validator.
/// See docs/proxy-tickets.md.
/// </summary>
public class ProxyModel(IOptionsMonitor<CasAuthenticationOptions> optionsMonitor, IConfiguration configuration)
    : PageModel
{
    public string? TargetService { get; private set; }
    public string? PrincipalName { get; private set; }
    public IReadOnlyList<string> Proxies { get; private set; } = [];
    public string? Error { get; private set; }

    public async Task<IActionResult> OnGet(CancellationToken cancellationToken)
    {
        // Only meaningful when the CAS handler requests a Proxy Granting Ticket.
        if (string.IsNullOrWhiteSpace(configuration["CAS:ProxyCallbackPath"]))
        {
            return NotFound();
        }

        // SaveTokens keeps the Proxy Granting Ticket with the session (CAS:SingleLogout or CAS:SaveTokens).
        var result = await HttpContext.AuthenticateAsync();
        var proxyGrantingTicket = result.Properties?.GetProxyGrantingTicket();
        if (string.IsNullOrEmpty(proxyGrantingTicket))
        {
            Error = "No Proxy Granting Ticket in this session. Sign in with CAS, with SaveTokens on.";
            return Page();
        }

        var options = optionsMonitor.Get(CasDefaults.AuthenticationType);
        TargetService = $"{Request.Scheme}://{Request.Host}{Request.PathBase}{Request.Path}";
        try
        {
            var proxyTicket = await new CasProxyTicketProvider(options, options.Backchannel)
                .GetProxyTicketAsync(proxyGrantingTicket, TargetService, cancellationToken);

            // What the target service does with the ticket it was given.
            IServiceTicketValidator validator = configuration.GetValue("CAS:ProtocolVersion", 3) == 2
                ? new Cas20ProxyTicketValidator(options, options.Backchannel)
                : new Cas30ProxyTicketValidator(options, options.Backchannel);
            var principal = await validator.ValidateAsync(proxyTicket, TargetService, cancellationToken);
            if (principal == null)
            {
                Error = "The CAS server rejected the Proxy Ticket.";
                return Page();
            }

            PrincipalName = principal.Assertion.PrincipalName;
            Proxies = principal.Assertion.Proxies;
        }
        catch (Exception exception) when (exception is HttpRequestException or System.Security.Authentication.AuthenticationException)
        {
            // Never show the tickets themselves: they are credentials.
            Error = exception.Message;
        }

        return Page();
    }
}
