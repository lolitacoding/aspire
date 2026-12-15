using System.Net.Sockets;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Lolitacoding.Aspire.RocketMQ;

/// <summary>
/// Health check that verifies that the RocketMQ Proxy accepts TCP connections.
/// </summary>
/// <remarks>
/// The Proxy exposes no HTTP readiness endpoint, so a TCP connect is the strongest signal available. It proves
/// that the Proxy is listening; it does not prove that the Broker has already registered with the NameServer.
/// </remarks>
internal sealed class RocketMQClientHealthCheck : IHealthCheck
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);

    private readonly string _host;
    private readonly int _port;

    internal RocketMQClientHealthCheck(string host, int port)
    {
        _host = host;
        _port = port;
    }

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(ConnectTimeout);

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(_host, _port, timeoutSource.Token).ConfigureAwait(false);

            return HealthCheckResult.Healthy($"The RocketMQ Proxy '{_host}:{_port}' accepts connections.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy(
                $"The RocketMQ Proxy '{_host}:{_port}' cannot be reached.",
                exception);
        }
    }
}
