using Aspire.Hosting;
using Aspire.Hosting.Testing;
using Xunit;

namespace Lolitacoding.Aspire.RocketMQ.IntegrationTests;

/// <summary>
/// The collection that shares one RocketMQ deployment between the integration tests. Starting the NameServer, the
/// Broker, the Proxy and the Dashboard takes long enough that paying for it per test would dominate the run.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RocketMQAppCollectionDefinition : ICollectionFixture<RocketMQAppFixture>
{
    /// <summary>
    /// The name of the collection.
    /// </summary>
    public const string Name = "RocketMQ deployment";
}

/// <summary>
/// Starts the test AppHost once per collection and exposes it to the tests. The application is created lazily, so
/// tests that skip themselves (no container runtime) never pay for startup.
/// </summary>
public sealed class RocketMQAppFixture : IAsyncLifetime
{
    /// <summary>
    /// The time a fresh deployment may take to pull the images and become healthy.
    /// </summary>
    internal static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(10);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private DistributedApplication? _application;

    /// <summary>
    /// Returns the shared application, starting it on first use.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token of the running test.</param>
    /// <returns>The running application.</returns>
    internal async Task<DistributedApplication> GetApplicationAsync(CancellationToken cancellationToken)
    {
        if (!ContainerRuntime.IsAvailable())
        {
            Assert.Skip(
                "No container runtime (Docker or Podman) was detected. Start one, or set " +
                "ROCKETMQ_TESTS_ASSUME_CONTAINER_RUNTIME=1 if it listens on a non-default endpoint.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (_application is null)
            {
                var builder = await DistributedApplicationTestingBuilder
                    .CreateAsync<Projects.Lolitacoding_Aspire_RocketMQ_Tests_AppHost>(cancellationToken);

                var application = await builder.BuildAsync(cancellationToken);

                try
                {
                    // BuildAsync only builds the AppHost; the testing extensions require StartAsync before
                    // endpoints and connection strings can be resolved.
                    await application.StartAsync(cancellationToken).ConfigureAwait(false);
                    await application.ResourceNotifications
                        .WaitForResourceHealthyAsync("rocketmq", cancellationToken)
                        .ConfigureAwait(false);
                }
                catch
                {
                    // A failed start must not leak containers into the next test.
                    await application.DisposeAsync().ConfigureAwait(false);
                    throw;
                }

                _application = application;
            }

            return _application;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_application is not null)
        {
            await _application.DisposeAsync().ConfigureAwait(false);
            _application = null;
        }

        _gate.Dispose();
    }
}
