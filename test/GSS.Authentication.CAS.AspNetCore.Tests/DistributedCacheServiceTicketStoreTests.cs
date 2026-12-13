using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Xunit;

namespace GSS.Authentication.CAS.AspNetCore.Tests;

public class DistributedCacheServiceTicketStoreTests
{
    private static readonly IDistributedCache _cache =
        new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

    private readonly DistributedCacheTicketStore _ticketStore;
    private readonly DistributedCacheTicketStoreOptions _options;

    public DistributedCacheServiceTicketStoreTests()
    {
        _options = new DistributedCacheTicketStoreOptions();
        _ticketStore = new DistributedCacheTicketStore(_cache, Options.Create(_options));
    }

    [Fact]
    public async Task StoreWithServiceTicket_ShouldStoreItAsTicketId()
    {
        // Arrange
        var expected = GenerateNewTicket();
        var serviceTicket = Guid.NewGuid().ToString();
        expected.Properties.SetServiceTicket(serviceTicket);

        // Act
        var key = await _ticketStore.StoreAsync(expected);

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
        var key = await _ticketStore.StoreAsync(expected);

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
        await _ticketStore.RenewAsync(key, expected);

        // Assert
        var ignored = await _ticketStore.RetrieveAsync(_options.TicketIdFactory(expected));
        Assert.Null(ignored);
        var actual = await _ticketStore.RetrieveAsync(key);
        Assert.NotNull(actual);
    }

    [Fact]
    public async Task RenewWithExistKey_ShouldNotRemoveExistEntry()
    {
        // Arrange
        var existEntry = GenerateNewTicket();
        var serviceTicket = Guid.NewGuid().ToString();
        existEntry.Properties.SetServiceTicket(serviceTicket);
        var key = await _ticketStore.StoreAsync(existEntry);
        var newEntry = GenerateNewTicket();

        // Act
        await _ticketStore.RenewAsync(key, newEntry);

        // Assert
        var exist = await _ticketStore.RetrieveAsync(_options.TicketIdFactory(existEntry));
        Assert.NotNull(exist);
        var actual = await _ticketStore.RetrieveAsync(key);
        Assert.NotNull(actual);
    }

    [Fact]
    public async Task RenewWithNewServiceTicket_RemoveByNewServiceTicket_ShouldRemoveSession()
    {
        // Arrange
        var firstServiceTicket = Guid.NewGuid().ToString();
        var key = await _ticketStore.StoreAsync(
            GenerateNewTicket(ticket => ticket.Properties.SetServiceTicket(firstServiceTicket)));
        var secondServiceTicket = Guid.NewGuid().ToString();
        await _ticketStore.RenewAsync(key,
            GenerateNewTicket(ticket => ticket.Properties.SetServiceTicket(secondServiceTicket)));

        // Act
        await _ticketStore.RemoveAsync(secondServiceTicket);

        // Assert
        Assert.Null(await _ticketStore.RetrieveAsync(key));
        Assert.Null(await _cache.GetAsync(_options.CacheKeyFactory(secondServiceTicket),
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RenewWithNewServiceTicket_RemoveByOriginalKey_ShouldRemoveSession()
    {
        // Arrange
        var key = await _ticketStore.StoreAsync(
            GenerateNewTicket(ticket => ticket.Properties.SetServiceTicket(Guid.NewGuid().ToString())));
        await _ticketStore.RenewAsync(key,
            GenerateNewTicket(ticket => ticket.Properties.SetServiceTicket(Guid.NewGuid().ToString())));

        // Act
        await _ticketStore.RemoveAsync(key);

        // Assert
        Assert.Null(await _ticketStore.RetrieveAsync(key));
    }

    [Fact]
    public async Task RenewWithNewServiceTicket_RetrieveByNewServiceTicket_ShouldReturnNull()
    {
        // Arrange
        var key = await _ticketStore.StoreAsync(
            GenerateNewTicket(ticket => ticket.Properties.SetServiceTicket(Guid.NewGuid().ToString())));
        var secondServiceTicket = Guid.NewGuid().ToString();
        await _ticketStore.RenewAsync(key,
            GenerateNewTicket(ticket => ticket.Properties.SetServiceTicket(secondServiceTicket)));

        // Act
        var actual = await _ticketStore.RetrieveAsync(secondServiceTicket);

        // Assert
        Assert.Null(actual);
        Assert.NotNull(await _ticketStore.RetrieveAsync(key));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task RenewTwiceWithNewServiceTickets_RemoveByEither_ShouldRemoveSession(int index)
    {
        // Arrange
        var later = new[] { Guid.NewGuid().ToString(), Guid.NewGuid().ToString() };
        var key = await _ticketStore.StoreAsync(
            GenerateNewTicket(ticket => ticket.Properties.SetServiceTicket(Guid.NewGuid().ToString())));
        await _ticketStore.RenewAsync(key, GenerateNewTicket(t => t.Properties.SetServiceTicket(later[0])));
        await _ticketStore.RenewAsync(key, GenerateNewTicket(t => t.Properties.SetServiceTicket(later[1])));

        // Act
        await _ticketStore.RemoveAsync(later[index]);

        // Assert
        Assert.Null(await _ticketStore.RetrieveAsync(key));
    }

    [Fact]
    public async Task RenewAgainWithSameNewServiceTicket_ShouldKeepAlias()
    {
        // Arrange
        var key = await _ticketStore.StoreAsync(
            GenerateNewTicket(ticket => ticket.Properties.SetServiceTicket(Guid.NewGuid().ToString())));
        var secondServiceTicket = Guid.NewGuid().ToString();
        var renewed = GenerateNewTicket(ticket => ticket.Properties.SetServiceTicket(secondServiceTicket));
        await _ticketStore.RenewAsync(key, renewed);
        await _ticketStore.RenewAsync(key, renewed);

        // Act
        await _ticketStore.RemoveAsync(secondServiceTicket);

        // Assert
        Assert.Null(await _ticketStore.RetrieveAsync(key));
    }

    [Fact]
    public async Task RenewWithServiceTicketOfAnotherSession_ShouldNotReplaceThatSession()
    {
        // Arrange
        var otherServiceTicket = Guid.NewGuid().ToString();
        var otherKey = await _ticketStore.StoreAsync(
            GenerateNewTicket(ticket => ticket.Properties.SetServiceTicket(otherServiceTicket)));
        var key = await _ticketStore.StoreAsync(
            GenerateNewTicket(ticket => ticket.Properties.SetServiceTicket(Guid.NewGuid().ToString())));

        // Act
        await _ticketStore.RenewAsync(key,
            GenerateNewTicket(ticket => ticket.Properties.SetServiceTicket(otherServiceTicket)));

        // Assert
        Assert.NotNull(await _ticketStore.RetrieveAsync(otherKey));
    }

    [Fact]
    public async Task RenewWithSameServiceTicket_ShouldNotAddAnotherEntry()
    {
        // Arrange
        var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var counting = new CountingCache(cache);
        var store = new DistributedCacheTicketStore(counting, Options.Create(_options));
        var ticket = GenerateNewTicket(t => t.Properties.SetServiceTicket(Guid.NewGuid().ToString()));
        var key = await store.StoreAsync(ticket);
        counting.Sets = 0;

        // Act
        await store.RenewAsync(key, ticket);

        // Assert
        Assert.Equal(1, counting.Sets);
    }

    private sealed class CountingCache(IDistributedCache inner) : IDistributedCache
    {
        public int Sets { get; set; }
        public byte[]? Get(string key) => inner.Get(key);
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => inner.GetAsync(key, token);
        public void Refresh(string key) => inner.Refresh(key);
        public Task RefreshAsync(string key, CancellationToken token = default) => inner.RefreshAsync(key, token);
        public void Remove(string key) => inner.Remove(key);
        public Task RemoveAsync(string key, CancellationToken token = default) => inner.RemoveAsync(key, token);
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => inner.Set(key, value, options);

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options,
            CancellationToken token = default)
        {
            Sets++;
            return inner.SetAsync(key, value, options, token);
        }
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
        var key = await _ticketStore.StoreAsync(expected);

        // Act
        var actual = await _ticketStore.RetrieveAsync(key);

        // Assert
        Assert.NotNull(actual);
        Assert.Equal(expected.AuthenticationScheme, actual.AuthenticationScheme);
        Assert.Equal(_options.TicketIdFactory(expected), _options.TicketIdFactory(actual));
        Assert.Equal(expected.Principal.Identity?.Name,
            actual.Principal.Identity?.Name);
        Assert.Equal(expected.Properties.IssuedUtc, actual.Properties.IssuedUtc);
        Assert.Equal(expected.Properties.ExpiresUtc, actual.Properties.ExpiresUtc);
    }

    [Fact]
    public async Task RemoveWithExistKey_ShouldRemoveEntry()
    {
        // Arrange
        var expected = GenerateNewTicket();
        var key = await _ticketStore.StoreAsync(expected);

        // Act
        await _ticketStore.RemoveAsync(key);

        // Assert
        var actual = await _ticketStore.RetrieveAsync(key);
        Assert.Null(actual);
    }

    [Fact]
    public async Task RenewAfterRemove_WithServiceTicketOfRemovedSession_ShouldNotRestoreIt()
    {
        // Arrange: a request that started before the logout notification still holds the old ticket
        var serviceTicket = Guid.NewGuid().ToString();
        var ticket = GenerateNewTicket(t => t.Properties.SetServiceTicket(serviceTicket));
        var key = await _ticketStore.StoreAsync(ticket);
        await _ticketStore.RemoveAsync(serviceTicket);

        // Act
        await _ticketStore.RenewAsync(key, ticket);

        // Assert
        Assert.Null(await _ticketStore.RetrieveAsync(key));
    }

    [Fact]
    public async Task RenewAfterRemove_WithNewServiceTicket_ShouldStoreTheNewSession()
    {
        // Arrange: after a logout notification the browser signs in again and still presents its old cookie
        var firstServiceTicket = Guid.NewGuid().ToString();
        var key = await _ticketStore.StoreAsync(
            GenerateNewTicket(t => t.Properties.SetServiceTicket(firstServiceTicket)));
        await _ticketStore.RemoveAsync(firstServiceTicket);

        // Act
        await _ticketStore.RenewAsync(key,
            GenerateNewTicket(t => t.Properties.SetServiceTicket(Guid.NewGuid().ToString())));

        // Assert
        Assert.NotNull(await _ticketStore.RetrieveAsync(key));
    }

    [Fact]
    public async Task RetrieveAfterRemove_ShouldReturnNull()
    {
        // Arrange
        var serviceTicket = Guid.NewGuid().ToString();
        var key = await _ticketStore.StoreAsync(
            GenerateNewTicket(t => t.Properties.SetServiceTicket(serviceTicket)));

        // Act
        await _ticketStore.RemoveAsync(key);

        // Assert
        Assert.Null(await _ticketStore.RetrieveAsync(key));
    }

    [Fact]
    public async Task RemoveTwice_ShouldStillRefuseToRenewTheRemovedSession()
    {
        // Arrange
        var serviceTicket = Guid.NewGuid().ToString();
        var ticket = GenerateNewTicket(t => t.Properties.SetServiceTicket(serviceTicket));
        var key = await _ticketStore.StoreAsync(ticket);
        await _ticketStore.RemoveAsync(serviceTicket);
        await _ticketStore.RemoveAsync(serviceTicket);

        // Act
        await _ticketStore.RenewAsync(key, ticket);

        // Assert
        Assert.Null(await _ticketStore.RetrieveAsync(key));
    }

    [Fact]
    public async Task RenewAfterRemove_WithoutServiceTicket_ShouldStoreEntry()
    {
        // Arrange: without SaveTokens there is no service ticket to tell sessions apart, so nothing is refused
        var ticket = GenerateNewTicket();
        var key = await _ticketStore.StoreAsync(ticket);
        await _ticketStore.RemoveAsync(key);

        // Act
        await _ticketStore.RenewAsync(key, ticket);

        // Assert
        Assert.NotNull(await _ticketStore.RetrieveAsync(key));
    }

    [Fact]
    public async Task RenewAfterRemoveByAlias_WithServiceTicketOfRemovedSession_ShouldNotRestoreIt()
    {
        // Arrange
        var key = await _ticketStore.StoreAsync(
            GenerateNewTicket(t => t.Properties.SetServiceTicket(Guid.NewGuid().ToString())));
        var secondServiceTicket = Guid.NewGuid().ToString();
        var second = GenerateNewTicket(t => t.Properties.SetServiceTicket(secondServiceTicket));
        await _ticketStore.RenewAsync(key, second);
        await _ticketStore.RemoveAsync(secondServiceTicket);

        // Act
        await _ticketStore.RenewAsync(key, second);

        // Assert
        Assert.Null(await _ticketStore.RetrieveAsync(key));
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
        await _ticketStore.RemoveAsync(key);

        // Assert
        Assert.Null(await _cache.GetAsync(_options.CacheKeyFactory(key), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task RenewAfterRemove_WithEarlierServiceTicketOfTheSameSession_ShouldNotRestoreIt(int earlier)
    {
        // Arrange: three sign-ins on one session, a logout for the last, then a late request from an earlier one
        var tickets = Enumerable.Range(0, 3)
            .Select(_ => GenerateNewTicket(t => t.Properties.SetServiceTicket(Guid.NewGuid().ToString())))
            .ToArray();
        var key = await _ticketStore.StoreAsync(tickets[0]);
        await _ticketStore.RenewAsync(key, tickets[1]);
        await _ticketStore.RenewAsync(key, tickets[2]);
        await _ticketStore.RemoveAsync(tickets[2].Properties.GetServiceTicket()!);

        // Act
        await _ticketStore.RenewAsync(key, tickets[earlier]);

        // Assert
        Assert.Null(await _ticketStore.RetrieveAsync(key));
    }

    private static AuthenticationTicket GenerateNewTicket(Action<AuthenticationTicket>? setupAction = null)
    {
        var ticket = new AuthenticationTicket(
            new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.Name, "TEST") })), CasDefaults.AuthenticationType);
        setupAction?.Invoke(ticket);
        return ticket;
    }
}