using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace AspNetCoreReactSample.Controllers;

[AllowAnonymous]
[ApiController]
[Route("api/[controller]")]
public class AccountController : ControllerBase
{
    private readonly AuthenticationOptions _options;
    private readonly IAntiforgery _antiforgery;

    public AccountController(IOptions<AuthenticationOptions> options, IAntiforgery antiforgery)
    {
        _options = options.Value;
        _antiforgery = antiforgery;
    }

    // The client reads a token here and posts it back with the logout form.
    [HttpGet("antiforgery-token")]
    public AntiforgeryToken GetAntiforgeryToken()
    {
        var tokens = _antiforgery.GetAndStoreTokens(HttpContext);
        return new AntiforgeryToken { FieldName = tokens.FormFieldName, Value = tokens.RequestToken! };
    }

    [HttpGet("auth-schemes")]
    public IEnumerable<string> GetAuthenticationSchemes()
    {
        return _options.Schemes.Where(x => !string.IsNullOrEmpty(x.DisplayName))
            .Select(x => x.Name);
    }

    [HttpGet("profile")]
    public UserProfile? GetUserProfile()
    {
        if (User.Identity?.IsAuthenticated != true) return null;
        return new UserProfile
        {
            Id =
                User.Claims.FirstOrDefault(x => x.Type == ClaimTypes.NameIdentifier)?.Value ?? User.Identity!.Name!,
            Name = User.Claims.FirstOrDefault(x => x.Type == ClaimTypes.Name)?.Value,
            Email = User.Claims.FirstOrDefault(x => x.Type == ClaimTypes.Email)?.Value
        };
    }

    [HttpGet("/account/login")]
    public IActionResult Login(string? scheme)
    {
        return string.IsNullOrWhiteSpace(scheme)
            ? Challenge(new AuthenticationProperties { RedirectUri = "/" })
            : Challenge(new AuthenticationProperties { RedirectUri = "/" }, scheme);
    }

    // Signing out changes state, so it is a POST with an antiforgery token: a link on another site cannot sign
    // the user out. The browser submits it as a form, because the answer is a redirect to the CAS server.
    [HttpPost("/account/logout")]
    public async Task<IActionResult> Logout([FromForm] string? redirectUrl)
    {
        if (!await _antiforgery.IsRequestValidAsync(HttpContext))
        {
            return BadRequest();
        }

        // Only return to this application: redirectUrl comes from the request.
        if (string.IsNullOrWhiteSpace(redirectUrl) || !Url.IsLocalUrl(redirectUrl))
        {
            redirectUrl = "/";
        }

        var properties = new AuthenticationProperties { RedirectUri = redirectUrl };
        await HttpContext.SignOutAsync(properties);
        var authScheme = User.Claims.FirstOrDefault(x => string.Equals(x.Type, "auth_scheme"))?.Value;
        if (!string.IsNullOrWhiteSpace(authScheme))
        {
            await HttpContext.SignOutAsync(authScheme, properties);
        }

        return new EmptyResult();
    }
}

public class AntiforgeryToken
{
    public string FieldName { get; set; } = default!;
    public string Value { get; set; } = default!;
}

public class UserProfile
{
    public string Id { get; set; } = default!;
    public string? Name { get; set; }
    public string? Email { get; set; }
}