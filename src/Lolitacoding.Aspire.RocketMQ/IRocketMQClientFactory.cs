using Org.Apache.Rocketmq;

namespace Lolitacoding.Aspire.RocketMQ;

/// <summary>
/// Creates and owns the RocketMQ clients (<see cref="Producer"/>, <see cref="PushConsumer"/> and
/// <see cref="SimpleConsumer"/>) of a connection.
/// </summary>
/// <remarks>
/// <para>
/// Every client is created from the <see cref="ClientConfig"/> that the integration already configured
/// (endpoints, credentials, namespace, timeout), so a caller only needs to supply the parts that are specific to
/// the client, typically the topics and the consumer group.
/// </para>
/// <para>
/// The factory keeps track of the clients it created and shuts them down when the host stops. Use
/// <see cref="ReleaseClientAsync"/> to dispose a short-lived client and remove it from the factory's tracking.
/// Disposing a client directly is allowed, but the factory retains its reference until the host stops.
/// </para>
/// </remarks>
public interface IRocketMQClientFactory : IAsyncDisposable
{
    /// <summary>
    /// Gets the configuration the factory applies to every client it creates.
    /// </summary>
    ClientConfig ClientConfig { get; }

    /// <summary>
    /// Creates a producer. Remember to declare the topics the producer sends to.
    /// </summary>
    /// <param name="configure">
    /// A callback that configures the builder. <c>SetClientConfig</c> has already been called with
    /// <see cref="ClientConfig"/>, and <c>SetTopics</c> is required by the RocketMQ client.
    /// </param>
    /// <returns>The created producer.</returns>
    /// <example>
    /// <code>
    /// var producer = await factory.CreateProducerAsync(builder => builder
    ///     .SetTopics(["orders"])
    ///     .SetMaxAttempts(3));
    /// </code>
    /// </example>
    Task<Producer> CreateProducerAsync(Action<Producer.Builder> configure);

    /// <summary>
    /// Creates a push consumer, which consumes messages on background threads and invokes the message listener.
    /// </summary>
    /// <param name="configure">
    /// A callback that configures the builder. <c>SetClientConfig</c> has already been called with
    /// <see cref="ClientConfig"/>; the consumer group, the subscription and the message listener are required.
    /// </param>
    /// <returns>The created consumer.</returns>
    Task<PushConsumer> CreatePushConsumerAsync(Action<PushConsumer.Builder> configure);

    /// <summary>
    /// Creates a simple (pull) consumer, which receives batches of messages on demand.
    /// </summary>
    /// <param name="configure">
    /// A callback that configures the builder. <c>SetClientConfig</c> has already been called with
    /// <see cref="ClientConfig"/>; the consumer group, the subscription and the await duration are required.
    /// </param>
    /// <returns>The created consumer.</returns>
    Task<SimpleConsumer> CreateSimpleConsumerAsync(Action<SimpleConsumer.Builder> configure);

    /// <summary>
    /// Disposes a client created by this factory and removes it from lifetime tracking.
    /// </summary>
    /// <param name="client">The client to release.</param>
    /// <returns>A task that completes after the client has been disposed.</returns>
    /// <remarks>
    /// Prefer reusing clients for the lifetime of the application. For a short-lived client, call this
    /// method in a <see langword="finally"/> block instead of disposing the client directly. The default
    /// implementation disposes the client, preserving compatibility with other factory implementations.
    /// </remarks>
    ValueTask ReleaseClientAsync(IAsyncDisposable client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return client.DisposeAsync();
    }
}
