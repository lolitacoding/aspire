using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lolitacoding.Aspire.RocketMQ.Tests;

/// <summary>
/// Helpers shared by the client integration unit tests. They build a host without starting it, so no RocketMQ
/// deployment (and no container runtime) is needed.
/// </summary>
internal static class ClientTestHelpers
{
    internal static HostApplicationBuilder CreateBuilder(
        string? connectionString = null,
        Dictionary<string, string?>? configuration = null,
        string connectionName = "rocketmq")
    {
        var builder = Host.CreateApplicationBuilder();

        var values = new Dictionary<string, string?>(configuration ?? []);

        if (connectionString is not null)
        {
            values[$"ConnectionStrings:{connectionName}"] = connectionString;
        }

        if (values.Count > 0)
        {
            builder.Configuration.AddInMemoryCollection(values);
        }

        return builder;
    }

    internal static TService GetService<TService>(HostApplicationBuilder builder)
        where TService : notnull
    {
        using var serviceProvider = builder.Services.BuildServiceProvider();

        return serviceProvider.GetRequiredService<TService>();
    }

    internal static async Task<HealthCheckResult> RunHealthCheckAsync(
        HostApplicationBuilder builder,
        string connectionName = "rocketmq")
    {
        await using var serviceProvider = builder.Services.BuildServiceProvider();
        var options = serviceProvider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;
        var registration = Assert.Single(
            options.Registrations,
            item => item.Name.Equals($"rocketmq-{connectionName}-health", StringComparison.Ordinal));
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
}
