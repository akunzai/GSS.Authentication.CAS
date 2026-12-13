using GSS.Authentication.CAS.Proxy;
using Xunit;

namespace GSS.Authentication.CAS.Core.Tests;

public class InMemoryProxyGrantingTicketStoreTests
{
    [Fact]
    public async Task StoreThenGet_ShouldReturnStoredProxyGrantingTicket()
    {
        // Arrange
        var store = new InMemoryProxyGrantingTicketStore();
        const string iou = "PGTIOU-1-abc123";
        const string pgt = "PGT-1-abc123";

        // Act
        await store.StoreAsync(iou, pgt, TestContext.Current.CancellationToken);
        var result = await store.GetAsync(iou, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(pgt, result);
    }

    [Fact]
    public async Task Store_WithExistingIou_ShouldKeepFirstProxyGrantingTicket()
    {
        // Arrange
        var store = new InMemoryProxyGrantingTicketStore();
        await store.StoreAsync("PGTIOU-1", "PGT-first", TestContext.Current.CancellationToken);

        // Act
        await store.StoreAsync("PGTIOU-1", "PGT-second", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("PGT-first", await store.GetAsync("PGTIOU-1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Get_AfterTimeToLive_ShouldReturnNull()
    {
        // Arrange
        var store = new InMemoryProxyGrantingTicketStore(TimeSpan.FromMilliseconds(50), 10);
        await store.StoreAsync("PGTIOU-1", "PGT-1", TestContext.Current.CancellationToken);

        // Act
        await Task.Delay(TimeSpan.FromMilliseconds(1500), TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(await store.GetAsync("PGTIOU-1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Store_WhenFull_ShouldDropNewEntry()
    {
        // Arrange
        var store = new InMemoryProxyGrantingTicketStore(TimeSpan.FromMinutes(1), 2);
        await store.StoreAsync("PGTIOU-1", "PGT-1", TestContext.Current.CancellationToken);
        await store.StoreAsync("PGTIOU-2", "PGT-2", TestContext.Current.CancellationToken);

        // Act
        await store.StoreAsync("PGTIOU-3", "PGT-3", TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(await store.GetAsync("PGTIOU-3", TestContext.Current.CancellationToken));
        Assert.Equal("PGT-1", await store.GetAsync("PGTIOU-1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Store_WhenFullOfExpiredEntries_ShouldAcceptNewEntry()
    {
        // Arrange
        var store = new InMemoryProxyGrantingTicketStore(TimeSpan.FromMilliseconds(50), 2);
        await store.StoreAsync("PGTIOU-1", "PGT-1", TestContext.Current.CancellationToken);
        await store.StoreAsync("PGTIOU-2", "PGT-2", TestContext.Current.CancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(1500), TestContext.Current.CancellationToken);

        // Act
        await store.StoreAsync("PGTIOU-3", "PGT-3", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("PGT-3", await store.GetAsync("PGTIOU-3", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(1000, 0)]
    [InlineData(86_400_001, 10)]
    public void Constructor_WithArgumentOutOfRange_ShouldThrow(int timeToLiveMilliseconds, int maxEntries)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new InMemoryProxyGrantingTicketStore(TimeSpan.FromMilliseconds(timeToLiveMilliseconds), maxEntries));
    }

    [Fact]
    public async Task Get_WithUnknownIou_ShouldReturnNull()
    {
        // Arrange
        var store = new InMemoryProxyGrantingTicketStore();

        // Act
        var result = await store.GetAsync("PGTIOU-unknown", TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task Remove_ShouldMakeSubsequentGetReturnNull()
    {
        // Arrange
        var store = new InMemoryProxyGrantingTicketStore();
        const string iou = "PGTIOU-1-abc123";
        await store.StoreAsync(iou, "PGT-1-abc123", TestContext.Current.CancellationToken);

        // Act
        await store.RemoveAsync(iou, TestContext.Current.CancellationToken);
        var result = await store.GetAsync(iou, TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(result);
    }
}
