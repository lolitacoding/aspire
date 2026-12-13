using Aspire.Hosting;
using Aspire.Hosting.Testing;
using Xunit;

namespace Lolitacoding.Aspire.RocketMQ.IntegrationTests;

/// <summary>
/// The collection that owns the restart test. It is separated from the shared deployment (and marked
/// non-parallel) because both bind the same named store volume.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RocketMQPersistenceCollectionDefinition
{
    /// <summary>
    /// The name of the collection.
    /// </summary>
    public const string Name = "RocketMQ persistence";
}

/// <summary>
/// Verifies that the Broker store volume survives a full start/stop cycle.
/// </summary>
[Collection(RocketMQPersistenceCollectionDefinition.Name)]
[Trait("Category", "Integration")]
public class RocketMQPersistenceTests
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(20);

    [Fact]
    public async Task RocketMqStartsAgainAgainstTheSameBrokerStore()
    {
        using var cancellationTokenSource = new CancellationTokenSource(StartupTimeout);
        var cancellationToken = cancellationTokenSource.Token;

        // The Broker store lives in the volume. If the persisted commit log and indexes could not be reused, the
        // second start would not become healthy again.
        await using (var first = await CreateApplicationAsync(cancellationToken))
        {
            await first.ResourceNotifications.WaitForResourceHealthyAsync("rocketmq", cancellationToken);
        }

        await using (var second = await CreateApplicationAsync(cancellationToken))
        {
            await second.ResourceNotifications.WaitForResourceHealthyAsync("rocketmq", cancellationToken);

            // The connection string of the second start must still describe a reachable deployment.
            var connectionString = await second.GetConnectionStringAsync("rocketmq", cancellationToken);

            Assert.NotNull(connectionString);
            Assert.Contains(";Proxy=", connectionString, StringComparison.Ordinal);
        }
    }

    private static async Task<DistributedApplication> CreateApplicationAsync(CancellationToken cancellationToken)
    {
        if (!ContainerRuntime.IsAvailable())
        {
            Assert.Skip(
                "No container runtime (Docker or Podman) was detected. Start one, or set " +
                "ROCKETMQ_TESTS_ASSUME_CONTAINER_RUNTIME=1 if it listens on a non-default endpoint.");
        }

        var builder = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.Lolitacoding_Aspire_RocketMQ_Tests_AppHost>(cancellationToken);

        var application = await builder.BuildAsync(cancellationToken);

        try
        {
            // BuildAsync only builds the AppHost; starting it is what makes endpoints available.
            await application.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await application.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return application;
    }
}
