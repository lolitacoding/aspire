using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Org.Apache.Rocketmq;

namespace Lolitacoding.Aspire.RocketMQ;

/// <inheritdoc />
internal sealed partial class RocketMQClientFactory : IRocketMQClientFactory, IDisposable
{
    private readonly ILogger<RocketMQClientFactory> _logger;
    private readonly ConcurrentDictionary<IAsyncDisposable, byte> _clients = new();
    private bool _disposed;

    internal RocketMQClientFactory(ILogger<RocketMQClientFactory> logger, ClientConfig clientConfig)
    {
        _logger = logger;
        ClientConfig = clientConfig;
    }

    /// <inheritdoc />
    public ClientConfig ClientConfig { get; }

    /// <inheritdoc />
    public Task<Producer> CreateProducerAsync(Action<Producer.Builder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        var builder = new Producer.Builder().SetClientConfig(ClientConfig);
        configure(builder);

        return BuildAsync(builder.Build);
    }

    /// <inheritdoc />
    public Task<PushConsumer> CreatePushConsumerAsync(Action<PushConsumer.Builder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        var builder = new PushConsumer.Builder().SetClientConfig(ClientConfig);
        configure(builder);

        return BuildAsync(builder.Build);
    }

    /// <inheritdoc />
    public Task<SimpleConsumer> CreateSimpleConsumerAsync(Action<SimpleConsumer.Builder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        var builder = new SimpleConsumer.Builder().SetClientConfig(ClientConfig);
        configure(builder);

        return BuildAsync(builder.Build);
    }

    /// <summary>
    /// Shuts the created clients down synchronously.
    /// </summary>
    /// <remarks>
    /// The dependency injection container calls this when the host is disposed without its asynchronous
    /// counterpart. Shutting a RocketMQ client down is asynchronous, so this blocks until the clients are gone.
    /// Prefer <see cref="DisposeAsync"/>.
    /// </remarks>
    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _disposed = true;

        foreach (var client in _clients.Keys)
        {
            try
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // A client that the caller already disposed may reject a second shutdown; that is not an error.
                LogShutdownFailure(_logger, exception);
            }
        }

        _clients.Clear();
    }

    private async Task<TClient> BuildAsync<TClient>(Func<Task<TClient>> build)
        where TClient : IAsyncDisposable
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var client = await build().ConfigureAwait(false);

        _clients.TryAdd(client, 0);

        return client;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "The RocketMQ client could not be shut down by the factory.")]
    private static partial void LogShutdownFailure(ILogger logger, Exception exception);
}
