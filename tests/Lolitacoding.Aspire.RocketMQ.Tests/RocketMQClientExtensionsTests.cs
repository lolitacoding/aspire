using Lolitacoding.Aspire.RocketMQ;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Org.Apache.Rocketmq;
using Xunit;
using static Lolitacoding.Aspire.RocketMQ.Tests.ClientTestHelpers;

namespace Lolitacoding.Aspire.RocketMQ.Tests;

/// <summary>
/// Unit tests for the RocketMQ client integration. They assert the settings, the registration of the client
/// services and the health check; the connection to a real Proxy is covered by the integration tests.
/// </summary>
public class RocketMQClientExtensionsTests
{
    private const string ConnectionName = "rocketmq";

    [Fact]
    public void AddRocketMQClientRequiresAConnectionString()
    {
        var builder = CreateBuilder();

        var exception = Assert.Throws<InvalidOperationException>(() => builder.AddRocketMQClient(ConnectionName));

        Assert.Contains("ConnectionStrings:rocketmq", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddRocketMQClientRejectsAnEmptyConnectionName()
    {
        var builder = CreateBuilder();

        Assert.Throws<ArgumentException>(() => builder.AddRocketMQClient(string.Empty));
    }

    [Fact]
    public void AddRocketMQClientExplainsThatTheProxySegmentIsRequired()
    {
        var builder = CreateBuilder("NameServer=localhost:9876");

        var exception = Assert.Throws<InvalidOperationException>(
            () => builder.AddRocketMQClient(ConnectionName));

        // The official .NET client is gRPC only, so the error has to point at WithProxy.
        Assert.Contains("WithProxy", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddRocketMQClientRejectsUnknownConnectionStringKeys()
    {
        var builder = CreateBuilder("NameServer=localhost:9876;Proxy=localhost:8081;Broker=localhost:10911");

        var exception = Assert.Throws<InvalidOperationException>(
            () => builder.AddRocketMQClient(ConnectionName));

        Assert.Contains("Broker", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddRocketMQClientRejectsAMalformedConnectionString()
    {
        var builder = CreateBuilder("Proxy");

        Assert.Throws<InvalidOperationException>(() => builder.AddRocketMQClient(ConnectionName));
    }

    [Fact]
    public void AddRocketMQClientRegistersTheClientConfigOfTheProxyEndpoint()
    {
        var builder = CreateBuilder("NameServer=localhost:9876;Proxy=localhost:8081");

        builder.AddRocketMQClient(ConnectionName);

        var clientConfig = GetService<ClientConfig>(builder);

        Assert.Equal("localhost:8081", clientConfig.Endpoints);
    }

    [Fact]
    public void AddRocketMQClientDisablesSslByDefaultEvenThoughTheClientConfigEnablesIt()
    {
        var builder = CreateBuilder("NameServer=localhost:9876;Proxy=localhost:8081");

        builder.AddRocketMQClient(ConnectionName);

        // ClientConfig defaults SslEnabled to true, so the default (false) has to be applied explicitly.
        Assert.False(GetService<ClientConfig>(builder).SslEnabled);
    }

    [Fact]
    public void AddRocketMQClientRegistersTheClientFactory()
    {
        var builder = CreateBuilder("NameServer=localhost:9876;Proxy=localhost:8081");

        builder.AddRocketMQClient(ConnectionName);

        var factory = GetService<IRocketMQClientFactory>(builder);

        Assert.Same(GetService<ClientConfig>(builder), factory.ClientConfig);
    }

    [Fact]
    public void AddRocketMQClientBindsTheSettingsFromTheConfigurationSection()
    {
        var builder = CreateBuilder(
            "NameServer=localhost:9876;Proxy=localhost:8081",
            new Dictionary<string, string?>
            {
                ["Aspire:RocketMQ:Client:Namespace"] = "tenant-a",
                ["Aspire:RocketMQ:Client:RequestTimeout"] = "00:00:07",
                ["Aspire:RocketMQ:Client:SslEnabled"] = "true",
            });

        builder.AddRocketMQClient(ConnectionName);

        var clientConfig = GetService<ClientConfig>(builder);

        Assert.Equal("tenant-a", clientConfig.Namespace);
        Assert.Equal(TimeSpan.FromSeconds(7), clientConfig.RequestTimeout);
        Assert.True(clientConfig.SslEnabled);
    }

    [Fact]
    public void AddRocketMQClientLetsTheConfigureCallbackWin()
    {
        var builder = CreateBuilder(
            "NameServer=localhost:9876;Proxy=localhost:8081",
            new Dictionary<string, string?>
            {
                ["Aspire:RocketMQ:Client:Namespace"] = "tenant-a",
            });

        builder.AddRocketMQClient(ConnectionName, settings => settings.Namespace = "tenant-b");

        Assert.Equal("tenant-b", GetService<ClientConfig>(builder).Namespace);

        var settings = GetService<RocketMQClientSettings>(builder);
        Assert.Equal("tenant-b", settings.Namespace);
        Assert.Equal("NameServer=localhost:9876;Proxy=localhost:8081", settings.ConnectionString);
    }

    [Fact]
    public void AddRocketMQClientUsesTheSettingsConnectionStringWhenTheHostDoesNotInjectOne()
    {
        var builder = CreateBuilder(
            connectionString: null,
            new Dictionary<string, string?>
            {
                ["Aspire:RocketMQ:Client:ConnectionString"] = "NameServer=localhost:9876;Proxy=localhost:18081",
            });

        builder.AddRocketMQClient(ConnectionName);

        Assert.Equal("localhost:18081", GetService<ClientConfig>(builder).Endpoints);
    }

    [Fact]
    public void AddRocketMQClientRejectsAnAccessKeyWithoutAnAccessSecret()
    {
        var builder = CreateBuilder("NameServer=localhost:9876;Proxy=localhost:8081");

        var exception = Assert.Throws<InvalidOperationException>(() => builder.AddRocketMQClient(
            ConnectionName,
            settings => settings.AccessKey = "key"));

        Assert.Contains("AccessSecret", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddRocketMQClientUsesTheAclCredentialsWhenTheyAreConfigured()
    {
        var builder = CreateBuilder("NameServer=localhost:9876;Proxy=localhost:8081");

        builder.AddRocketMQClient(ConnectionName, settings =>
        {
            settings.AccessKey = "key";
            settings.AccessSecret = "secret";
        });

        var provider = Assert.IsType<StaticSessionCredentialsProvider>(
            GetService<ClientConfig>(builder).SessionCredentialsProvider);

        Assert.Equal("key", provider.SessionCredentials.AccessKey);
        Assert.Equal("secret", provider.SessionCredentials.AccessSecret);
    }

    [Fact]
    public void AddKeyedRocketMQClientRegistersKeyedServices()
    {
        var builder = CreateBuilder("NameServer=localhost:9876;Proxy=localhost:8081");

        builder.AddKeyedRocketMQClient(ConnectionName);

        using var serviceProvider = builder.Services.BuildServiceProvider();

        var factory = serviceProvider.GetRequiredKeyedService<IRocketMQClientFactory>(ConnectionName);
        Assert.Equal("localhost:8081", factory.ClientConfig.Endpoints);
        Assert.NotNull(serviceProvider.GetRequiredKeyedService<RocketMQClientSettings>(ConnectionName));
        Assert.NotNull(serviceProvider.GetRequiredKeyedService<ClientConfig>(ConnectionName));

        // Keyed registrations must not be resolvable without the key.
        Assert.Null(serviceProvider.GetService<IRocketMQClientFactory>());
    }

    [Fact]
    public async Task HealthCheckIsRegisteredAndReportsHealthyWhenTheProxyAcceptsConnections()
    {
        using var listener = CreateListener();

        var builder = CreateBuilder($"NameServer=localhost:9876;Proxy=127.0.0.1:{GetPort(listener)}");
        builder.AddRocketMQClient(ConnectionName);

        var result = await RunHealthCheckAsync(builder);

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task HealthCheckReportsUnhealthyWhenTheProxyIsNotReachable()
    {
        var builder = CreateBuilder($"NameServer=localhost:9876;Proxy=127.0.0.1:{GetUnusedPort()}");
        builder.AddRocketMQClient(ConnectionName);

        var result = await RunHealthCheckAsync(builder);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.NotNull(result.Exception);
    }

    [Fact]
    public void HealthCheckIsNotRegisteredWhenItIsDisabled()
    {
        var builder = CreateBuilder("NameServer=localhost:9876;Proxy=localhost:8081");

        builder.AddRocketMQClient(ConnectionName, settings => settings.DisableHealthChecks = true);

        using var serviceProvider = builder.Services.BuildServiceProvider();
        var registrations = serviceProvider
            .GetRequiredService<IOptions<HealthCheckServiceOptions>>()
            .Value
            .Registrations;

        Assert.DoesNotContain(registrations, registration => registration.Name.Contains("rocketmq", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheClientFactoryShutsDownTheClientsWhenTheHostStops()
    {
        var builder = CreateBuilder("NameServer=localhost:9876;Proxy=localhost:8081");

        builder.AddRocketMQClient(ConnectionName);

        await using var serviceProvider = builder.Services.BuildServiceProvider();

        var factory = serviceProvider.GetRequiredService<IRocketMQClientFactory>();

        // The hosted service owns the lifetime of the factory and of the clients it created.
        var hostedService = Assert.Single(
            serviceProvider.GetServices<IHostedService>(),
            service => service.GetType().Name.Equals("RocketMQClientHostedService", StringComparison.Ordinal));

        await hostedService.StartAsync(CancellationToken.None);
        await hostedService.StopAsync(CancellationToken.None);

        // After the host stopped, the factory must refuse to create clients, and disposing it again (which the
        // container does when the provider is disposed) must not fail.
        await Assert.ThrowsAsync<ObjectDisposedException>(() => factory.CreateProducerAsync(_ => { }));
    }

    [Fact]
    public void AddRocketMQClientRejectsAnAccessSecretWithoutAnAccessKey()
    {
        var builder = CreateBuilder("NameServer=localhost:9876;Proxy=localhost:8081");

        var exception = Assert.Throws<InvalidOperationException>(() => builder.AddRocketMQClient(
            ConnectionName,
            settings => settings.AccessSecret = "secret"));

        Assert.Contains("AccessKey", exception.Message, StringComparison.Ordinal);
        Assert.Contains("AccessSecret", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddRocketMQClientIgnoresWhitespaceCredentials()
    {
        var builder = CreateBuilder("NameServer=localhost:9876;Proxy=localhost:8081");

        builder.AddRocketMQClient(ConnectionName, settings =>
        {
            settings.AccessKey = "  ";
            settings.AccessSecret = "  ";
        });

        Assert.Null(GetService<ClientConfig>(builder).SessionCredentialsProvider);
    }

    [Fact]
    public void AddRocketMQClientBindsTheCredentialsFromTheConfigurationSection()
    {
        var builder = CreateBuilder(
            "NameServer=localhost:9876;Proxy=localhost:8081",
            new Dictionary<string, string?>
            {
                ["Aspire:RocketMQ:Client:AccessKey"] = "key",
                ["Aspire:RocketMQ:Client:AccessSecret"] = "secret",
            });

        builder.AddRocketMQClient(ConnectionName);

        var provider = Assert.IsType<StaticSessionCredentialsProvider>(
            GetService<ClientConfig>(builder).SessionCredentialsProvider);

        Assert.Equal("key", provider.SessionCredentials.AccessKey);
        Assert.Equal("secret", provider.SessionCredentials.AccessSecret);
    }

    [Fact]
    public void AddRocketMQClientPrefersTheInjectedConnectionStringOverTheSettings()
    {
        var builder = CreateBuilder(
            "NameServer=localhost:9876;Proxy=localhost:8081",
            new Dictionary<string, string?>
            {
                ["Aspire:RocketMQ:Client:ConnectionString"] = "NameServer=localhost:9876;Proxy=localhost:9999",
            });

        builder.AddRocketMQClient(ConnectionName);

        Assert.Equal("localhost:8081", GetService<ClientConfig>(builder).Endpoints);

        // The settings expose the effective connection string, so consumers see what the client uses.
        Assert.Equal(
            "NameServer=localhost:9876;Proxy=localhost:8081",
            GetService<RocketMQClientSettings>(builder).ConnectionString);
    }

    [Fact]
    public void HealthCheckCanBeDisabledThroughConfiguration()
    {
        var builder = CreateBuilder(
            "NameServer=localhost:9876;Proxy=localhost:8081",
            new Dictionary<string, string?>
            {
                ["Aspire:RocketMQ:Client:DisableHealthChecks"] = "true",
            });

        builder.AddRocketMQClient(ConnectionName);

        using var serviceProvider = builder.Services.BuildServiceProvider();
        var registrations = serviceProvider
            .GetRequiredService<IOptions<HealthCheckServiceOptions>>()
            .Value
            .Registrations;

        Assert.DoesNotContain(
            registrations,
            registration => registration.Name.Contains("rocketmq", StringComparison.Ordinal));
    }

    [Fact]
    public void AddRocketMQClientAcceptsEmptySegmentsAndTrailingSemicolons()
    {
        var builder = CreateBuilder("NameServer=localhost:9876;;Proxy=localhost:8081;");

        builder.AddRocketMQClient(ConnectionName);

        Assert.Equal("localhost:8081", GetService<ClientConfig>(builder).Endpoints);
    }

    [Fact]
    public void AddRocketMQClientRejectsAWhitespaceConnectionString()
    {
        var builder = CreateBuilder("   ");

        var exception = Assert.Throws<InvalidOperationException>(() => builder.AddRocketMQClient(ConnectionName));

        Assert.Contains("ConnectionStrings:rocketmq", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheKeyedHostedServiceShutsTheKeyedClientFactoryDownWhenTheHostStops()
    {
        var builder = CreateBuilder(
            "NameServer=localhost:9876;Proxy=localhost:8081",
            connectionName: "orders");

        builder.AddKeyedRocketMQClient("orders");

        await using var serviceProvider = builder.Services.BuildServiceProvider();

        var factory = serviceProvider.GetRequiredKeyedService<IRocketMQClientFactory>("orders");
        var hostedService = Assert.Single(
            serviceProvider.GetServices<IHostedService>(),
            service => service.GetType().Name.Equals("RocketMQClientHostedService", StringComparison.Ordinal));

        await hostedService.StartAsync(CancellationToken.None);
        await hostedService.StopAsync(CancellationToken.None);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => factory.CreateProducerAsync(_ => { }));
    }

    [Fact]
    public void KeyedAndUnkeyedClientsCanBeRegisteredSideBySide()
    {
        var builder = CreateBuilder(
            "NameServer=localhost:9876;Proxy=localhost:8081",
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:orders"] = "NameServer=localhost:9876;Proxy=localhost:8082",
            });

        builder.AddRocketMQClient(ConnectionName);
        builder.AddKeyedRocketMQClient("orders");

        using var serviceProvider = builder.Services.BuildServiceProvider();

        Assert.Equal("localhost:8081", serviceProvider.GetRequiredService<ClientConfig>().Endpoints);
        Assert.Equal("localhost:8082", serviceProvider.GetRequiredKeyedService<ClientConfig>("orders").Endpoints);
        Assert.NotSame(
            serviceProvider.GetRequiredService<IRocketMQClientFactory>(),
            serviceProvider.GetRequiredKeyedService<IRocketMQClientFactory>("orders"));
    }

    [Fact]
    public async Task HostedServiceHonorsTheShutdownCancellationToken()
    {
        var builder = CreateBuilder("NameServer=localhost:9876;Proxy=localhost:8081");
        builder.AddRocketMQClient(ConnectionName);
        await using var serviceProvider = builder.Services.BuildServiceProvider();
        var factory = (RocketMQClientFactory)serviceProvider.GetRequiredService<IRocketMQClientFactory>();
        var allowDisposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await factory.BuildAsync(() => Task.FromResult(new BlockingClient(allowDisposal.Task)));
        var hostedService = new RocketMQClientHostedService(serviceProvider, serviceKey: null);
        using var timeout = new CancellationTokenSource();
        await timeout.CancelAsync();

        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hostedService.StopAsync(timeout.Token));
        }
        finally
        {
            allowDisposal.TrySetResult();
        }

        await factory.DisposeAsync();
    }

    private sealed class BlockingClient(Task disposal) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => new(disposal);
    }
}
