using System.Net;
using System.Net.Sockets;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lolitacoding.Aspire.RocketMQ.Tests;

/// <summary>
/// Assertion helpers shared by the hosting unit tests. They only read the application model, so every test that
/// uses them runs without a container runtime.
/// </summary>
internal static class RocketMQTestHelpers
{
    /// <summary>
    /// Creates a builder whose resources can be inspected without Docker and without an AppHost.
    /// </summary>
    internal static IDistributedApplicationBuilder CreateBuilder()
    {
        return DistributedApplication.CreateBuilder(new DistributedApplicationOptions
        {
            Args = [],
            DisableDashboard = true,
        });
    }

    internal static RocketMQResource GetRocketMQResource(
        IDistributedApplicationBuilder builder,
        string name = "rocketmq")
    {
        Assert.True(builder.Resources.TryGetByName(name, out var resource), $"Resource '{name}' was not registered.");
        return Assert.IsType<RocketMQResource>(resource);
    }

    internal static void AssertImage(IResource resource, string image, string tag)
    {
        var annotation = Assert.Single(resource.Annotations.OfType<ContainerImageAnnotation>());
        Assert.Equal(image, annotation.Image);
        Assert.Equal(tag, annotation.Tag);
        Assert.Equal(RocketMQContainerImageTags.Registry, annotation.Registry);
    }

    internal static async Task<List<object>> GetCommandLineArgsAsync(IResource resource)
    {
        var context = new CommandLineArgsCallbackContext([], resource, CancellationToken.None);

        foreach (var annotation in resource.Annotations.OfType<CommandLineArgsCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        return [.. context.Args];
    }

    internal static async Task<Dictionary<string, object>> GetEnvironmentVariablesAsync(IResource resource)
    {
        var context = new EnvironmentCallbackContext(
            new DistributedApplicationExecutionContext(DistributedApplicationOperation.Run));

        foreach (var annotation in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        return context.EnvironmentVariables;
    }

    /// <summary>
    /// Assigns allocated endpoints the way the orchestrator would, so the connection string and the health check
    /// can be evaluated. Pass a <paramref name="nameServerPort"/> or <paramref name="proxyPort"/> to simulate a
    /// host port that the caller requested; otherwise the container target port is used.
    /// </summary>
    internal static void AllocateEndpoints(
        RocketMQResource resource,
        int? nameServerPort = null,
        int? proxyPort = null,
        string host = "localhost")
    {
        var ports = new Dictionary<string, int?>
        {
            [RocketMQNameServerResource.EndpointName] = nameServerPort,
            [RocketMQProxyResource.EndpointName] = proxyPort,
        };

        foreach (var child in new IResource?[] { resource.NameServer, resource.Broker, resource.Proxy, resource.Dashboard })
        {
            foreach (var annotation in child?.Annotations.OfType<EndpointAnnotation>() ?? [])
            {
                var port = annotation.Name is { } name && ports.TryGetValue(name, out var requested) && requested is { } value
                    ? value
                    : annotation.TargetPort!.Value;

                annotation.AllocatedEndpoint = new AllocatedEndpoint(annotation, host, port, host);
            }
        }
    }

    internal static async Task<HealthCheckResult> RunHealthCheckAsync(
        IDistributedApplicationBuilder builder,
        string name = "rocketmq")
    {
        await using var serviceProvider = builder.Services.BuildServiceProvider();
        var options = serviceProvider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;
        var registration = Assert.Single(options.Registrations, item => item.Name == $"{name}-health");
        var healthCheck = registration.Factory(serviceProvider);

        return await healthCheck.CheckHealthAsync(new HealthCheckContext { Registration = registration });
    }

    internal static TcpListener CreateListener()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return listener;
    }

    internal static int GetPort(TcpListener listener) => ((IPEndPoint)listener.LocalEndpoint).Port;

    internal static int GetUnusedPort()
    {
        using var listener = CreateListener();
        return GetPort(listener);
    }

    /// <summary>
    /// A loopback listener that answers the HTTP/2 connection preface with a SETTINGS frame. The hosting health
    /// check treats that answer as the Proxy readiness signal, so the tests can exercise it without containers.
    /// </summary>
    internal sealed class Http2Listener : IDisposable
    {
        private static readonly byte[] ServerSettingsFrame = [0, 0, 0, 0x04, 0, 0, 0, 0, 0];

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Thread _thread;
        private volatile bool _stopped;

        internal Http2Listener()
        {
            _listener.Start();
            _thread = new Thread(Listen)
            {
                IsBackground = true,
                Name = "RocketMQ test HTTP/2 listener",
            };
            _thread.Start();
        }

        internal int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public void Dispose()
        {
            _stopped = true;
            _listener.Stop();
            _thread.Join(TimeSpan.FromSeconds(5));
        }

        private void Listen()
        {
            while (!_stopped)
            {
                TcpClient client;

                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (SocketException) when (_stopped)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                using (client)
                {
                    client.ReceiveTimeout = 5000;

                    try
                    {
                        var stream = client.GetStream();

                        // The probe sends the 24 byte HTTP/2 client preface followed by an empty SETTINGS frame.
                        // Read both before answering so the client never has unread data in flight.
                        var preface = new byte[24];
                        stream.ReadExactly(preface);
                        var clientSettings = new byte[9];
                        stream.ReadExactly(clientSettings);

                        stream.Write(ServerSettingsFrame);
                        stream.Flush();

                        // Drain until the probe closes the connection. Disposing a socket that still has unread
                        // data pending makes Windows send a RST, and a RST can discard the SETTINGS frame before
                        // the probe reads it.
                        var buffer = new byte[9];
                        while (stream.Read(buffer) > 0)
                        {
                        }
                    }
                    catch (IOException)
                    {
                        // The probe can close the connection as soon as it has its answer.
                    }
                    catch (SocketException)
                    {
                        // The probe can close the connection as soon as it has its answer.
                    }
                }
            }
        }
    }
}
