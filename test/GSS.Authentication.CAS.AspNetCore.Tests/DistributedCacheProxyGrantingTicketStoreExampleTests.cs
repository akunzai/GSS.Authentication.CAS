using GSS.Authentication.CAS.Proxy;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace GSS.Authentication.CAS.AspNetCore.Tests;

/// <summary>
/// Keeps the distributed <see cref="IProxyGrantingTicketStore"/> example of <c>docs/proxy-tickets.md</c>
/// compiling and working. Change the document and this file together.
/// </summary>
public class DistributedCacheProxyGrantingTicketStoreExampleTests
{
    [Fact]
    public async Task StoreThenGetThenRemove_ShouldRoundTrip()
    {
        // Arrange
        var store = new DistributedCacheProxyGrantingTicketStore(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));

        // Act
        await store.StoreAsync("PGTIOU-1", "PGT-1", TestContext.Current.CancellationToken);
        var stored = await store.GetAsync("PGTIOU-1", TestContext.Current.CancellationToken);
        await store.RemoveAsync("PGTIOU-1", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("PGT-1", stored);
        Assert.Null(await store.GetAsync("PGTIOU-1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Store_WithExistingIou_ShouldKeepFirstProxyGrantingTicket()
    {
        // Arrange
        var store = new DistributedCacheProxyGrantingTicketStore(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));
        await store.StoreAsync("PGTIOU-1", "PGT-first", TestContext.Current.CancellationToken);

        // Act
        await store.StoreAsync("PGTIOU-1", "PGT-second", TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal("PGT-first", await store.GetAsync("PGTIOU-1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Registration_ShouldSetStoreOnCasOptions()
    {
        // Arrange
        var services = new ServiceCollection();
        services.AddLogging();
        // A real host registers IConfiguration; the CAS options need it.
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddDistributedMemoryCache();
        services.AddSingleton<IProxyGrantingTicketStore, DistributedCacheProxyGrantingTicketStore>();
        services.AddOptions<CasAuthenticationOptions>(CasDefaults.AuthenticationType)
            .Configure<IProxyGrantingTicketStore>((options, store) => options.ProxyGrantingTicketStore = store);
        services.AddAuthentication()
            .AddCAS(options => options.CasServerUrlBase = "https://cas.example.org/cas");
        using var provider = services.BuildServiceProvider();

        // Act
        var options = provider.GetRequiredService<IOptionsMonitor<CasAuthenticationOptions>>()
            .Get(CasDefaults.AuthenticationType);

        // Assert
        Assert.IsType<DistributedCacheProxyGrantingTicketStore>(options.ProxyGrantingTicketStore);
    }

    // --- the example, as printed in docs/proxy-tickets.md ---
    public sealed class DistributedCacheProxyGrantingTicketStore : IProxyGrantingTicketStore
    {
        // CAS calls the callback just before it answers the validation request, and the handler removes the
        // entry as soon as it has read it, so a minute is plenty. The expiry also clears entries nobody claims.
        private static readonly DistributedCacheEntryOptions EntryOptions = new()
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60)
        };

        private readonly IDistributedCache _cache;

        public DistributedCacheProxyGrantingTicketStore(IDistributedCache cache) => _cache = cache;

        public async Task StoreAsync(string proxyGrantingTicketIou, string proxyGrantingTicket,
            CancellationToken cancellationToken = default)
        {
            var key = Key(proxyGrantingTicketIou);
            // Keep the first ticket stored for a PGTIOU. IDistributedCache has no "add if absent", so this check
            // is not atomic; use the cache's own conditional write (for example Redis SET NX) if that matters.
            if (await _cache.GetStringAsync(key, cancellationToken) != null)
                return;
            await _cache.SetStringAsync(key, proxyGrantingTicket, EntryOptions, cancellationToken);
        }

        public Task<string?> GetAsync(string proxyGrantingTicketIou, CancellationToken cancellationToken = default)
            => _cache.GetStringAsync(Key(proxyGrantingTicketIou), cancellationToken);

        public Task RemoveAsync(string proxyGrantingTicketIou, CancellationToken cancellationToken = default)
            => _cache.RemoveAsync(Key(proxyGrantingTicketIou), cancellationToken);

        private static string Key(string proxyGrantingTicketIou) => "CAS-PGT:" + proxyGrantingTicketIou;
    }
}
