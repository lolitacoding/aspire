using System.Text;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Lolitacoding.Aspire.Hosting.RocketMQ;
using Org.Apache.Rocketmq;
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
    public async Task MessageAndConsumerOffsetSurviveAFullRestart()
    {
        using var cancellationTokenSource = new CancellationTokenSource(StartupTimeout);
        var cancellationToken = cancellationTokenSource.Token;

        var topic = $"persistence-{Guid.NewGuid():N}";
        var consumerGroup = $"persistence-group-{Guid.NewGuid():N}";
        var body = Encoding.UTF8.GetBytes($"persisted-payload-{Guid.NewGuid():N}");
        string messageId;

        await using (var first = await CreateApplicationAsync(topic, cancellationToken))
        {
            messageId = await SendMessagesBeforeRestartAsync(first, topic, consumerGroup, body, cancellationToken);
            // Broker shutdown persists consumer offsets and flushes the message store. DisposeAsync alone
            // only disposes the host, so request a normal stop after the SDK clients have been closed.
            await first.StopAsync(cancellationToken);
        }

        await using (var second = await CreateApplicationAsync(topic, cancellationToken))
        {
            var clientConfig = await CreateClientConfigAsync(second, cancellationToken);
            await using var consumer = await CreateConsumerAsync(clientConfig, topic, consumerGroup);
            var message = await ReceiveMessageAsync(consumer, messageId, cancellationToken);

            Assert.Equal(topic, message.Topic);
            Assert.Equal(body, message.Body);
            await consumer.Ack(message).WaitAsync(cancellationToken);
        }
    }

    private static async Task<string> SendMessagesBeforeRestartAsync(
        DistributedApplication application,
        string topic,
        string consumerGroup,
        byte[] body,
        CancellationToken cancellationToken)
    {
        var clientConfig = await CreateClientConfigAsync(application, cancellationToken);
        await using var consumer = await CreateConsumerAsync(clientConfig, topic, consumerGroup);
        await using var producer = await new Producer.Builder()
            .SetClientConfig(clientConfig)
            .SetTopics([topic])
            .Build();

        // New groups start at the end of a queue. Consuming and acknowledging an anchor establishes an
        // actual server-side offset before the message under test is sent. The dedicated topic has one
        // queue, so the pending message must follow that offset.
        var anchorReceipt = await producer.Send(new Message.Builder()
            .SetTopic(topic)
            .SetBody(Encoding.UTF8.GetBytes("anchor"))
            .Build()).WaitAsync(cancellationToken);
        var anchor = await ReceiveMessageAsync(consumer, anchorReceipt.MessageId, cancellationToken);
        await consumer.Ack(anchor).WaitAsync(cancellationToken);

        var receipt = await producer.Send(new Message.Builder()
            .SetTopic(topic)
            .SetBody(body)
            .Build()).WaitAsync(cancellationToken);
        return receipt.MessageId;
    }

    private static async Task<DistributedApplication> CreateApplicationAsync(string topic, CancellationToken cancellationToken)
    {
        if (!ContainerRuntime.IsAvailable())
        {
            Assert.Skip(
                "No container runtime (Docker or Podman) was detected. Start one, or set " +
                "ROCKETMQ_TESTS_ASSUME_CONTAINER_RUNTIME=1 if it listens on a non-default endpoint.");
        }

        var builder = await DistributedApplicationTestingBuilder
            .CreateAsync<Projects.Lolitacoding_Aspire_RocketMQ_Tests_AppHost>(cancellationToken);

        var rocketmq = builder.Resources.OfType<RocketMQResource>().Single();
        var nameServer = rocketmq.NameServer!;
        string nameServerAddress = $"{nameServer.Name}:{RocketMQNameServerResource.Port}";
        builder.AddContainer("persistence-topic", RocketMQContainerImageTags.Image)
            .WithImageRegistry(RocketMQContainerImageTags.Registry)
            .WithImageTag(RocketMQContainerImageTags.Tag)
            .WithEnvironment(
                RocketMQNameServerResource.AddressEnvironmentVariable,
                nameServerAddress)
            .WithEnvironment("PERSISTENCE_TOPIC", topic)
            .WithArgs(
                "sh",
                "-c",
                """
                set -e
                until ./mqadmin clusterList -n "$NAMESRV_ADDR" 2>/dev/null | grep -q DefaultCluster; do sleep 2; done
                ./mqadmin updateTopic -n "$NAMESRV_ADDR" -c DefaultCluster -t "$PERSISTENCE_TOPIC" -r 1 -w 1
                """);

        var application = await builder.BuildAsync(cancellationToken);

        try
        {
            // BuildAsync only builds the AppHost; starting it is what makes endpoints available.
            await application.StartAsync(cancellationToken).ConfigureAwait(false);
            await application.ResourceNotifications.WaitForResourceHealthyAsync("rocketmq", cancellationToken);
            await application.ResourceNotifications.WaitForResourceAsync(
                "persistence-topic",
                [KnownResourceStates.Exited, KnownResourceStates.Finished],
                cancellationToken);
            Assert.True(application.ResourceNotifications.TryGetCurrentState("persistence-topic", out var topicState));
            Assert.Equal(0, topicState.Snapshot.ExitCode);
        }
        catch
        {
            await application.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return application;
    }

    private static async Task<ClientConfig> CreateClientConfigAsync(
        DistributedApplication application,
        CancellationToken cancellationToken)
    {
        var connectionString = await application.GetConnectionStringAsync("rocketmq", cancellationToken);
        Assert.NotNull(connectionString);
        var proxy = connectionString.Split(';')
            .Single(segment => segment.StartsWith("Proxy=", StringComparison.Ordinal))["Proxy=".Length..];

        return new ClientConfig.Builder().SetEndpoints(proxy).EnableSsl(false).Build();
    }

    private static Task<SimpleConsumer> CreateConsumerAsync(ClientConfig clientConfig, string topic, string consumerGroup)
    {
        return new SimpleConsumer.Builder()
            .SetClientConfig(clientConfig)
            .SetConsumerGroup(consumerGroup)
            .SetAwaitDuration(TimeSpan.FromSeconds(5))
            .SetSubscriptionExpression(new Dictionary<string, FilterExpression>
            {
                [topic] = FilterExpression.SubAll,
            })
            .Build();
    }

    private static async Task<MessageView> ReceiveMessageAsync(
        SimpleConsumer consumer,
        string messageId,
        CancellationToken cancellationToken)
    {
        MessageView? received = null;
        for (var attempt = 0; attempt < 12 && received is null; attempt++)
        {
            var messages = await consumer.Receive(16, TimeSpan.FromSeconds(10)).WaitAsync(cancellationToken);
            received = messages.FirstOrDefault(message => message.MessageId == messageId);
        }

        Assert.NotNull(received);
        return received;
    }
}
