using System;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace GSS.Authentication.CAS.AspNetCore.Tests;

public class CasSingleLogoutMiddlewareTests
{
    private readonly DistributedCacheTicketStoreOptions _options = new();

    [Fact]
    public async Task WithoutLogoutRequest_ShouldNotRemoveTicket()
    {
        // Arrange
        var cache = Substitute.For<IDistributedCache>();
        using var host = CreateHost(cache);
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var content = new StringContent("TEST");
        content.Headers.ContentType = null;

        // Act
        using var response = await client.PostAsync("/", content, TestContext.Current.CancellationToken);

        // Assert
        await cache.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WithJsonLogoutRequest_ShouldNotRemoveTicket()
    {
        // Arrange
        var cache = Substitute.For<IDistributedCache>();
        using var host = CreateHost(cache);
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var content = new StringContent(
            JsonSerializer.Serialize(new { logoutRequest = new { ticket = Guid.NewGuid().ToString() } }),
            Encoding.UTF8,
            "application/json"
        );

        // Act
        using var response = await client.PostAsync("/", content, TestContext.Current.CancellationToken);

        // Assert
        await cache.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WithFormUrlEncodedLogoutRequest_ShouldRemoveTicket()
    {
        // Arrange
        var cache = Substitute.For<IDistributedCache>();
        var removedTicket = string.Empty;
        cache.RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask)
            .AndDoes(x => removedTicket = x.Arg<string>());
        using var host = CreateHost(cache);
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        var ticket = Guid.NewGuid().ToString();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["logoutRequest"] =
                $@"<samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol"" ID=""{Guid.NewGuid()}"" Version=""2.0"" IssueInstant=""{DateTime.UtcNow:o}"">
    <saml:NameID xmlns:saml=""urn:oasis:names:tc:SAML:2.0:assertion"">@NOT_USED@</saml:NameID>
    <samlp:SessionIndex>{ticket}</samlp:SessionIndex></samlp:LogoutRequest>"
        });

        // Act
        using var response = await client.PostAsync("/", content, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(_options.CacheKeyFactory(ticket), removedTicket);
        await cache.Received(1).RemoveAsync(_options.CacheKeyFactory(ticket), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("application/x-www-form-urlencoded; charset=UTF-8")]
    [InlineData("application/x-www-form-urlencoded;charset=utf-8")]
    [InlineData("Application/X-WWW-Form-Urlencoded")]
    public async Task WithFormUrlEncodedLogoutRequestAndContentTypeParameters_ShouldRemoveTicket(string contentType)
    {
        // Arrange
        var cache = Substitute.For<IDistributedCache>();
        using var host = CreateHost(cache);
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        var ticket = Guid.NewGuid().ToString();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["logoutRequest"] =
                $@"<samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol"" ID=""{Guid.NewGuid()}"" Version=""2.0"" IssueInstant=""{DateTime.UtcNow:o}"">
    <samlp:SessionIndex>{ticket}</samlp:SessionIndex></samlp:LogoutRequest>"
        });
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);

        // Act
        using var response = await client.PostAsync("/", content, TestContext.Current.CancellationToken);

        // Assert
        await cache.Received(1).RemoveAsync(_options.CacheKeyFactory(ticket), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("multipart/form-data; boundary=x")]
    [InlineData("text/plain; charset=UTF-8")]
    public async Task WithOtherContentType_ShouldNotRemoveTicket(string contentType)
    {
        // Arrange
        var cache = Substitute.For<IDistributedCache>();
        using var host = CreateHost(cache);
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["logoutRequest"] =
                $@"<samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol"" ID=""{Guid.NewGuid()}"" Version=""2.0"" IssueInstant=""{DateTime.UtcNow:o}"">
    <samlp:SessionIndex>{Guid.NewGuid()}</samlp:SessionIndex></samlp:LogoutRequest>"
        });
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);

        // Act
        using var response = await client.PostAsync("/", content, TestContext.Current.CancellationToken);

        // Assert
        await cache.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WithDocumentTypeInLogoutRequest_ShouldNotRemoveTicket()
    {
        // Arrange
        var cache = Substitute.For<IDistributedCache>();
        using var host = CreateHost(cache);
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["logoutRequest"] =
                @"<!DOCTYPE r [<!ENTITY t ""ST-from-entity"">]><samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol""><samlp:SessionIndex>&t;</samlp:SessionIndex></samlp:LogoutRequest>"
        });

        // Act
        using var response = await client.PostAsync("/", content, TestContext.Current.CancellationToken);

        // Assert
        await cache.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WithOversizedBody_ShouldNotRemoveTicket()
    {
        // Arrange
        var cache = Substitute.For<IDistributedCache>();
        using var host = CreateHost(cache);
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["logoutRequest"] = @"<samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol""><samlp:SessionIndex>ST-1</samlp:SessionIndex></samlp:LogoutRequest>",
            ["padding"] = new string('x', 1024 * 1024)
        });

        // Act
        using var response = await client.PostAsync("/", content, TestContext.Current.CancellationToken);

        // Assert
        await cache.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WithUntrustedRequest_ShouldNotRemoveTicket()
    {
        // Arrange
        var cache = Substitute.For<IDistributedCache>();
        var host = new HostBuilder()
            .ConfigureWebHostDefaults(builder =>
            {
                builder.UseTestServer();
                builder.Configure(app => app.UseCasSingleLogout(
                    new DistributedCacheTicketStore(cache, Options.Create(_options)),
                    new CasSingleLogoutOptions { IsTrustedRequest = _ => false }));
            })
            .Build();
        var server = host.GetTestServer();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = server.CreateClient();
        var ticket = Guid.NewGuid().ToString();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["logoutRequest"] =
                $@"<samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol"" ID=""{Guid.NewGuid()}"" Version=""2.0"" IssueInstant=""{DateTime.UtcNow:o}"">
    <saml:NameID xmlns:saml=""urn:oasis:names:tc:SAML:2.0:assertion"">@NOT_USED@</saml:NameID>
    <samlp:SessionIndex>{ticket}</samlp:SessionIndex></samlp:LogoutRequest>"
        });

        // Act
        using var response = await client.PostAsync("/", content, TestContext.Current.CancellationToken);

        // Assert
        await cache.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RetrievedTicketStoreFromDI_ShouldNotThrows()
    {
        // Arrange
        var host = new HostBuilder()
            .ConfigureWebHostDefaults(builder =>
            {
                builder.UseTestServer();
                builder.ConfigureServices(services => services.AddSingleton(Substitute.For<ITicketStore>()));
                builder.Configure(app => app.UseCasSingleLogout());
            })
            .Build();

        // Act & Assert
        await host.StartAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void SetNullIsTrustedRequest_ShouldThrowsArgumentNullException()
    {
        // Arrange
        var options = new CasSingleLogoutOptions();

        // Act & Assert
        Assert.Throws<ArgumentNullException>(() => options.IsTrustedRequest = null!);
    }

    private IHost CreateHost(IDistributedCache cache)
    {
        return new HostBuilder()
            .ConfigureWebHostDefaults(builder =>
            {
                builder.UseTestServer();
                builder.Configure(app =>
                    app.UseCasSingleLogout(new DistributedCacheTicketStore(cache, Options.Create(_options))));
            })
            .Build();
    }
}
