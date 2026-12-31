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

    [Fact]
    public async Task ShutdownWaitsForAnInFlightBuildAndDisposesItsClient()
    {
        var factory = CreateFactory();
        var completion = new TaskCompletionSource<TestClient>(TaskCreationOptions.RunContinuationsAsynchronously);
        var building = factory.BuildAsync(() => completion.Task);
        var client = new TestClient();

        var shutdown = factory.DisposeAsync().AsTask();
        Assert.False(shutdown.IsCompleted);
        completion.SetResult(client);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => building);
        await shutdown.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, client.DisposeCount);
    }

    [Fact]
    public async Task ClientBuiltWhileAnotherClientIsBeingDisposedCannotEscapeShutdown()
    {
        var factory = CreateFactory();
        var disposalStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowDisposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = await factory.BuildAsync(() => Task.FromResult(new TestClient(async () =>
        {
            disposalStarted.SetResult();
            await allowDisposal.Task;
        })));
        var completion = new TaskCompletionSource<TestClient>(TaskCreationOptions.RunContinuationsAsynchronously);
        var building = factory.BuildAsync(() => completion.Task);

        var shutdown = factory.DisposeAsync().AsTask();
        await disposalStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        var lateClient = new TestClient();
        completion.SetResult(lateClient);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => building);
        Assert.Equal(1, lateClient.DisposeCount);
        Assert.False(shutdown.IsCompleted);
        allowDisposal.SetResult();
        await shutdown.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, first.DisposeCount);
    }

    [Fact]
    public async Task ConcurrentShutdownsShareOneCompletionAndDisposeClientsOnce()
    {
        var factory = CreateFactory();
        var allowDisposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = await factory.BuildAsync(() => Task.FromResult(new TestClient(
            () => new ValueTask(allowDisposal.Task))));

        var firstShutdown = factory.DisposeAsync().AsTask();
        var secondShutdown = factory.DisposeAsync().AsTask();

        Assert.Same(firstShutdown, secondShutdown);
        Assert.False(secondShutdown.IsCompleted);
        allowDisposal.SetResult();
        await Task.WhenAll(firstShutdown, secondShutdown).WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, client.DisposeCount);
    }

    [Fact]
    public async Task FailedBuildDoesNotBlockShutdown()
    {
        var factory = CreateFactory();
        var completion = new TaskCompletionSource<TestClient>(TaskCreationOptions.RunContinuationsAsynchronously);
        var building = factory.BuildAsync(() => completion.Task);
        var shutdown = factory.DisposeAsync().AsTask();

        completion.SetException(new InvalidOperationException("The SDK could not create the client."));

        await Assert.ThrowsAsync<InvalidOperationException>(() => building);
        await shutdown.WaitAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ReleasingAClientRemovesItFromShutdownTracking()
    {
        var factory = CreateFactory();
        var client = await factory.BuildAsync(() => Task.FromResult(new TestClient()));

        await factory.ReleaseClientAsync(client);
        await factory.ReleaseClientAsync(client);
        await factory.DisposeAsync();

        Assert.Equal(1, client.DisposeCount);
    }

    [Fact]
    public async Task ShutdownWaitsForAReleaseAlreadyInProgress()
    {
        var factory = CreateFactory();
        var allowDisposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = await factory.BuildAsync(() => Task.FromResult(new TestClient(
            () => new ValueTask(allowDisposal.Task))));
        var release = factory.ReleaseClientAsync(client).AsTask();

        var shutdown = factory.DisposeAsync().AsTask();

        Assert.False(shutdown.IsCompleted);
        allowDisposal.SetResult();
        await Task.WhenAll(release, shutdown).WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, client.DisposeCount);
    }

    [Fact]
    public async Task ConcurrentReleasesWaitForTheSameClientDisposal()
    {
        var factory = CreateFactory();
        var allowDisposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = await factory.BuildAsync(() => Task.FromResult(new TestClient(
            () => new ValueTask(allowDisposal.Task))));

        var firstRelease = factory.ReleaseClientAsync(client).AsTask();
        var secondRelease = factory.ReleaseClientAsync(client).AsTask();

        Assert.Same(firstRelease, secondRelease);
        Assert.False(secondRelease.IsCompleted);
        allowDisposal.SetResult();
        await Task.WhenAll(firstRelease, secondRelease).WaitAsync(TestContext.Current.CancellationToken);
        await factory.DisposeAsync();
        Assert.Equal(1, client.DisposeCount);
    }

    [Fact]
    public async Task ReleasingDuringShutdownWaitsWithoutDisposingTwice()
    {
        var factory = CreateFactory();
        var allowDisposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = await factory.BuildAsync(() => Task.FromResult(new TestClient(
            () => new ValueTask(allowDisposal.Task))));
        var shutdown = factory.DisposeAsync().AsTask();

        var release = factory.ReleaseClientAsync(client).AsTask();

        Assert.False(release.IsCompleted);
        allowDisposal.SetResult();
        await Task.WhenAll(shutdown, release).WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, client.DisposeCount);
    }

    [Fact]
    public async Task AFailedClientShutdownDoesNotPreventOtherClientsFromBeingReleased()
    {
        var factory = CreateFactory();
        var failingClient = await factory.BuildAsync(() => Task.FromResult(new TestClient(
            () => ValueTask.FromException(new InvalidOperationException("Already stopped.")))));
        var otherClient = await factory.BuildAsync(() => Task.FromResult(new TestClient()));

        await factory.DisposeAsync();

        Assert.Equal(1, failingClient.DisposeCount);
        Assert.Equal(1, otherClient.DisposeCount);
    }

    [Fact]
    public async Task FailedExplicitReleaseStillAllowsShutdownToComplete()
    {
        var factory = CreateFactory();
        var client = await factory.BuildAsync(() => Task.FromResult(new TestClient(
            () => ValueTask.FromException(new InvalidOperationException("Cannot stop client.")))));

        await Assert.ThrowsAsync<InvalidOperationException>(() => factory.ReleaseClientAsync(client).AsTask());
        await factory.DisposeAsync();

        Assert.Equal(1, client.DisposeCount);
    }

    private static RocketMQClientFactory CreateFactory()
    {
        return new RocketMQClientFactory(NullLogger<RocketMQClientFactory>.Instance, CreateClientConfig());
    }

    private static ClientConfig CreateClientConfig()
    {
        return new ClientConfig.Builder().SetEndpoints("localhost:8081").Build();
    }

    private sealed class TestClient(Func<ValueTask>? onDispose = null) : IAsyncDisposable
    {
        public int DisposeCount { get; private set; }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return onDispose?.Invoke() ?? ValueTask.CompletedTask;
        }
    }
}
