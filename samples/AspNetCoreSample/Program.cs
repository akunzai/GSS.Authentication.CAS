using System.Net;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using GSS.Authentication.CAS;
using GSS.Authentication.CAS.AspNetCore;
using GSS.Authentication.CAS.Proxy;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Sustainsys.Saml2;
using Sustainsys.Saml2.AspNetCore2;
using Sustainsys.Saml2.Configuration;
using Sustainsys.Saml2.Metadata;

var builder = WebApplication.CreateBuilder(args);
var singleLogout = builder.Configuration.GetValue("CAS:SingleLogout", false);
// Setting CAS:ProxyCallbackPath requests a Proxy Granting Ticket during ticket validation.
var proxyCallbackPath = builder.Configuration["CAS:ProxyCallbackPath"];
var requestProxyGrantingTicket = !string.IsNullOrWhiteSpace(proxyCallbackPath);
if (singleLogout || requestProxyGrantingTicket)
{
    // In-memory by default; set ConnectionStrings:Redis to share the cache between instances.
    builder.Services.AddDistributedMemoryCache();
    var redisConfiguration = builder.Configuration.GetConnectionString("Redis");
    if (!string.IsNullOrWhiteSpace(redisConfiguration))
    {
        builder.Services.AddStackExchangeRedisCache(options => options.Configuration = redisConfiguration);
    }
}

if (requestProxyGrantingTicket)
{
    // The PGT arrives on the callback and its PGTIOU in the validation response, possibly on different
    // instances. Keep it in the distributed cache instead of the default single-process store.
    builder.Services.AddSingleton<IProxyGrantingTicketStore, DistributedCacheProxyGrantingTicketStore>();
    builder.Services.AddOptions<CasAuthenticationOptions>(CasDefaults.AuthenticationType)
        .Configure<IProxyGrantingTicketStore>((options, store) => options.ProxyGrantingTicketStore = store);
}

if (singleLogout)
{
    builder.Services.AddSingleton<ITicketStore, DistributedCacheTicketStore>();
    builder.Services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
        .Configure<ITicketStore>((o, t) => o.SessionStore = t);
}

builder.Services.AddRazorPages();
builder.Services.AddAuthorization(options =>
{
    // Globally Require Authenticated Users
    options.FallbackPolicy = options.DefaultPolicy;
});
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie()
    .AddCAS(options =>
    {
        options.CasServerUrlBase = builder.Configuration["CAS:ServerUrlBase"]!;
        // required for CasSingleLogoutMiddleware
        options.SaveTokens = singleLogout || builder.Configuration.GetValue("CAS:SaveTokens", false);
        // CAS /login parameters; Renew and Gateway are mutually exclusive
        options.Renew = builder.Configuration.GetValue("CAS:Renew", false);
        options.Gateway = builder.Configuration.GetValue("CAS:Gateway", false);
        options.Method = builder.Configuration["CAS:Method"];
        options.Locale = builder.Configuration["CAS:Locale"];
        // The resulting URL must be reachable by the CAS server over HTTPS. The handler gives the ticket to
        // OnCreatingTicket (context.ProxyGrantingTicket) and, with SaveTokens, saves it with the session.
        if (requestProxyGrantingTicket)
        {
            options.ProxyCallbackPath = proxyCallbackPath;
        }

        options.Events.OnCreatingTicket = context =>
        {
            if (context.Identity == null)
                return Task.CompletedTask;
            // Map claims from assertion
            var assertion = context.Assertion;
            context.Identity.AddClaim(new Claim("auth_scheme", CasDefaults.AuthenticationType));
            context.Identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, assertion.PrincipalName));
            if (assertion.Attributes.TryGetValue("display_name", out var displayName) &&
                !string.IsNullOrWhiteSpace(displayName))
            {
                context.Identity.AddClaim(new Claim(ClaimTypes.Name, displayName!));
            }

            if (assertion.Attributes.TryGetValue("cn", out var fullName) &&
                !string.IsNullOrWhiteSpace(fullName))
            {
                context.Identity.AddClaim(new Claim(ClaimTypes.Name, fullName!));
            }

            if (assertion.Attributes.TryGetValue("email", out var email) && !string.IsNullOrWhiteSpace(email))
            {
                context.Identity.AddClaim(new Claim(ClaimTypes.Email, email!));
            }

            return Task.CompletedTask;
        };
        options.Events.OnRemoteFailure = context =>
        {
            var failure = context.Failure;
            if (!string.IsNullOrWhiteSpace(failure?.Message))
            {
                var logger = context.HttpContext.RequestServices
                    .GetRequiredService<ILogger<CasAuthenticationHandler>>();
                logger.LogError(failure, "{Exception}", failure.Message);
            }

            context.Response.Redirect("/Account/ExternalLoginFailure");
            context.HandleResponse();
            return Task.CompletedTask;
        };
    })
    .AddOpenIdConnect(options =>
    {
        options.ClientId = builder.Configuration["OIDC:ClientId"];
        options.ClientSecret = builder.Configuration["OIDC:ClientSecret"];
        options.Authority = builder.Configuration["OIDC:Authority"];
        options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
        if (Enum.TryParse<PushedAuthorizationBehavior>(
            builder.Configuration["OIDC:PushedAuthorizationBehavior"],
            ignoreCase: true,
            out var pushedAuthorizationBehavior))
        {
            options.PushedAuthorizationBehavior = pushedAuthorizationBehavior;
        }
        // required for single logout
        options.SaveTokens = builder.Configuration.GetValue("OIDC:SaveTokens", false);
        options.ResponseType = OpenIdConnectResponseType.Code;
        var scope = builder.Configuration["OIDC:Scope"];
        if (!string.IsNullOrWhiteSpace(scope))
        {
            scope.Split(" ", StringSplitOptions.RemoveEmptyEntries).ToList().ForEach(s => options.Scope.Add(s));
        }
        options.TokenValidationParameters.NameClaimType =
            builder.Configuration.GetValue("OIDC:NameClaimType", "name");
        options.Events.OnTokenValidated = context =>
        {
            if (context.Principal?.Identity is ClaimsIdentity claimIdentity)
            {
                claimIdentity.AddClaim(new Claim("auth_scheme", OpenIdConnectDefaults.AuthenticationScheme));
            }
            return Task.CompletedTask;
        };
        options.Events.OnRemoteFailure = context =>
        {
            var failure = context.Failure;
            if (!string.IsNullOrWhiteSpace(failure?.Message))
            {
                var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<OpenIdConnectHandler>>();
                logger.LogError(failure, "{Exception}", failure.Message);
            }

            context.Response.Redirect("/Account/ExternalLoginFailure");
            context.HandleResponse();
            return Task.CompletedTask;
        };
    })
    .AddSaml2(options =>
    {
        options.SPOptions.EntityId = new EntityId(builder.Configuration["SAML2:SP:EntityId"]);
        options.SPOptions.AuthenticateRequestSigningBehavior = SigningBehavior.Never;
        var signingCertPath = builder.Configuration["SAML2:SP:SigningCertificate:Path"];
        if (!string.IsNullOrWhiteSpace(signingCertPath) && File.Exists(signingCertPath))
        {
            // required for single logout
            options.SPOptions.ServiceCertificates.Add(new ServiceCertificate
            {
                Use = CertificateUse.Signing,
                Certificate = X509CertificateLoader.LoadPkcs12FromFile(
                signingCertPath,
                builder.Configuration["SAML2:SP:SigningCertificate:Pass"],
                X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet)
            });
            options.SPOptions.AuthenticateRequestSigningBehavior = SigningBehavior.IfIdpWantAuthnRequestsSigned;
        }

        options.SPOptions.TokenValidationParametersTemplate.NameClaimType = ClaimTypes.NameIdentifier;
        options.IdentityProviders.Add(
            new IdentityProvider(new EntityId(builder.Configuration["SAML2:IdP:EntityId"]), options.SPOptions)
            {
                MetadataLocation = builder.Configuration["SAML2:IdP:MetadataLocation"],
            });
        options.Notifications.AcsCommandResultCreated = (result,_) =>
        {
            if (result.Principal?.Identity is ClaimsIdentity claimIdentity)
            {
                claimIdentity.AddClaim(new Claim("auth_scheme", Saml2Defaults.Scheme));
            }
        };
        options.Notifications.MetadataCreated = (metadata, _) =>
        {
            var ssoDescriptor = metadata.RoleDescriptors.OfType<SpSsoDescriptor>().First();
            ssoDescriptor.WantAssertionsSigned = true;
        };
        // Avoid browsers downloading metadata as file
        options.Notifications.MetadataCommandResultCreated = result =>
        {
            result.ContentType = "application/xml";
            result.Headers.Remove("Content-Disposition");
        };
    });

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

app.UseHttpsRedirection();
app.MapStaticAssets().AllowAnonymous();

app.UseRouting();

if (singleLogout)
{
    // The CAS back-channel logout carries no signature of its own, so optionally only trust notifications
    // coming from the addresses the configured CAS server resolves to.
    var singleLogoutOptions = new CasSingleLogoutOptions();
    if (builder.Configuration.GetValue("CAS:TrustCasServerOnly", false))
    {
        var trustedAddresses = await Dns.GetHostAddressesAsync(
            new Uri(builder.Configuration["CAS:ServerUrlBase"]!).Host);
        // The addresses are a snapshot taken at startup: restart, or resolve on a timer, when the CAS server's
        // address can change.
        singleLogoutOptions.IsTrustedRequest = context =>
        {
            var remote = context.Connection.RemoteIpAddress;
            if (remote == null)
                return false;
            // On a dual-stack socket an IPv4 caller shows up as ::ffff:a.b.c.d
            return trustedAddresses.Contains(remote.IsIPv4MappedToIPv6 ? remote.MapToIPv4() : remote);
        };
    }

    app.UseCasSingleLogout(options: singleLogoutOptions);
}

app.UseAuthentication();
app.UseAuthorization();

app.MapRazorPages().WithStaticAssets();

app.Run();
