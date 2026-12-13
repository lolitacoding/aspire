using Lolitacoding.Aspire.RocketMQ;
using Microsoft.Extensions.Logging.Abstractions;
using Org.Apache.Rocketmq;
using Xunit;

namespace Lolitacoding.Aspire.RocketMQ.Tests;

/// <summary>
/// Unit tests for <see cref="RocketMQClientFactory"/>. They cover argument validation, the lifetime rules and the
/// client configuration without connecting to a Proxy.
/// </summary>
public class RocketMQClientFactoryTests
{
    [Fact]
    public void ExposesTheClientConfigItWasCreatedWith()
    {
        var clientConfig = CreateClientConfig();
        var factory = new RocketMQClientFactory(NullLogger<RocketMQClientFactory>.Instance, clientConfig);

        Assert.Same(clientConfig, factory.ClientConfig);
    }

    [Fact]
    public async Task CreateProducerRejectsANullCallback()
    {
        var factory = CreateFactory();

        await Assert.ThrowsAsync<ArgumentNullException>(() => factory.CreateProducerAsync(null!));
    }

    [Fact]
    public async Task CreatePushConsumerRejectsANullCallback()
    {
        var factory = CreateFactory();

        await Assert.ThrowsAsync<ArgumentNullException>(() => factory.CreatePushConsumerAsync(null!));
    }

    [Fact]
    public async Task CreateSimpleConsumerRejectsANullCallback()
    {
        var factory = CreateFactory();

        await Assert.ThrowsAsync<ArgumentNullException>(() => factory.CreateSimpleConsumerAsync(null!));
    }

    [Fact]
    public async Task DisposingTheFactoryRejectsNewClients()
    {
        var factory = CreateFactory();

        await factory.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => factory.CreateProducerAsync(_ => { }));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => factory.CreatePushConsumerAsync(_ => { }));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => factory.CreateSimpleConsumerAsync(_ => { }));
    }

    [Fact]
    public async Task SynchronousDisposeAlsoShutsTheFactoryDown()
    {
        var factory = CreateFactory();

        factory.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => factory.CreateProducerAsync(_ => { }));
    }

    [Fact]
    public async Task DisposingTwiceIsSafe()
    {
        var factory = CreateFactory();

        await factory.DisposeAsync();
        await factory.DisposeAsync();
    }

    [Fact]
    public async Task SynchronousDisposeAfterAnAsynchronousOneIsSafe()
    {
        var factory = CreateFactory();

        await factory.DisposeAsync();
        factory.Dispose();
    }

    private static RocketMQClientFactory CreateFactory()
    {
        return new RocketMQClientFactory(NullLogger<RocketMQClientFactory>.Instance, CreateClientConfig());
    }

    private static ClientConfig CreateClientConfig()
    {
        return new ClientConfig.Builder().SetEndpoints("localhost:8081").Build();
    }
}
