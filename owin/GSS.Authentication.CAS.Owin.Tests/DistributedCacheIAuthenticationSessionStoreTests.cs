using System.Security.Claims;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.Owin.Security;
using Xunit;

namespace GSS.Authentication.CAS.Owin.Tests
{
    public class DistributedCacheIAuthenticationSessionStoreTests
    {
        private static readonly IDistributedCache _cache =
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

        private readonly DistributedCacheIAuthenticationSessionStore _sessionStore;
        private readonly DistributedCacheIAuthenticationSessionStoreOptions _options;

        public DistributedCacheIAuthenticationSessionStoreTests()
        {
            _options = new DistributedCacheIAuthenticationSessionStoreOptions();
            _sessionStore = new DistributedCacheIAuthenticationSessionStore(_cache, Options.Create(_options));
        }

        [Fact]
        public async Task StoreWithServiceTicket_ShouldStoreItAsTicketId()
        {
            // Arrange
            var expected = GenerateNewTicket();
            var serviceTicket = Guid.NewGuid().ToString();
            expected.Properties.SetServiceTicket(serviceTicket);

            // Act
            var key = await _sessionStore.StoreAsync(expected);

            // Assert
            Assert.NotNull(key);
            Assert.Equal(serviceTicket, key);
        }

        [Fact]
        public async Task StoreWithoutServiceTicket_ShouldGenerateNewTicketId()
        {
            // Arrange
            var expected = GenerateNewTicket();

            // Act
            var key = await _sessionStore.StoreAsync(expected);

            // Assert
            Assert.NotNull(key);
        }

        [Fact]
        public async Task RenewWithNotExistKey_ShouldStoreNewEntry()
        {
            // Arrange
            var key = Guid.NewGuid().ToString();
            var expected = GenerateNewTicket();

            // Act
            await _sessionStore.RenewAsync(key, expected);

            // Assert
            var ignored = await _sessionStore.RetrieveAsync(_options.TicketIdFactory(expected));
            Assert.Null(ignored);
            var actual = await _sessionStore.RetrieveAsync(key);
            Assert.NotNull(actual);
        }

        [Fact]
        public async Task RenewWithExistKey_ShouldNotRemoveExistEntry()
        {
            // Arrange
            var existEntry = GenerateNewTicket();
            var serviceTicket = Guid.NewGuid().ToString();
            existEntry.Properties.SetServiceTicket(serviceTicket);

            var key = await _sessionStore.StoreAsync(existEntry);
            var newEntry = GenerateNewTicket();

            // Act
            await _sessionStore.RenewAsync(key, newEntry);

            // Assert
            var exist = await _sessionStore.RetrieveAsync(_options.TicketIdFactory(existEntry));
            Assert.NotNull(exist);
            var actual = await _sessionStore.RetrieveAsync(key);
            Assert.NotNull(actual);
        }

        [Fact]
        public async Task RetrieveWithExistKey_ShouldReturnEntry()
        {
            // Arrange
            var expected = GenerateNewTicket();
            var serviceTicket = Guid.NewGuid().ToString();
            expected.Properties.SetServiceTicket(serviceTicket);
            expected.Properties.IssuedUtc = DateTimeOffset.UtcNow;
            expected.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(30);
            var key = await _sessionStore.StoreAsync(expected);

            // Act
            var actual = await _sessionStore.RetrieveAsync(key);

            // Assert
            Assert.NotNull(actual);
            Assert.Equal(expected.Identity.AuthenticationType, actual.Identity.AuthenticationType);
            Assert.Equal(_options.TicketIdFactory(expected), _options.TicketIdFactory(actual));
            Assert.Equal(expected.Identity?.Name,
                actual.Identity?.Name);
            Assert.Equal(expected.Properties.IssuedUtc, actual.Properties.IssuedUtc);
            Assert.Equal(expected.Properties.ExpiresUtc, actual.Properties.ExpiresUtc);
        }

        [Fact]
        public async Task RemoveWithExistKey_ShouldRemoveEntry()
        {
            // Arrange
            var expected = GenerateNewTicket();
            var key = await _sessionStore.StoreAsync(expected);

            // Act
            await _sessionStore.RemoveAsync(key);

            // Assert
            var actual = await _sessionStore.RetrieveAsync(key);
            Assert.Null(actual);
        }

        [Fact]
        public async Task RenewAfterRemove_WithServiceTicketOfRemovedSession_ShouldNotRestoreIt()
        {
            // Arrange: a request that started before the logout notification still holds the old ticket
            var serviceTicket = Guid.NewGuid().ToString();
            var ticket = GenerateNewTicket(t => t.Properties.SetServiceTicket(serviceTicket));
            var key = await _sessionStore.StoreAsync(ticket);
            await _sessionStore.RemoveAsync(serviceTicket);

            // Act
            await _sessionStore.RenewAsync(key, ticket);

            // Assert
            Assert.Null(await _sessionStore.RetrieveAsync(key));
        }

        [Fact]
        public async Task RenewAfterRemove_WithNewServiceTicket_ShouldStoreTheNewSession()
        {
            // Arrange: after a logout notification the browser signs in again and still presents its old cookie
            var firstServiceTicket = Guid.NewGuid().ToString();
            var key = await _sessionStore.StoreAsync(
                GenerateNewTicket(t => t.Properties.SetServiceTicket(firstServiceTicket)));
            await _sessionStore.RemoveAsync(firstServiceTicket);

            // Act
            await _sessionStore.RenewAsync(key,
                GenerateNewTicket(t => t.Properties.SetServiceTicket(Guid.NewGuid().ToString())));

            // Assert
            Assert.NotNull(await _sessionStore.RetrieveAsync(key));
        }

        [Fact]
        public async Task RetrieveAfterRemove_ShouldReturnNull()
        {
            // Arrange
            var serviceTicket = Guid.NewGuid().ToString();
            var key = await _sessionStore.StoreAsync(
                GenerateNewTicket(t => t.Properties.SetServiceTicket(serviceTicket)));

            // Act
            await _sessionStore.RemoveAsync(key);

            // Assert
            Assert.Null(await _sessionStore.RetrieveAsync(key));
        }

        [Fact]
        public async Task RemoveTwice_ShouldStillRefuseToRenewTheRemovedSession()
        {
            // Arrange
            var serviceTicket = Guid.NewGuid().ToString();
            var ticket = GenerateNewTicket(t => t.Properties.SetServiceTicket(serviceTicket));
            var key = await _sessionStore.StoreAsync(ticket);
            await _sessionStore.RemoveAsync(serviceTicket);
            await _sessionStore.RemoveAsync(serviceTicket);

            // Act
            await _sessionStore.RenewAsync(key, ticket);

            // Assert
            Assert.Null(await _sessionStore.RetrieveAsync(key));
        }

        [Fact]
        public async Task RenewAfterRemove_WithoutServiceTicket_ShouldStoreEntry()
        {
            // Arrange: without SaveTokens there is no service ticket to tell sessions apart, so nothing is refused
            var ticket = GenerateNewTicket();
            var key = await _sessionStore.StoreAsync(ticket);
            await _sessionStore.RemoveAsync(key);

            // Act
            await _sessionStore.RenewAsync(key, ticket);

            // Assert
            Assert.NotNull(await _sessionStore.RetrieveAsync(key));
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("null")]
        [InlineData("not json")]
        public async Task RemoveEntryThatIsNotATicket_ShouldRemoveItWithoutThrowing(string stored)
        {
            // Arrange
            var key = Guid.NewGuid().ToString();
            await _cache.SetAsync(_options.CacheKeyFactory(key), System.Text.Encoding.UTF8.GetBytes(stored),
                new DistributedCacheEntryOptions(), TestContext.Current.CancellationToken);

            // Act
            await _sessionStore.RemoveAsync(key);

            // Assert
            Assert.Null(await _cache.GetAsync(_options.CacheKeyFactory(key), TestContext.Current.CancellationToken));
        }

        private static AuthenticationTicket GenerateNewTicket(Action<AuthenticationTicket>? setupAction = null)
        {
            var ticket = new AuthenticationTicket(
                new ClaimsIdentity(
                    new[] { new Claim(ClaimTypes.Name, "TEST") }),
                new AuthenticationProperties());
            setupAction?.Invoke(ticket);
            return ticket;
        }
    }
}