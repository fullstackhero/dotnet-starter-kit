using FSH.Modules.Identity.Services;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Identity.Tests.Services;

/// <summary>
/// A revoke or end writes the grant's new status with a keyed <c>HybridCache.SetAsync</c>. That
/// updates Redis (L2) and the revoking node's own memory (L1), but HybridCache has no L1 backplane:
/// another node keeps the status it read earlier until its L1 copy expires. The revoke endpoint
/// promises the token is rejected "within ~1 second", so the status's L1 lifetime must not be longer.
/// </summary>
public sealed class ImpersonationRevocationCacheTests
{
    [Fact]
    public async Task CacheEntryOptions_Should_LetARevokeOnOneNodeReachAnotherNode_Within_OneSecond()
    {
        var redis = new SharedDistributedCache();
        var nodeA = CreateNode(redis);
        var nodeB = CreateNode(redis);
        var options = ImpersonationGrantService.CacheEntryOptions;
        const string key = "impersonation:grant:test-jti";

        // node B serves a request carrying the token: the grant is Active, now in B's L1
        var before = await nodeB.GetOrCreateAsync(key, _ => ValueTask.FromResult("Active"), options);
        before.ShouldBe("Active");

        // the revoke lands on node A
        await nodeA.SetAsync(key, "EndedOrRevoked", options);

        // past the documented ~1 second, node B's next request must see the revoke
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        var after = await nodeB.GetOrCreateAsync(key, _ => ValueTask.FromResult("Active"), options);

        after.ShouldBe("EndedOrRevoked");
    }

    // One API node: its own HybridCache and in-process L1 over the shared L2.
    private static HybridCache CreateNode(IDistributedCache sharedL2)
    {
        var services = new ServiceCollection();
        services.AddSingleton(sharedL2);
        services.AddHybridCache();
        return services.BuildServiceProvider().GetRequiredService<HybridCache>();
    }

    /// <summary>
    /// Stands in for Redis. HybridCache ignores a plain <see cref="MemoryDistributedCache"/> as its L2
    /// (it is in-process already), so the shared store is wrapped to be used as an out-of-process one.
    /// </summary>
    private sealed class SharedDistributedCache : IDistributedCache
    {
        private readonly MemoryDistributedCache _inner = new(Options.Create(new MemoryDistributedCacheOptions()));

        public byte[]? Get(string key) => _inner.Get(key);

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => _inner.GetAsync(key, token);

        public void Refresh(string key) => _inner.Refresh(key);

        public Task RefreshAsync(string key, CancellationToken token = default) => _inner.RefreshAsync(key, token);

        public void Remove(string key) => _inner.Remove(key);

        public Task RemoveAsync(string key, CancellationToken token = default) => _inner.RemoveAsync(key, token);

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => _inner.Set(key, value, options);

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
            => _inner.SetAsync(key, value, options, token);
    }
}
