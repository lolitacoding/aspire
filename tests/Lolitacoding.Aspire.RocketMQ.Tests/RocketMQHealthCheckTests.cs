using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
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
    public async Task ReportsUnhealthyWhenNoBrokerIsConfigured()
    {
        var resource = new RocketMQResource("rocketmq");

        var result = await CheckAsync(resource);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("No Broker", result.Description, StringComparison.Ordinal);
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
        using var nameServerListener = new NameServerListener();
        using var proxyListener = new Http2Listener();

        var builder = CreateBuilder();
        builder.AddRocketMQ("rocketmq").WithProxy();
        AllocateEndpoints(
            GetRocketMQResource(builder),
            nameServerPort: nameServerListener.Port,
            proxyPort: proxyListener.Port);

        var result = await RunHealthCheckAsync(builder);

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Contains("speaks HTTP/2", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsOnlyTheFailingEndpointWhenTheProxyDoesNotSpeakHttp2()
    {
        using var nameServerListener = new NameServerListener();
        using var proxyListener = CreateListener();

        var builder = CreateBuilder();
        builder.AddRocketMQ("rocketmq").WithProxy();
        AllocateEndpoints(
            GetRocketMQResource(builder),
            nameServerPort: nameServerListener.Port,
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

        await using var provider = builder.Services.BuildServiceProvider();
        var check = new RocketMQHealthCheck(GetRocketMQResource(builder), provider.GetRequiredService<ResourceNotificationService>());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.CheckHealthAsync(
            new HealthCheckContext(), cancellationTokenSource.Token));
    }

    [Fact]
    public async Task ReportsUnhealthyWhenTheBrokerHasNotRegisteredEvenIfTheProxyIsReady()
    {
        using var nameServer = new NameServerListener("{\"brokerAddrTable\":{}}");
        using var proxy = new Http2Listener();
        var builder = CreateBuilder();
        builder.AddRocketMQ("rocketmq").WithProxy();
        AllocateEndpoints(GetRocketMQResource(builder), nameServerPort: nameServer.Port, proxyPort: proxy.Port);

        var result = await RunHealthCheckAsync(builder);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("No Broker is registered", result.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("proxy:", result.Description, StringComparison.Ordinal);
        using var request = JsonDocument.Parse(nameServer.LastRequestHeader!);
        Assert.Equal(106, request.RootElement.GetProperty("code").GetInt32());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Starting")]
    [InlineData("FailedToStart")]
    [InlineData("Exited")]
    public async Task ReportsUnhealthyWhenTheBrokerIsNotRunningDespiteAStaleRegistration(string? brokerState)
    {
        using var nameServer = new NameServerListener();
        using var proxy = new Http2Listener();
        var builder = CreateBuilder();
        builder.AddRocketMQ("rocketmq").WithProxy();
        AllocateEndpoints(GetRocketMQResource(builder), nameServerPort: nameServer.Port, proxyPort: proxy.Port);

        var result = await RunHealthCheckAsync(builder, brokerState: brokerState);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("broker:", result.Description, StringComparison.Ordinal);
        Assert.Contains("not running", result.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("nameserver:", result.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("proxy:", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsUnhealthyAfterARunningBrokerExitsWhileTheProxyRemainsReady()
    {
        using var nameServer = new NameServerListener();
        using var proxy = new Http2Listener();
        var builder = CreateBuilder();
        builder.AddRocketMQ("rocketmq").WithProxy();
        var resource = GetRocketMQResource(builder);
        AllocateEndpoints(resource, nameServerPort: nameServer.Port, proxyPort: proxy.Port);
        await using var provider = builder.Services.BuildServiceProvider();
        var notifications = provider.GetRequiredService<ResourceNotificationService>();
        var check = new RocketMQHealthCheck(resource, notifications);
        await notifications.PublishUpdateAsync(resource.Broker!, snapshot => snapshot with { State = KnownResourceStates.Running });
        Assert.Equal(HealthStatus.Healthy, (await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken)).Status);

        await notifications.PublishUpdateAsync(resource.Broker!, snapshot => snapshot with { State = KnownResourceStates.Exited });
        var result = await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("broker:", result.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"brokerAddrTable\":{}}")]
    [InlineData("{\"brokerAddrTable\":{\"broker\":{\"brokerAddrs\":{}}}}")]
    [InlineData("{\"brokerAddrTable\":{\"broker\":{\"brokerAddrs\":{\"0\":\"\"}}}}")]
    public void RejectsResponsesWithoutARegisteredBrokerAddress(string body)
    {
        var response = CreateRegistrationResponse(body);

        var exception = Assert.Throws<InvalidOperationException>(() => RocketMQNameServerProbe.ValidateResponse(response));

        Assert.Contains("No Broker is registered", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AcceptsTheFastJsonNumericBrokerAddressKeysReturnedByRocketMQ()
    {
        // Captured from the pinned RocketMQ 5.5.0 image's GET_BROKER_CLUSTER_INFO response.
        var body = """
            {"brokerAddrTable":{"e623e1d66e0a":{"brokerAddrs":{0:"172.17.0.2:10911"},"brokerName":"e623e1d66e0a","cluster":"DefaultCluster","enableActingMaster":false}},"clusterAddrTable":{"DefaultCluster":["e623e1d66e0a"]}}
            """;

        RocketMQNameServerProbe.ValidateResponse(CreateRegistrationResponse(body));
    }

    [Fact]
    public void DoesNotRewriteNumericLookingPropertyNamesInsideStrings()
    {
        // Quoting the "0:" inside the address string would corrupt this otherwise valid response.
        var body = """
            {"brokerAddrTable":{"broker":{"brokerAddrs":{0:"host{0:10911"},"remark":"escaped quote: \" and slash: \\"}}}
            """;

        RocketMQNameServerProbe.ValidateResponse(CreateRegistrationResponse(body));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(0x01000001)]
    [InlineData(65535)]
    public void RejectsInvalidRemotingHeaderLengthsAndEncodings(int headerMarker)
    {
        var response = new byte[16];
        BinaryPrimitives.WriteInt32BigEndian(response, headerMarker);

        Assert.Throws<InvalidOperationException>(() => RocketMQNameServerProbe.ValidateResponse(response));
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

    private static async Task<HealthCheckResult> CheckAsync(RocketMQResource resource)
    {
        var builder = CreateBuilder();
        await using var provider = builder.Services.BuildServiceProvider();
        return await new RocketMQHealthCheck(resource, provider.GetRequiredService<ResourceNotificationService>())
            .CheckHealthAsync(new HealthCheckContext());
    }

    private static byte[] CreateRegistrationResponse(string body)
    {
        var header = "{\"code\":0,\"opaque\":1}"u8;
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var response = new byte[4 + header.Length + bodyBytes.Length];
        BinaryPrimitives.WriteInt32BigEndian(response, header.Length);
        header.CopyTo(response.AsSpan(4));
        bodyBytes.CopyTo(response.AsSpan(4 + header.Length));
        return response;
    }
}
