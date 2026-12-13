using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace AspNetCoreSample.Pages.Account;

public class LogoutModel : PageModel
{
    // GET shows a confirmation form. Signing out changes state, so it only happens on POST, where Razor Pages
    // checks the antiforgery token: a link on another site cannot sign the user out.
    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPost(string? redirectUrl)
    {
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
