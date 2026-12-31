using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Org.Apache.Rocketmq;

namespace Lolitacoding.Aspire.RocketMQ;

/// <summary>
/// Wires the RocketMQ client logging into the host logging pipeline and shuts down the clients that the
/// <see cref="IRocketMQClientFactory"/> created when the host stops.
/// </summary>
internal sealed class RocketMQClientHostedService : IHostedService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly string? _serviceKey;

    internal RocketMQClientHostedService(IServiceProvider serviceProvider, string? serviceKey)
    {
        _serviceProvider = serviceProvider;
        _serviceKey = serviceKey;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // The RocketMQ client logs through NLog into $HOME/logs/rocketmq by default. Redirecting it to the host
        // ILoggerFactory is the usage the official client documents, and it keeps the client logs (including the
        // ones that OpenTelemetry export) inside the application's logging pipeline.
        MqLogManager.UseLoggerFactory(_serviceProvider.GetRequiredService<ILoggerFactory>());

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var factory = _serviceKey is null
            ? _serviceProvider.GetRequiredService<IRocketMQClientFactory>()
            : _serviceProvider.GetRequiredKeyedService<IRocketMQClientFactory>(_serviceKey);

        await factory.DisposeAsync().AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
    }
}
