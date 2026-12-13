using System.Web;
using System.Web.Mvc;
using Microsoft.Owin.Security;
using Microsoft.Owin.Security.Cookies;

namespace OwinSample.Controllers
{
    [AllowAnonymous]
    public class AccountController : Controller
    {
        // GET /Account/Login
        [HttpGet]
        public ActionResult Login(string scheme)
        {
            if (string.IsNullOrWhiteSpace(scheme))
            {
                return View();
            }

            Request.GetOwinContext().Authentication.Challenge(new AuthenticationProperties { RedirectUri = "/" }, scheme);
            return new HttpUnauthorizedResult();
        }

        // POST /Account/Logout
        // Signing out changes state, so it is a POST with an antiforgery token: a link on another site cannot
        // sign the user out.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public void Logout(string redirectUrl)
        {
            // Only return to this application: redirectUrl comes from the request.
            if (string.IsNullOrWhiteSpace(redirectUrl) || !Url.IsLocalUrl(redirectUrl))
            {
                redirectUrl = "/";
            }
            var owinContext = Request.GetOwinContext();
            var properties = new AuthenticationProperties { RedirectUri = redirectUrl };
            owinContext.Authentication.SignOut(properties, CookieAuthenticationDefaults.AuthenticationType);
            var authScheme = owinContext.Authentication.User.FindFirst("auth_scheme")?.Value;
            if (!string.IsNullOrWhiteSpace(authScheme))
            {
                owinContext.Authentication.SignOut(properties, authScheme);
            }
        }
    }
}