using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;
using static Lolitacoding.Aspire.RocketMQ.Tests.RocketMQTestHelpers;

namespace Lolitacoding.Aspire.RocketMQ.Tests;

/// <summary>
/// Unit tests for <see cref="RocketMQHealthCheck"/>. The check is driven against loopback listeners, so no
/// container runtime is required and the result is deterministic.
/// </summary>
public class RocketMQHealthCheckTests
{
    [Fact]
    public async Task ReportsHealthyWhenNoEndpointIsExposed()
    {
        var resource = new RocketMQResource("rocketmq");

        var result = await CheckAsync(resource);

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Contains("No RocketMQ endpoint", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsUnhealthyWhenTheNameServerEndpointIsNotAllocated()
    {
        var builder = CreateBuilder();
        builder.AddRocketMQ("rocketmq");

        // The orchestrator assigns the allocated endpoint; before it runs the health check must report a problem
        // instead of claiming health.
        var result = await RunHealthCheckAsync(builder);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("nameserver", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsUnhealthyWhenTheNameServerDoesNotAcceptConnections()
    {
        var builder = CreateBuilder();
        builder.AddRocketMQ("rocketmq");
        AllocateEndpoints(GetRocketMQResource(builder), nameServerPort: GetUnusedPort());

        var result = await RunHealthCheckAsync(builder);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.StartsWith("nameserver:", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsHealthyWhenTheNameServerAcceptsConnectionsAndTheProxySpeaksHttp2()
    {
        using var nameServerListener = CreateListener();
        using var proxyListener = new Http2Listener();

        var builder = CreateBuilder();
        builder.AddRocketMQ("rocketmq").WithProxy();
        AllocateEndpoints(
            GetRocketMQResource(builder),
            nameServerPort: GetPort(nameServerListener),
            proxyPort: proxyListener.Port);

        var result = await RunHealthCheckAsync(builder);

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Contains("speaks HTTP/2", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsOnlyTheFailingEndpointWhenTheProxyDoesNotSpeakHttp2()
    {
        using var nameServerListener = CreateListener();
        using var proxyListener = CreateListener();

        var builder = CreateBuilder();
        builder.AddRocketMQ("rocketmq").WithProxy();
        AllocateEndpoints(
            GetRocketMQResource(builder),
            nameServerPort: GetPort(nameServerListener),
            proxyPort: GetPort(proxyListener));

        // A port forwarder accepts the TCP connection while the container is still starting. Unless the endpoint
        // completes the HTTP/2 handshake it must not be reported as ready.
        var result = await RunHealthCheckAsync(builder);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.StartsWith("proxy:", result.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("nameserver:", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HonorsCancellation()
    {
        using var listener = CreateListener();

        var builder = CreateBuilder();
        builder.AddRocketMQ("rocketmq");
        AllocateEndpoints(GetRocketMQResource(builder), nameServerPort: GetPort(listener));

        using var cancellationTokenSource = new CancellationTokenSource();
        await cancellationTokenSource.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RocketMQHealthCheck(GetRocketMQResource(builder))
            .CheckHealthAsync(new HealthCheckContext(), cancellationTokenSource.Token));
    }

    [Theory]
    [InlineData("localhost:9876", "localhost", 9876)]
    [InlineData("127.0.0.1:9876", "127.0.0.1", 9876)]
    [InlineData("[::1]:9876", "::1", 9876)]
    [InlineData("[2001:db8::1]:9876", "2001:db8::1", 9876)]
    [InlineData("host.docker.internal:65535", "host.docker.internal", 65535)]
    public void ParsesHostAndPortAddresses(string address, string expectedHost, int expectedPort)
    {
        var (host, port) = RocketMQHealthCheck.ParseHostAndPort(address);

        Assert.Equal(expectedHost, host);
        Assert.Equal(expectedPort, port);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("localhost:")]
    [InlineData("localhost:http")]
    [InlineData("localhost:0")]
    [InlineData("localhost:65536")]
    [InlineData(":9876")]
    public void RejectsAddressesThatAreNotHostAndPortPairs(string address)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => RocketMQHealthCheck.ParseHostAndPort(address));

        Assert.Contains(address, exception.Message, StringComparison.Ordinal);
    }

    private static Task<HealthCheckResult> CheckAsync(RocketMQResource resource)
    {
        return new RocketMQHealthCheck(resource).CheckHealthAsync(new HealthCheckContext());
    }
}
