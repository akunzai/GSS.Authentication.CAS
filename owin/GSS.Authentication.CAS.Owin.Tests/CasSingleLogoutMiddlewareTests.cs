using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;
using Microsoft.Owin.Testing;
using Owin;
using NSubstitute;
using Xunit;

namespace GSS.Authentication.CAS.Owin.Tests
{
    public class CasSingleLogoutMiddlewareTests
    {
        private readonly DistributedCacheIAuthenticationSessionStoreOptions _options =
            new DistributedCacheIAuthenticationSessionStoreOptions();

        [Fact]
        public async Task WithoutLogoutRequest_ShouldNotRemoveTicket()
        {
            // Arrange
            var cache = Substitute.For<IDistributedCache>();
            using var server = CreateServer(cache);
            using var content = new StringContent("TEST");
            content.Headers.ContentType = null;

            // Act
            using var response = await server.HttpClient.PostAsync("/", content, TestContext.Current.CancellationToken);

            // Assert
            await cache.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task WithJsonLogoutRequest_ShouldNotRemoveTicket()
        {
            // Arrange
            var cache = Substitute.For<IDistributedCache>();
            using var server = CreateServer(cache);
            var content = new StringContent(
                JsonSerializer.Serialize(new { logoutRequest = new { ticket = Guid.NewGuid().ToString() } }),
                Encoding.UTF8,
                "application/json"
            );

            // Act
            using var response = await server.HttpClient.PostAsync("/", content, TestContext.Current.CancellationToken);

            // Assert
            await cache.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task WithFormUrlEncodedLogoutRequest_ShouldRemoveTicket()
        {
            // Arrange
            var cache = Substitute.For<IDistributedCache>();
            using var server = CreateServer(cache);
            var removedTicket = string.Empty;
            cache.RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
                .Returns(Task.CompletedTask)
                .AndDoes(x => removedTicket = x.Arg<string>());
            var ticket = Guid.NewGuid().ToString();
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["logoutRequest"] =
                    $@"<samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol"" ID=""{Guid.NewGuid()}"" Version=""2.0"" IssueInstant=""{DateTime.UtcNow:o}"">
    <saml:NameID xmlns:saml=""urn:oasis:names:tc:SAML:2.0:assertion"">@NOT_USED@</saml:NameID>
    <samlp:SessionIndex>{ticket}</samlp:SessionIndex></samlp:LogoutRequest>"
            });

            // Act
            using var response = await server.HttpClient.PostAsync("/", content, TestContext.Current.CancellationToken);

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
            using var server = CreateServer(cache);
            var ticket = Guid.NewGuid().ToString();
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["logoutRequest"] =
                    $@"<samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol"" ID=""{Guid.NewGuid()}"" Version=""2.0"" IssueInstant=""{DateTime.UtcNow:o}"">
    <samlp:SessionIndex>{ticket}</samlp:SessionIndex></samlp:LogoutRequest>"
            });
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);

            // Act
            using var response = await server.HttpClient.PostAsync("/", content, TestContext.Current.CancellationToken);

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
            using var server = CreateServer(cache);
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["logoutRequest"] =
                    $@"<samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol"" ID=""{Guid.NewGuid()}"" Version=""2.0"" IssueInstant=""{DateTime.UtcNow:o}"">
    <samlp:SessionIndex>{Guid.NewGuid()}</samlp:SessionIndex></samlp:LogoutRequest>"
            });
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);

            // Act
            using var response = await server.HttpClient.PostAsync("/", content, TestContext.Current.CancellationToken);

            // Assert
            await cache.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task WithDocumentTypeInLogoutRequest_ShouldNotRemoveTicket()
        {
            // Arrange
            var cache = Substitute.For<IDistributedCache>();
            using var server = CreateServer(cache);
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["logoutRequest"] =
                    @"<!DOCTYPE r [<!ENTITY t ""ST-from-entity"">]><samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol""><samlp:SessionIndex>&t;</samlp:SessionIndex></samlp:LogoutRequest>"
            });

            // Act
            using var response = await server.HttpClient.PostAsync("/", content, TestContext.Current.CancellationToken);

            // Assert
            await cache.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task WithOversizedBody_ShouldNotRemoveTicket()
        {
            // Arrange
            var cache = Substitute.For<IDistributedCache>();
            using var server = CreateServer(cache);
            // Not FormUrlEncodedContent: on .NET Framework it cannot encode a value this long.
            using var content = new StringContent(
                "logoutRequest=" + Uri.EscapeDataString(@"<samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol""><samlp:SessionIndex>ST-1</samlp:SessionIndex></samlp:LogoutRequest>") + "&padding=" + new string('x', 1024 * 1024),
                Encoding.ASCII, "application/x-www-form-urlencoded");
            // Reading the length makes HttpClient send it as a header.
            Assert.True(content.Headers.ContentLength > 1024 * 1024);

            // Act
            using var response = await server.HttpClient.PostAsync("/", content, TestContext.Current.CancellationToken);

            // Assert
            await cache.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task WithoutContentLength_ShouldRemoveTicketAndLeaveBodyForTheApplication()
        {
            // Arrange
            var cache = Substitute.For<IDistributedCache>();
            using var server = CreateEchoServer(cache);
            var form = "logoutRequest=" + Uri.EscapeDataString(@"<samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol""><samlp:SessionIndex>ST-1</samlp:SessionIndex></samlp:LogoutRequest>");
            using var content = new UnknownLengthFormContent(form);

            // Act
            using var response = await server.HttpClient.PostAsync("/", content, TestContext.Current.CancellationToken);

            // Assert
            await cache.Received(1).RemoveAsync(_options.CacheKeyFactory("ST-1"), Arg.Any<CancellationToken>());
            Assert.Equal(form.Length.ToString(), await response.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task WithoutContentLengthAndOversizedBody_ShouldNotRemoveTicketAndLeaveBodyForTheApplication()
        {
            // Arrange
            var cache = Substitute.For<IDistributedCache>();
            using var server = CreateEchoServer(cache);
            var form = "logoutRequest=" + Uri.EscapeDataString(@"<samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol""><samlp:SessionIndex>ST-1</samlp:SessionIndex></samlp:LogoutRequest>") + "&padding=" + new string('x', 1024 * 1024);
            using var content = new UnknownLengthFormContent(form);

            // Act
            using var response = await server.HttpClient.PostAsync("/", content, TestContext.Current.CancellationToken);

            // Assert
            await cache.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
            Assert.Equal(form.Length.ToString(), await response.Content.ReadAsStringAsync());
        }

        [Theory]
        [InlineData(0, true)]
        [InlineData(1, false)]
        public async Task WithoutContentLength_ShouldAcceptABodyUpToTheLimitOnly(int bytesOverLimit, bool removed)
        {
            // Arrange
            var cache = Substitute.For<IDistributedCache>();
            using var server = CreateEchoServer(cache);
            var form = "logoutRequest=" + Uri.EscapeDataString(@"<samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol""><samlp:SessionIndex>ST-1</samlp:SessionIndex></samlp:LogoutRequest>") + "&padding=";
            form += new string('x', 1024 * 1024 + bytesOverLimit - form.Length);
            using var content = new UnknownLengthFormContent(form);

            // Act
            using var response = await server.HttpClient.PostAsync("/", content, TestContext.Current.CancellationToken);

            // Assert
            await cache.Received(removed ? 1 : 0).RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
            Assert.Equal(form.Length.ToString(), await response.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task WithUntrustedRequest_ShouldNotRemoveTicket()
        {
            // Arrange
            var cache = Substitute.For<IDistributedCache>();
            using var server = TestServer.Create(app =>
                app.UseCasSingleLogout(
                    new DistributedCacheIAuthenticationSessionStore(cache, Options.Create(_options)),
                    new CasSingleLogoutOptions { IsTrustedRequest = _ => false }));
            var ticket = Guid.NewGuid().ToString();
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["logoutRequest"] =
                    $@"<samlp:LogoutRequest xmlns:samlp=""urn:oasis:names:tc:SAML:2.0:protocol"" ID=""{Guid.NewGuid()}"" Version=""2.0"" IssueInstant=""{DateTime.UtcNow:o}"">
    <saml:NameID xmlns:saml=""urn:oasis:names:tc:SAML:2.0:assertion"">@NOT_USED@</saml:NameID>
    <samlp:SessionIndex>{ticket}</samlp:SessionIndex></samlp:LogoutRequest>"
            });

            // Act
            using var response = await server.HttpClient.PostAsync("/", content, TestContext.Current.CancellationToken);

            // Assert
            await cache.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        }

        [Fact]
        public void SetNullIsTrustedRequest_ShouldThrowsArgumentNullException()
        {
            // Arrange
            var options = new CasSingleLogoutOptions();

            // Act & Assert
            Assert.Throws<ArgumentNullException>(() => options.IsTrustedRequest = null!);
        }

        private TestServer CreateServer(IDistributedCache cache)
        {
            return TestServer.Create(app =>
                app.UseCasSingleLogout(new DistributedCacheIAuthenticationSessionStore(cache,
                    Options.Create(_options))));
        }

        // Answers with the number of body bytes the application could still read after the middleware ran.
        private TestServer CreateEchoServer(IDistributedCache cache)
        {
            return TestServer.Create(app =>
            {
                app.UseCasSingleLogout(new DistributedCacheIAuthenticationSessionStore(cache,
                    Options.Create(_options)));
                app.Run(async context =>
                {
                    using var copy = new MemoryStream();
                    await context.Request.Body.CopyToAsync(copy);
                    await context.Response.WriteAsync(copy.Length.ToString());
                });
            });
        }

        // A form body sent without a Content-Length header, as with chunked transfer encoding.
        private sealed class UnknownLengthFormContent : HttpContent
        {
            private readonly byte[] _bytes;

            public UnknownLengthFormContent(string form)
            {
                _bytes = Encoding.ASCII.GetBytes(form);
                Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
            }

            protected override Task SerializeToStreamAsync(Stream stream, TransportContext context)
                => stream.WriteAsync(_bytes, 0, _bytes.Length);

            protected override bool TryComputeLength(out long length)
            {
                length = 0;
                return false;
            }
        }
    }
}
