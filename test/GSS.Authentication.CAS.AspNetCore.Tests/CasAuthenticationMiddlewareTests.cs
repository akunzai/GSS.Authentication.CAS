using System.Net;
using System.Security.Claims;
using GSS.Authentication.CAS.Proxy;
using GSS.Authentication.CAS.Security;
using GSS.Authentication.CAS.Validation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace GSS.Authentication.CAS.AspNetCore.Tests;

public class CasAuthenticationMiddlewareTests
{
    private const string CasServerUrlBase = "https://cas.example.org/cas";

    [Fact]
    public async Task AnonymousRequest_WithRootPath_ShouldRedirectToLoginPath()
    {
        // Arrange
        using var host = CreateHost(options => options.CasServerUrlBase = CasServerUrlBase);
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();

        // Act
        using var response = await client.GetAsync("/", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        var loginUri = QueryHelpers.AddQueryString(
            new Uri(server.BaseAddress, CookieAuthenticationDefaults.LoginPath).AbsoluteUri,
            CookieAuthenticationDefaults.ReturnUrlParameter, "/");
        Assert.Equal(loginUri, response.Headers.Location?.AbsoluteUri);
    }

    [Fact]
    public async Task AnonymousRequest_WithCallbackPath_ShouldThrows()
    {
        // Arrange
        using var host = CreateHost(options => options.CasServerUrlBase = CasServerUrlBase);
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();

        // Act
        var exception = await Record.ExceptionAsync(async () =>
        {
            // Act
            await client.GetAsync("/signin-cas", TestContext.Current.CancellationToken);
        });


        // Assert
        Assert.NotNull(exception);
        Assert.Equal("An error was encountered while handling the remote login.", exception.Message);
        Assert.Equal("The state was missing or invalid", exception.InnerException!.Message);
    }

    [Fact]
    public async Task SignInChallenge_ShouldRedirectToCasServer()
    {
        // Arrange
        using var host = CreateHost(options => options.CasServerUrlBase = CasServerUrlBase);
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();

        // Act
        using var response = await client.GetAsync(CookieAuthenticationDefaults.LoginPath,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(CasServerUrlBase, response.Headers.Location?.AbsoluteUri ?? string.Empty);
    }

    [Fact]
    public async Task SignInChallenge_WithServiceUrlBase_ShouldUseItForServiceUrl()
    {
        // Arrange
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.ServiceUrlBase = new Uri("https://app.example.org/base/");
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();

        // Act
        using var response = await client.GetAsync(CookieAuthenticationDefaults.LoginPath,
            TestContext.Current.CancellationToken);

        // Assert
        var query = QueryHelpers.ParseQuery(response.Headers.Location?.Query);
        Assert.StartsWith("https://app.example.org/base/signin-cas?state=",
            query[Constants.Parameters.Service].ToString());
    }

    [Fact]
    public async Task SignInCallback_WithServiceUrlBase_ShouldValidateAgainstItRegardlessOfRequestHost()
    {
        // Arrange
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        var ticket = Guid.NewGuid().ToString();
        var principal = new CasPrincipal(new Assertion(Guid.NewGuid().ToString()), CasDefaults.AuthenticationType);
        ticketValidator
            .ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>(), Arg.Any<string>())
            .Returns(Task.FromResult<ICasPrincipal?>(principal));
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
            options.ServiceUrlBase = new Uri("https://app.example.org/base");
            options.ProxyCallbackPath = "/proxyCallback";
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var service = query[Constants.Parameters.Service].ToString();
        var callbackUrl = QueryHelpers.AddQueryString(
            "http://other.example.net/signin-cas" + new Uri(service).Query, Constants.Parameters.Ticket, ticket);

        // Act
        using var signInRequest = challengeResponse.GetRequestWithCookies(callbackUrl);
        await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);

        // Assert
        await ticketValidator.Received(1).ValidateAsync(ticket, service, Arg.Any<CancellationToken>(),
            "https://app.example.org/base/proxyCallback");
    }

    [Fact]
    public async Task SignOut_WithServiceUrlBase_ShouldUseItForSignedOutCallback()
    {
        // Arrange
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.ServiceUrlBase = new Uri("https://app.example.org/base");
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();

        // Act
        using var response = await client.GetAsync("/cas-signout", TestContext.Current.CancellationToken);

        // Assert
        var query = QueryHelpers.ParseQuery(response.Headers.Location?.Query);
        Assert.StartsWith("https://app.example.org/base/signout-callback-cas?state=",
            query[Constants.Parameters.Service].ToString());
    }

    [Fact]
    public async Task SignInChallenge_WithTrailingSlashInCasServerUrlBase_ShouldNotProduceDoubleSlash()
    {
        // Arrange
        using var host = CreateHost(options => options.CasServerUrlBase = CasServerUrlBase + "/");
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();

        // Act
        using var response = await client.GetAsync(CookieAuthenticationDefaults.LoginPath,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith(CasServerUrlBase + Constants.Paths.Login + "?",
            response.Headers.Location?.AbsoluteUri ?? string.Empty);
    }

    [Fact]
    public async Task SignInChallenge_WithRenewMethodLocale_ShouldAppendQueryParametersWithoutGateway()
    {
        // Arrange
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.Renew = true;
            options.Method = "POST";
            options.Locale = "zh_TW";
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();

        // Act
        using var response = await client.GetAsync(CookieAuthenticationDefaults.LoginPath,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var query = QueryHelpers.ParseQuery(response.Headers.Location?.Query);
        Assert.Equal("true", query[Constants.Parameters.Renew]);
        Assert.Equal("POST", query[Constants.Parameters.Method]);
        Assert.Equal("zh_TW", query[Constants.Parameters.Locale]);
        Assert.False(query.ContainsKey(Constants.Parameters.Gateway));
    }

    [Fact]
    public async Task SignInChallenge_WithWhitespaceMethodAndLocale_ShouldNotAppendQueryParameters()
    {
        // Arrange
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.Method = " ";
            options.Locale = "\t";
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();

        // Act
        using var response = await client.GetAsync(CookieAuthenticationDefaults.LoginPath,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var query = QueryHelpers.ParseQuery(response.Headers.Location?.Query);
        Assert.False(query.ContainsKey(Constants.Parameters.Method));
        Assert.False(query.ContainsKey(Constants.Parameters.Locale));
    }

    [Fact]
    public async Task SignInChallenge_WithPaddedMethodAndLocale_ShouldAppendTrimmedQueryParameters()
    {
        // Arrange
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.Method = " POST ";
            options.Locale = " zh_TW ";
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();

        // Act
        using var response = await client.GetAsync(CookieAuthenticationDefaults.LoginPath,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var query = QueryHelpers.ParseQuery(response.Headers.Location?.Query);
        Assert.Equal("POST", query[Constants.Parameters.Method]);
        Assert.Equal("zh_TW", query[Constants.Parameters.Locale]);
    }

    [Fact]
    public async Task SignInChallenge_WithGateway_ShouldAppendGatewayQueryParameter()
    {
        // Arrange
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.Gateway = true;
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();

        // Act
        using var response = await client.GetAsync(CookieAuthenticationDefaults.LoginPath,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var query = QueryHelpers.ParseQuery(response.Headers.Location?.Query);
        Assert.Equal("true", query[Constants.Parameters.Gateway]);
        Assert.False(query.ContainsKey(Constants.Parameters.Renew));
    }

    [Fact]
    public async Task SignInChallenge_WithoutTicketInCallbackQuery_ShouldThrows()
    {
        // Arrange
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket,
                string.Empty);

        var exception = await Record.ExceptionAsync(async () =>
        {
            // Act
            using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
            await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);
        });

        // Assert
        Assert.NotNull(exception);
        Assert.Equal("An error was encountered while handling the remote login.", exception.Message);
        Assert.Equal("Missing ticket parameter from query", exception.InnerException!.Message);
    }

    [Fact]
    public async Task SignInChallenge_WithoutValidPrincipal_ShouldThrows()
    {
        // Arrange
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        var ticket = Guid.NewGuid().ToString();
        ticketValidator
            .ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ICasPrincipal?>(null));
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket, ticket);

        var exception = await Record.ExceptionAsync(async () =>
        {
            // Act
            using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
            await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);
        });

        // Assert
        Assert.NotNull(exception);
        Assert.Equal("An error was encountered while handling the remote login.", exception.Message);
        Assert.Contains("Missing principal from", exception.InnerException!.Message);
    }

    [Fact]
    public async Task SignInChallenge_WithValidTicketAndPrincipal_ShouldResponseWithAuthCookies()
    {
        // Arrange
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        var ticket = Guid.NewGuid().ToString();
        var principal = new CasPrincipal(new Assertion(Guid.NewGuid().ToString()), CasDefaults.AuthenticationType);
        ticketValidator
            .ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ICasPrincipal?>(principal));
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
            options.Events = new CasEvents
            {
                OnCreatingTicket = context =>
                {
                    var assertion = context.Assertion;
                    if (context.Principal?.Identity is not ClaimsIdentity identity)
                        return Task.CompletedTask;
                    identity.AddClaim(new Claim(identity.NameClaimType, assertion.PrincipalName));
                    return Task.CompletedTask;
                }
            };
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket, ticket);

        // Act
        using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
        using var signInResponse = await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Found, signInResponse.StatusCode);
        var cookies = signInResponse.Headers.GetValues("Set-Cookie").ToList();
        Assert.Equal(2, cookies.Count);
        Assert.Contains(cookies,
            x => x.StartsWith(CookieAuthenticationDefaults.CookiePrefix +
                              CookieAuthenticationDefaults.AuthenticationScheme));
        Assert.Contains(cookies, x => x.StartsWith($"{CookieAuthenticationDefaults.CookiePrefix}Correlation"));
        Assert.Equal("/", signInResponse.Headers.Location?.OriginalString);

        using var authorizedRequest = signInResponse.GetRequestWithCookies("/");
        using var authorizedResponse = await client.SendAsync(authorizedRequest, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, authorizedResponse.StatusCode);
        var bodyText = await authorizedResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(principal.GetPrincipalName(), bodyText);
        await ticketValidator
            .Received(1).ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProxyCallback_WithPgtIdAndPgtIou_ShouldStoreInProxyGrantingTicketStore()
    {
        // Arrange
        var store = new InMemoryProxyGrantingTicketStore();
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.ProxyCallbackPath = "/proxyCallback";
            options.ProxyGrantingTicketStore = store;
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();

        // Act
        using var response = await client.GetAsync("/proxyCallback?pgtId=PGT-1-abc&pgtIou=PGTIOU-1-abc",
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("PGT-1-abc", await store.GetAsync("PGTIOU-1-abc", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ProxyCallback_WithPost_ShouldNotStore()
    {
        // Arrange
        var store = new InMemoryProxyGrantingTicketStore();
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.ProxyCallbackPath = "/proxyCallback";
            options.ProxyGrantingTicketStore = store;
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var content = new StringContent(string.Empty);

        // Act
        using var response = await client.PostAsync("/proxyCallback?pgtId=PGT-1-abc&pgtIou=PGTIOU-1-abc", content,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Null(await store.GetAsync("PGTIOU-1-abc", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(1025, 10)]
    [InlineData(10, 1025)]
    public async Task ProxyCallback_WithOverlongValue_ShouldNotStore(int pgtIdLength, int pgtIouLength)
    {
        // Arrange
        var store = Substitute.For<IProxyGrantingTicketStore>();
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.ProxyCallbackPath = "/proxyCallback";
            options.ProxyGrantingTicketStore = store;
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        var pgtId = new string('a', pgtIdLength);
        var pgtIou = new string('b', pgtIouLength);

        // Act
        using var response = await client.GetAsync($"/proxyCallback?pgtId={pgtId}&pgtIou={pgtIou}",
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await store.DidNotReceive().StoreAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SignIn_WithProxyGrantingTicketIou_ShouldRedeemProxyGrantingTicketAndRemoveItFromStore()
    {
        // Arrange
        var store = new InMemoryProxyGrantingTicketStore();
        await store.StoreAsync("PGTIOU-1-abc", "PGT-1-abc", TestContext.Current.CancellationToken);
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        var ticket = Guid.NewGuid().ToString();
        var principal = new CasPrincipal(
            new Assertion(Guid.NewGuid().ToString(), proxyGrantingTicketIou: "PGTIOU-1-abc"),
            CasDefaults.AuthenticationType);
        ticketValidator
            .ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>(), Arg.Any<string>())
            .Returns(Task.FromResult<ICasPrincipal?>(principal));
        string? fromContext = null;
        string? fromProperties = null;
        string? serviceTicket = null;
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
            options.ProxyCallbackPath = "/proxyCallback";
            options.ProxyGrantingTicketStore = store;
            options.SaveTokens = true;
            options.Events = new CasEvents
            {
                OnCreatingTicket = context =>
                {
                    fromContext = context.ProxyGrantingTicket;
                    fromProperties = context.Properties!.GetProxyGrantingTicket();
                    serviceTicket = context.Properties!.GetServiceTicket();
                    return Task.CompletedTask;
                }
            };
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket, ticket);

        // Act
        using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
        await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("PGT-1-abc", fromContext);
        Assert.Equal("PGT-1-abc", fromProperties);
        Assert.Equal(ticket, serviceTicket);
        Assert.Null(await store.GetAsync("PGTIOU-1-abc", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SignIn_WhenProxyGrantingTicketStoreThrows_ShouldSignInWithoutProxyGrantingTicket()
    {
        // Arrange
        var store = Substitute.For<IProxyGrantingTicketStore>();
        store.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("store unavailable"));
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        var ticket = Guid.NewGuid().ToString();
        var principal = new CasPrincipal(
            new Assertion(Guid.NewGuid().ToString(), proxyGrantingTicketIou: "PGTIOU-1-abc"),
            CasDefaults.AuthenticationType);
        ticketValidator
            .ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>(), Arg.Any<string>())
            .Returns(Task.FromResult<ICasPrincipal?>(principal));
        string? fromContext = null;
        string? fromProperties = null;
        string? serviceTicket = null;
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
            options.ProxyCallbackPath = "/proxyCallback";
            options.ProxyGrantingTicketStore = store;
            options.SaveTokens = true;
            options.Events = new CasEvents
            {
                OnCreatingTicket = context =>
                {
                    fromContext = context.ProxyGrantingTicket;
                    fromProperties = context.Properties!.GetProxyGrantingTicket();
                    serviceTicket = context.Properties!.GetServiceTicket();
                    return Task.CompletedTask;
                }
            };
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket, ticket);

        // Act
        using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
        using var signInResponse = await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Redirect, signInResponse.StatusCode);
        Assert.Null(fromContext);
        Assert.Null(fromProperties);
        Assert.Equal(ticket, serviceTicket);
    }

    [Fact]
    public async Task SignInChallenge_WithProxyCallbackPathConfigured_ShouldRequestProxyGrantingTicket()
    {
        // Arrange
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        var ticket = Guid.NewGuid().ToString();
        var principal = new CasPrincipal(new Assertion(Guid.NewGuid().ToString()), CasDefaults.AuthenticationType);
        ticketValidator
            .ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>(), Arg.Any<string>())
            .Returns(Task.FromResult<ICasPrincipal?>(principal));
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
            options.ProxyCallbackPath = "/proxyCallback";
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket, ticket);

        // Act
        using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
        await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);

        // Assert
        await ticketValidator.Received(1).ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>(),
            Arg.Is<string>(url => url != null && url.EndsWith("/proxyCallback", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task SignInChallenge_WithValidatingException_ShouldThrows()
    {
        // Arrange
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        var ticket = Guid.NewGuid().ToString();
        ticketValidator
            .ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new NotSupportedException("test"));
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket, ticket);

        var exception = await Record.ExceptionAsync(async () =>
        {
            // Act
            using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
            await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);
        });

        // Assert
        Assert.NotNull(exception);
        Assert.Equal("An error was encountered while handling the remote login.", exception.Message);
        Assert.IsType<NotSupportedException>(exception.InnerException);
        Assert.Equal("test", exception.InnerException!.Message);
    }

    [Fact]
    public async Task SignInChallenge_WithValidatingExceptionAndHandledResponse_ShouldRedirectToAccessDeniedPath()
    {
        // Arrange
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        var ticket = Guid.NewGuid().ToString();
        ticketValidator
            .ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new NotSupportedException("test"));
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
            options.Events = new CasEvents
            {
                OnRemoteFailure = context =>
                {
                    context.Response.Redirect(CookieAuthenticationDefaults.AccessDeniedPath);
                    context.HandleResponse();
                    return Task.CompletedTask;
                }
            };
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket, ticket);

        // Act
        using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
        using var signInResponse = await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Found, signInResponse.StatusCode);
        Assert.Equal(CookieAuthenticationDefaults.AccessDeniedPath, signInResponse.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task SignInChallenge_WithTicketCreatingException_ShouldThrows()
    {
        // Arrange
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        var ticket = Guid.NewGuid().ToString();
        var principal = new CasPrincipal(new Assertion(Guid.NewGuid().ToString()), CasDefaults.AuthenticationType);
        ticketValidator
            .ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ICasPrincipal?>(principal));
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
            options.Events = new CasEvents { OnCreatingTicket = _ => throw new NotSupportedException("test") };
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket, ticket);

        var exception = await Record.ExceptionAsync(async () =>
        {
            // Act
            using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
            await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);
        });

        // Assert
        Assert.NotNull(exception);
        Assert.Equal("An error was encountered while handling the remote login.", exception.Message);
        Assert.IsType<NotSupportedException>(exception.InnerException);
        Assert.Equal("test", exception.InnerException!.Message);
    }

    [Fact]
    public async Task SignInChallenge_WithTicketCreatingExceptionAndHandledResponse_ShouldRedirectToAccessDeniedPath()
    {
        // Arrange
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.Events = new CasEvents
            {
                OnCreatingTicket = _ => throw new NotSupportedException("test"),
                OnRemoteFailure = context =>
                {
                    context.Response.Redirect(CookieAuthenticationDefaults.AccessDeniedPath);
                    context.HandleResponse();
                    return Task.CompletedTask;
                }
            };
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        var ticket = Guid.NewGuid().ToString();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket, ticket);

        // Act
        using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
        using var signInResponse = await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Found, signInResponse.StatusCode);
        Assert.Equal(CookieAuthenticationDefaults.AccessDeniedPath, signInResponse.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task SingleSignOut_ShouldRedirectToCasServer()
    {
        // Arrange
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        var ticket = Guid.NewGuid().ToString();
        var principal = new CasPrincipal(new Assertion(Guid.NewGuid().ToString()), CasDefaults.AuthenticationType);
        ticketValidator
            .ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ICasPrincipal?>(principal));
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
            options.Events = new CasEvents
            {
                OnCreatingTicket = context =>
                {
                    var assertion = context.Assertion;
                    if (context.Principal?.Identity is not ClaimsIdentity identity)
                        return Task.CompletedTask;
                    identity.AddClaim(new Claim(identity.NameClaimType, assertion.PrincipalName));
                    return Task.CompletedTask;
                }
            };
        }, options =>
        {
            options.Events.OnSigningOut = async context =>
            {
                var authService = context.HttpContext.RequestServices.GetRequiredService<IAuthenticationService>();
                var result = await authService.AuthenticateAsync(context.HttpContext, null);
                var authScheme = result.Properties?.Items[".AuthScheme"];
                if (string.Equals(authScheme, CasDefaults.AuthenticationType))
                {
                    options.CookieManager.DeleteCookie(context.HttpContext, options.Cookie.Name!,
                        context.CookieOptions);
                    await context.HttpContext.SignOutAsync(authScheme);
                }
            };
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket, ticket);
        using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
        using var signInResponse = await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);
        var signOutRequest = signInResponse.GetRequestWithCookies(CookieAuthenticationDefaults.LogoutPath);

        // Act
        using var signOutResponse = await client.SendAsync(signOutRequest, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Found, signOutResponse.StatusCode);
        var cookie = signOutResponse.Headers.GetValues("Set-Cookie").Single();
        Assert.StartsWith(".AspNetCore.Cookies=;", cookie);
        var callbackUrl = QueryHelpers.AddQueryString("http://localhost/signout-callback-cas", "state", string.Empty);
        var expectedUrlPrefix =
            QueryHelpers.AddQueryString(CasServerUrlBase + Constants.Paths.Logout, "service", callbackUrl);
        Assert.StartsWith(expectedUrlPrefix, signOutResponse.Headers.Location?.AbsoluteUri ?? string.Empty);
        await ticketValidator
            .Received(1).ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SignInChallenge_WithoutCorrelationCookie_ShouldThrows()
    {
        // Arrange
        using var host = CreateHost(options => options.CasServerUrlBase = CasServerUrlBase);
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var callbackUrl = query[Constants.Parameters.Service].ToString();

        var exception = await Record.ExceptionAsync(async () =>
        {
            // Act
            await client.GetAsync(callbackUrl, TestContext.Current.CancellationToken);
        });

        // Assert
        Assert.NotNull(exception);
        Assert.Equal("An error was encountered while handling the remote login.", exception.Message);
        Assert.Equal("Correlation failed", exception.InnerException!.Message);
    }

    [Fact]
    public async Task SignInChallenge_WithSaveTokens_ShouldStoreServiceTicket()
    {
        // Arrange
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        var ticket = Guid.NewGuid().ToString();
        var principal = new CasPrincipal(new Assertion(Guid.NewGuid().ToString()), CasDefaults.AuthenticationType);
        ticketValidator
            .ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ICasPrincipal?>(principal));
        string? savedTicket = null;
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
            options.SaveTokens = true;
            options.Events = new CasEvents
            {
                OnCreatingTicket = context =>
                {
                    savedTicket = context.Properties.GetServiceTicket();
                    return Task.CompletedTask;
                }
            };
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync(CookieAuthenticationDefaults.LoginPath, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket, ticket);

        // Act
        using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
        using var signInResponse = await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Found, signInResponse.StatusCode);
        Assert.Equal(ticket, savedTicket);
    }

    [Fact]
    public async Task SignInChallenge_WithoutRedirectUri_ShouldReturnToCurrentPath()
    {
        // Arrange
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        var ticket = Guid.NewGuid().ToString();
        var principal = new CasPrincipal(new Assertion(Guid.NewGuid().ToString()), CasDefaults.AuthenticationType);
        ticketValidator
            .ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ICasPrincipal?>(principal));
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync("/challenge", TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket, ticket);

        // Act
        using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
        using var signInResponse = await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Found, signInResponse.StatusCode);
        Assert.Equal("/challenge", signInResponse.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task SingleSignOutCallback_WithState_ShouldRedirectToSignedOutRedirectUri()
    {
        // Arrange
        const string signedOutRedirectUri = "https://app.example.org/logged-out";
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.SignedOutRedirectUri = signedOutRedirectUri;
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var signOutResponse =
            await client.GetAsync("/cas-signout", TestContext.Current.CancellationToken);
        var logoutQuery = QueryHelpers.ParseQuery(signOutResponse.Headers.Location?.Query);
        var callbackUrl = logoutQuery[Constants.Parameters.Service].ToString();

        // Act
        using var callbackResponse = await client.GetAsync(callbackUrl, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Found, callbackResponse.StatusCode);
        Assert.Equal(signedOutRedirectUri, callbackResponse.Headers.Location?.AbsoluteUri);
    }

    [Theory]
    [InlineData("//other.example/path")]
    [InlineData("/\\other.example/path")]
    public async Task SignInChallenge_OnPathThatReadsAsAnotherHost_ShouldNotReturnToThatHost(string path)
    {
        // Arrange: a browser reads a Location of //other.example/path as a URL on other.example
        var ticketValidator = Substitute.For<IServiceTicketValidator>();
        var ticket = Guid.NewGuid().ToString();
        var principal = new CasPrincipal(new Assertion(Guid.NewGuid().ToString()), CasDefaults.AuthenticationType);
        ticketValidator
            .ValidateAsync(ticket, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ICasPrincipal?>(principal));
        using var host = CreateHost(options =>
        {
            options.ServiceTicketValidator = ticketValidator;
            options.CasServerUrlBase = CasServerUrlBase;
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync("http://localhost" + path, TestContext.Current.CancellationToken);
        var query = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var validateUrl =
            QueryHelpers.AddQueryString(query[Constants.Parameters.Service]!, Constants.Parameters.Ticket, ticket);

        // Act
        using var signInRequest = challengeResponse.GetRequestWithCookies(validateUrl);
        using var signInResponse = await client.SendAsync(signInRequest, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Found, signInResponse.StatusCode);
        var location = signInResponse.Headers.Location?.OriginalString;
        Assert.StartsWith("http://localhost/", location, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SingleSignOutCallback_WithSignInState_ShouldRedirectToSignedOutRedirectUri()
    {
        // Arrange: a state issued for a sign-in challenge, replayed at the sign-out callback
        const string signedOutRedirectUri = "/logged-out";
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.SignedOutRedirectUri = signedOutRedirectUri;
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var challengeResponse =
            await client.GetAsync("/challenge", TestContext.Current.CancellationToken);
        var loginQuery = QueryHelpers.ParseQuery(challengeResponse.Headers.Location?.Query);
        var signInState = QueryHelpers.ParseQuery(new Uri(loginQuery[Constants.Parameters.Service].ToString()).Query)
            ["state"].ToString();
        Assert.NotEmpty(signInState);

        // Act
        using var response = await client.GetAsync(
            QueryHelpers.AddQueryString("/signout-callback-cas", "state", signInState),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal(signedOutRedirectUri, response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task SingleSignOutCallback_WithoutState_ShouldRedirectToSignedOutRedirectUri()
    {
        // Arrange
        const string signedOutRedirectUri = "/logged-out";
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.SignedOutRedirectUri = signedOutRedirectUri;
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();

        // Act
        using var response =
            await client.GetAsync("/signout-callback-cas", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal(signedOutRedirectUri, response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task SingleSignOut_WhenRedirectHandled_ShouldSkipCasLogout()
    {
        // Arrange
        const string customLogoutPath = "/custom-signout";
        using var host = CreateHost(options =>
        {
            options.CasServerUrlBase = CasServerUrlBase;
            options.Events = new CasEvents
            {
                OnRedirectToIdentityProviderForSignOut = context =>
                {
                    context.Response.Redirect(customLogoutPath);
                    context.HandleResponse();
                    return Task.CompletedTask;
                }
            };
        });
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();

        // Act
        using var response = await client.GetAsync("/cas-signout", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal(customLogoutPath, response.Headers.Location?.OriginalString);
    }

    private static IHost CreateHost(Action<CasAuthenticationOptions> configureOptions,
        Action<CookieAuthenticationOptions>? configureCookie = null)
    {
        return new HostBuilder()
            .ConfigureServices(services =>
            {
                var authBuilder = services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                    .AddCAS(configureOptions);
                if (configureCookie != null)
                {
                    authBuilder.AddCookie(configureCookie);
                }
                else
                {
                    authBuilder.AddCookie();
                }
            })
            .ConfigureWebHost(webHostBuilder =>
            {
                webHostBuilder
                    .UseTestServer()
                    .Configure(app =>
                    {
                        app.UseAuthentication();
                        app.Map(CookieAuthenticationDefaults.LoginPath, signInApp =>
                        {
                            signInApp.Run(async context =>
                            {
                                await context.ChallengeAsync(CasDefaults.AuthenticationType,
                                    new AuthenticationProperties { RedirectUri = "/" });
                            });
                        });
                        app.Map("/challenge", challengeApp =>
                        {
                            challengeApp.Run(async context =>
                            {
                                await context.ChallengeAsync(CasDefaults.AuthenticationType);
                            });
                        });
                        // A path a browser would read as another host when it comes back in a Location header.
                        app.MapWhen(
                            context => context.Request.Path.Value is { } value
                                       && (value.StartsWith("//", StringComparison.Ordinal)
                                           || value.StartsWith("/\\", StringComparison.Ordinal)),
                            hostLikeApp => hostLikeApp.Run(async context =>
                            {
                                await context.ChallengeAsync(CasDefaults.AuthenticationType);
                            }));
                        app.Map("/cas-signout", casSignOutApp =>
                        {
                            casSignOutApp.Run(async context =>
                            {
                                await context.SignOutAsync(CasDefaults.AuthenticationType);
                            });
                        });
                        app.Map(CookieAuthenticationDefaults.LogoutPath, signOutApp =>
                        {
                            signOutApp.Run(async context =>
                            {
                                await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                            });
                        });
                        app.Run(async context =>
                        {
                            // Deny anonymous request beyond this point.
                            if (!context.User.Identities.Any(identity => identity.IsAuthenticated))
                            {
                                // This is what [Authorize] calls
                                // The cookie middleware will intercept this 401 and redirect to LoginPath
                                await context.ChallengeAsync();
                                return;
                            }

                            // Display authenticated principal name
                            if (context.User.Identity is ClaimsIdentity claimsIdentity)
                            {
                                await context.Response
                                    .WriteAsync(claimsIdentity.FindFirst(claimsIdentity.NameClaimType)?.Value ??
                                                string.Empty);
                            }
                        });
                    });
            }).Build();
    }
}
