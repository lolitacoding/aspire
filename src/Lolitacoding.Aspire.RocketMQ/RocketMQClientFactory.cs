using Microsoft.Extensions.Logging;
using Org.Apache.Rocketmq;

namespace Lolitacoding.Aspire.RocketMQ;

/// <inheritdoc />
internal sealed partial class RocketMQClientFactory : IRocketMQClientFactory, IDisposable
{
    private readonly ILogger<RocketMQClientFactory> _logger;
    private readonly Lock _gate = new();
    private readonly HashSet<IAsyncDisposable> _clients = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IAsyncDisposable, Task> _releases = new(ReferenceEqualityComparer.Instance);
    private int _operationsInProgress;
    private TaskCompletionSource? _operationsDrained;
    private TaskCompletionSource? _shutdown;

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
    public ValueTask DisposeAsync()
    {
        IAsyncDisposable[] clients;
        Task operationsDrained;
        TaskCompletionSource shutdown;

        lock (_gate)
        {
            if (_shutdown is not null)
            {
                return new ValueTask(_shutdown.Task);
            }

            _shutdown = shutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            clients = [.. _clients];
            _clients.Clear();
            operationsDrained = _operationsInProgress == 0
                ? Task.CompletedTask
                : (_operationsDrained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }

        _ = ShutdownAsync(clients, operationsDrained, shutdown);
        return new ValueTask(shutdown.Task);
    }

    /// <inheritdoc />
    public ValueTask ReleaseClientAsync(IAsyncDisposable client)
    {
        ArgumentNullException.ThrowIfNull(client);
        TaskCompletionSource completion;

        lock (_gate)
        {
            if (_shutdown is not null)
            {
                return new ValueTask(_shutdown.Task);
            }

            if (_releases.TryGetValue(client, out var release))
            {
                return new ValueTask(release);
            }

            if (!_clients.Remove(client))
            {
                return ValueTask.CompletedTask;
            }

            _operationsInProgress++;
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _releases.Add(client, completion.Task);
        }

        _ = ReleaseAsync(client, completion);
        return new ValueTask(completion.Task);
    }

    internal async Task<TClient> BuildAsync<TClient>(Func<Task<TClient>> build)
        where TClient : IAsyncDisposable
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_shutdown is not null, this);
            _operationsInProgress++;
        }

        try
        {
            var client = await build().ConfigureAwait(false);

            lock (_gate)
            {
                if (_shutdown is null)
                {
                    _clients.Add(client);
                    return client;
                }
            }

            // Shutdown may have started while the SDK was discovering routes. It must own this
            // client too, and must finish releasing it before the shared shutdown task completes.
            await ShutdownClientAsync(client).ConfigureAwait(false);
            throw new ObjectDisposedException(nameof(RocketMQClientFactory));
        }
        finally
        {
            CompleteOperation();
        }
    }

    private async Task ReleaseAsync(IAsyncDisposable client, TaskCompletionSource completion)
    {
        Exception? failure = null;
        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            lock (_gate)
            {
                _releases.Remove(client);
            }

            CompleteOperation();
        }

        if (failure is null)
        {
            completion.SetResult();
        }
        else
        {
            completion.SetException(failure);
        }
    }

    private void CompleteOperation()
    {
        lock (_gate)
        {
            if (--_operationsInProgress == 0)
            {
                _operationsDrained?.TrySetResult();
            }
        }
    }

    private async Task ShutdownAsync(
        IAsyncDisposable[] clients,
        Task operationsDrained,
        TaskCompletionSource completion)
    {
        try
        {
            foreach (var client in clients)
            {
                await ShutdownClientAsync(client).ConfigureAwait(false);
            }

            await operationsDrained.ConfigureAwait(false);
            completion.SetResult();
        }
        catch (Exception exception)
        {
            completion.SetException(exception);
        }
    }

    private async ValueTask ShutdownClientAsync(IAsyncDisposable client)
    {
        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // A client can also be disposed directly by its caller. Keep shutting down the others.
            LogShutdownFailure(_logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "The RocketMQ client could not be shut down by the factory.")]
    private static partial void LogShutdownFailure(ILogger logger, Exception exception);
}
