using System.Globalization;
using System.Net.Sockets;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Lolitacoding.Aspire.Hosting.RocketMQ;

/// <summary>
/// Health check that verifies that the RocketMQ endpoints a host process can reach are ready: the NameServer
/// accepts TCP connections and, when configured, the gRPC Proxy answers an HTTP/2 handshake.
/// </summary>
/// <remarks>
/// RocketMQ exposes no HTTP readiness endpoint on the NameServer, the Broker or the Proxy. A plain TCP connect
/// is not enough for the Proxy: container platform port forwarders accept (and immediately reset) connections
/// while the container process is still starting, so a TCP probe would report the Proxy as ready before
/// <c>mqproxy</c> is listening. Completing the HTTP/2 client preface therefore also proves that the gRPC server
/// is up. The Proxy only starts after the Broker has registered with the NameServer (its startup command polls
/// <c>mqadmin clusterList</c>), so a Proxy that answers HTTP/2 also means the Broker joined the cluster.
/// </remarks>
internal sealed class RocketMQHealthCheck : IHealthCheck
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);

    // The HTTP/2 connection preface and an empty SETTINGS frame. An HTTP/2 server must answer with its own
    // SETTINGS frame, which is what makes this a real readiness signal for a gRPC endpoint.
    private static readonly byte[] Http2ClientPreface =
    [
        (byte)'P', (byte)'R', (byte)'I', (byte)' ', (byte)'*', (byte)' ', (byte)'H', (byte)'T', (byte)'T', (byte)'P',
        (byte)'/', (byte)'2', (byte)'.', (byte)'0', (byte)'\r', (byte)'\n',
        (byte)'\r', (byte)'\n', (byte)'S', (byte)'M', (byte)'\r', (byte)'\n', (byte)'\r', (byte)'\n',
    ];

    private static readonly byte[] EmptySettingsFrame = [0, 0, 0, 0x04, 0, 0, 0, 0, 0];

    private readonly RocketMQResource _resource;

    /// <summary>
    /// Initializes a new instance of the <see cref="RocketMQHealthCheck"/> class.
    /// </summary>
    /// <param name="resource">
    /// The logical RocketMQ resource. The endpoints are read lazily so that a Proxy added after the health check
    /// was registered is still probed.
    /// </param>
    public RocketMQHealthCheck(RocketMQResource resource)
    {
        _resource = resource;
    }

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var failures = new List<string>();
        var probed = 0;

        foreach (var (label, endpoint) in GetProbes())
        {
            probed++;

            try
            {
                var (host, port) = await ResolveAsync(endpoint, cancellationToken).ConfigureAwait(false);

                if (string.Equals(label, "proxy", StringComparison.Ordinal))
                {
                    await ProbeHttp2Async(host, port, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await ProbeTcpAsync(host, port, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                failures.Add($"{label}: {exception.Message}");
            }
        }

        if (failures.Count > 0)
        {
            return HealthCheckResult.Unhealthy(string.Join("; ", failures));
        }

        return probed switch
        {
            0 => HealthCheckResult.Healthy("No RocketMQ endpoint is exposed."),
            1 => HealthCheckResult.Healthy("The RocketMQ NameServer accepts connections."),
            _ => HealthCheckResult.Healthy("The RocketMQ NameServer accepts connections and the Proxy speaks HTTP/2."),
        };
    }

    private IEnumerable<(string Label, EndpointReference Endpoint)> GetProbes()
    {
        if (_resource.NameServer is { } nameServer)
        {
            yield return ("nameserver", nameServer.NameServerEndpoint);
        }

        if (_resource.Proxy is { } proxy)
        {
            yield return ("proxy", proxy.ProxyEndpoint);
        }
    }

    private static async Task<(string Host, int Port)> ResolveAsync(
        EndpointReference endpoint,
        CancellationToken cancellationToken)
    {
        // Resolving the endpoint property would wait until the orchestrator allocates the endpoint, which can take
        // arbitrarily long (or never happen). Check the allocation first so an unallocated endpoint is reported as
        // unhealthy instead of blocking the health check.
        var annotation = endpoint.Resource.Annotations
            .OfType<EndpointAnnotation>()
            .FirstOrDefault(candidate => string.Equals(candidate.Name, endpoint.EndpointName, StringComparison.Ordinal));

        if (annotation?.AllocatedEndpoint is null)
        {
            throw new InvalidOperationException($"The endpoint of '{endpoint.Resource.Name}' is not allocated yet.");
        }

        var hostAndPort = await endpoint.Property(EndpointProperty.HostAndPort)
            .GetValueAsync(cancellationToken)
            .ConfigureAwait(false);

        if (string.IsNullOrEmpty(hostAndPort))
        {
            throw new InvalidOperationException($"The endpoint of '{endpoint.Resource.Name}' is not allocated yet.");
        }

        return ParseHostAndPort(hostAndPort);
    }

    private static async Task ProbeTcpAsync(string host, int port, CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(ConnectTimeout);

        using var client = new TcpClient();
        await client.ConnectAsync(host, port, timeoutSource.Token).ConfigureAwait(false);
    }

    private static async Task ProbeHttp2Async(string host, int port, CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(ConnectTimeout);

        using var client = new TcpClient();
        await client.ConnectAsync(host, port, timeoutSource.Token).ConfigureAwait(false);

        var stream = client.GetStream();
        await stream.WriteAsync(Http2ClientPreface, timeoutSource.Token).ConfigureAwait(false);
        await stream.WriteAsync(EmptySettingsFrame, timeoutSource.Token).ConfigureAwait(false);

        // The server answers with its own SETTINGS frame (type 0x04). A listener that is not the Proxy, such as a
        // port forwarder that accepted the connection early, closes the connection or sends something else.
        var frameHeader = new byte[9];
        await stream.ReadExactlyAsync(frameHeader, timeoutSource.Token).ConfigureAwait(false);

        if (frameHeader[3] != 0x04)
        {
            throw new InvalidOperationException(
                "The Proxy accepted the connection but did not answer with an HTTP/2 SETTINGS frame.");
        }
    }

    internal static (string Host, int Port) ParseHostAndPort(string hostAndPort)
    {
        var separator = hostAndPort.LastIndexOf(':');

        if (separator <= 0 ||
            !int.TryParse(hostAndPort[(separator + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ||
            port is < 1 or > 65535)
        {
            throw new InvalidOperationException($"'{hostAndPort}' is not a host:port address.");
        }

        var host = hostAndPort[..separator];

        // Endpoint references render IPv6 addresses as [::1], which TcpClient does not accept.
        if (host.StartsWith('[') && host.EndsWith(']'))
        {
            host = host[1..^1];
        }

        return (host, port);
    }
}
