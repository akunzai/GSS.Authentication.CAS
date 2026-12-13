using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace GSS.Authentication.CAS.Owin.Tests
{
    public class DistributedCacheProxyGrantingTicketStoreTests
    {
        [Fact]
        public async Task StoreThenGet_ShouldReturnTicketUntilRemoved()
        {
            var store = CreateStore();

            await store.StoreAsync("PGTIOU-1", "PGT-1", TestContext.Current.CancellationToken);

            Assert.Equal("PGT-1", await store.GetAsync("PGTIOU-1", TestContext.Current.CancellationToken));
            await store.RemoveAsync("PGTIOU-1", TestContext.Current.CancellationToken);
            Assert.Null(await store.GetAsync("PGTIOU-1", TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task StoreTwice_ShouldKeepFirstTicket()
        {
            var store = CreateStore();

            await store.StoreAsync("PGTIOU-1", "PGT-first", TestContext.Current.CancellationToken);
            await store.StoreAsync("PGTIOU-1", "PGT-second", TestContext.Current.CancellationToken);

            Assert.Equal("PGT-first", await store.GetAsync("PGTIOU-1", TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task Store_ShouldUseConfiguredKeyAndExpiry()
        {
            var cache = Substitute.For<IDistributedCache>();
            cache.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((byte[]?)null);
            var entryOptions = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(5) };
            var store = new DistributedCacheProxyGrantingTicketStore(cache, Options.Create(
                new DistributedCacheProxyGrantingTicketStoreOptions
                {
                    CacheKeyFactory = iou => "custom:" + iou,
                    CacheEntryOptions = entryOptions
                }));

            await store.StoreAsync("PGTIOU-1", "PGT-1", TestContext.Current.CancellationToken);

            await cache.Received(1).SetAsync("custom:PGTIOU-1", Arg.Any<byte[]>(), entryOptions,
                Arg.Any<CancellationToken>());
        }

        [Fact]
        public void DefaultOptions_ShouldExpireEntriesAfterSixtySeconds()
        {
            var options = new DistributedCacheProxyGrantingTicketStoreOptions();

            Assert.Equal(TimeSpan.FromSeconds(60), options.CacheEntryOptions.AbsoluteExpirationRelativeToNow);
            Assert.Null(options.CacheEntryOptions.SlidingExpiration);
            Assert.Equal("CAS-PGT:PGTIOU-1", options.CacheKeyFactory("PGTIOU-1"));
        }

        private static DistributedCacheProxyGrantingTicketStore CreateStore()
        {
            var cache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
            return new DistributedCacheProxyGrantingTicketStore(cache,
                Options.Create(new DistributedCacheProxyGrantingTicketStoreOptions()));
        }
    }
}
