using Lolitacoding.Aspire.RocketMQ;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;
using static Lolitacoding.Aspire.RocketMQ.Tests.ClientTestHelpers;

namespace Lolitacoding.Aspire.RocketMQ.Tests;

/// <summary>
/// Unit tests for <see cref="RocketMQClientHealthCheck"/>. The check probes the Proxy endpoint with a TCP
/// connection, so a loopback listener stands in for the container.
/// </summary>
public class RocketMQClientHealthCheckTests
{
    [Fact]
    public async Task ReportsHealthyWhenTheProxyAcceptsConnections()
    {
        using var listener = CreateListener();

        var result = await CheckAsync(GetPort(listener));

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Contains("accepts connections", result.Description, StringComparison.Ordinal);
        Assert.Null(result.Exception);
    }

    [Fact]
    public async Task ReportsUnhealthyWhenTheProxyIsNotListening()
    {
        var port = GetUnusedPort();

        var result = await CheckAsync(port);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.NotNull(result.Exception);
        Assert.Contains($"127.0.0.1:{port}", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HonorsCancellation()
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        await cancellationTokenSource.CancelAsync();

        var healthCheck = new RocketMQClientHealthCheck("127.0.0.1", GetUnusedPort());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => healthCheck.CheckHealthAsync(
            new HealthCheckContext(),
            cancellationTokenSource.Token));
    }

    private static Task<HealthCheckResult> CheckAsync(int port)
    {
        return new RocketMQClientHealthCheck("127.0.0.1", port)
            .CheckHealthAsync(new HealthCheckContext());
    }
}
