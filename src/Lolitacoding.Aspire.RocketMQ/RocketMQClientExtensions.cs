using Lolitacoding.Aspire.RocketMQ;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Org.Apache.Rocketmq;

namespace Microsoft.Extensions.Hosting;

/// <summary>
/// Provides extension methods for registering the RocketMQ client integration.
/// </summary>
public static class RocketMQClientExtensions
{
    /// <summary>
    /// Registers the RocketMQ client integration of a connection.
    /// </summary>
    /// <param name="builder">The <see cref="IHostApplicationBuilder"/>.</param>
    /// <param name="connectionName">
    /// The name of the connection. In an Aspire AppHost this is the name of the RocketMQ resource that a
    /// referencing service was given with <c>WithReference</c>.
    /// </param>
    /// <param name="configureSettings">An optional callback that overrides the settings.</param>
    /// <remarks>
    /// <para>
    /// The connection string is expected in the <c>NameServer=host:port[;Proxy=host:port]</c> format that
    /// <c>Lolitacoding.Aspire.Hosting.RocketMQ</c> produces, and it must contain the <c>Proxy</c> segment.
    /// </para>
    /// <para>
    /// The method registers a singleton <see cref="ClientConfig"/>, a singleton
    /// <see cref="IRocketMQClientFactory"/>, an <see cref="IHostedService"/> that routes the RocketMQ client logs
    /// into the host logging pipeline and shuts the clients down on stop, and (unless it is disabled) a TCP health
    /// check of the Proxy.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// No connection string was found, or the connection string has no <c>Proxy</c> segment.
    /// </exception>
    public static void AddRocketMQClient(
        this IHostApplicationBuilder builder,
        string connectionName,
        Action<RocketMQClientSettings>? configureSettings = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(connectionName);

        AddRocketMQClientCore(builder, connectionName, serviceKey: null, configureSettings);
    }

    /// <summary>
    /// Registers the RocketMQ client integration of a connection as keyed services, so that an application can use
    /// several RocketMQ deployments side by side.
    /// </summary>
    /// <param name="builder">The <see cref="IHostApplicationBuilder"/>.</param>
    /// <param name="connectionName">
    /// The name of the connection. It is also the service key: resolve the services with
    /// <c>[FromKeyedServices(connectionName)]</c>.
    /// </param>
    /// <param name="configureSettings">An optional callback that overrides the settings.</param>
    /// <inheritdoc cref="AddRocketMQClient(IHostApplicationBuilder, string, Action{RocketMQClientSettings}?)" />
    public static void AddKeyedRocketMQClient(
        this IHostApplicationBuilder builder,
        string connectionName,
        Action<RocketMQClientSettings>? configureSettings = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(connectionName);

        AddRocketMQClientCore(builder, connectionName, connectionName, configureSettings);
    }

    private static void AddRocketMQClientCore(
        IHostApplicationBuilder builder,
        string connectionName,
        string? serviceKey,
        Action<RocketMQClientSettings>? configureSettings)
    {
        var settings = new RocketMQClientSettings();
        builder.Configuration.GetSection(RocketMQClientSettings.SectionName).Bind(settings);
        configureSettings?.Invoke(settings);

        var connectionString = builder.Configuration.GetConnectionString(connectionName) ?? settings.ConnectionString;

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"A RocketMQ connection string is required for '{connectionName}'. Add 'ConnectionStrings:" +
                $"{connectionName}' to configuration or set '{RocketMQClientSettings.SectionName}:ConnectionString'. " +
                "In an Aspire AppHost, reference the RocketMQ resource with WithReference, which injects the connection string.");
        }

        // The effective connection string is exposed through the settings, so that consumers of the settings see
        // the same value the client uses.
        settings.ConnectionString = connectionString;

        var connection = RocketMQConnectionString.Parse(connectionString);
        var proxy = connection.Proxy;

        if (string.IsNullOrWhiteSpace(proxy))
        {
            throw new InvalidOperationException(
                $"The RocketMQ connection string of '{connectionName}' has no '{RocketMQConnectionString.ProxySegment}' " +
                "segment. The official RocketMQ .NET client speaks gRPC and can only talk to the RocketMQ Proxy, so the " +
                "AppHost must enable it, for example: builder.AddRocketMQ(\"rocketmq\").WithProxy().");
        }

        var (proxyHost, proxyPort) = RocketMQEndpoint.SplitHostAndPort(proxy, connectionName);
        var clientConfig = CreateClientConfig(settings, proxy, connectionName);

        if (serviceKey is null)
        {
            builder.Services.AddSingleton(settings);
            builder.Services.AddSingleton(clientConfig);
            builder.Services.AddSingleton<IRocketMQClientFactory>(serviceProvider =>
                new RocketMQClientFactory(
                    serviceProvider.GetRequiredService<ILogger<RocketMQClientFactory>>(),
                    clientConfig));
            builder.Services.AddSingleton<IHostedService>(serviceProvider =>
                new RocketMQClientHostedService(serviceProvider, serviceKey: null));
        }
        else
        {
            builder.Services.AddKeyedSingleton(serviceKey, settings);
            builder.Services.AddKeyedSingleton(serviceKey, clientConfig);
            builder.Services.AddKeyedSingleton<IRocketMQClientFactory>(serviceKey, (serviceProvider, _) =>
                new RocketMQClientFactory(
                    serviceProvider.GetRequiredService<ILogger<RocketMQClientFactory>>(),
                    clientConfig));
            builder.Services.AddSingleton<IHostedService>(serviceProvider =>
                new RocketMQClientHostedService(serviceProvider, serviceKey));
        }

        if (!settings.DisableHealthChecks)
        {
            builder.Services.AddHealthChecks().AddCheck(
                HealthCheckName(connectionName),
                new RocketMQClientHealthCheck(proxyHost, proxyPort));
        }
    }

    private static ClientConfig CreateClientConfig(
        RocketMQClientSettings settings,
        string proxy,
        string connectionName)
    {
        var builder = new ClientConfig.Builder().SetEndpoints(proxy);

        if (settings.RequestTimeout is { } requestTimeout)
        {
            builder.SetRequestTimeout(requestTimeout);
        }

        // ClientConfig enables TLS by default, so the setting has to be applied even when it is false;
        // otherwise the client would try a TLS handshake against a plaintext Proxy.
        builder.EnableSsl(settings.SslEnabled);

        if (!string.IsNullOrWhiteSpace(settings.Namespace))
        {
            builder.SetNamespace(settings.Namespace);
        }

        var hasAccessKey = !string.IsNullOrWhiteSpace(settings.AccessKey);
        var hasAccessSecret = !string.IsNullOrWhiteSpace(settings.AccessSecret);

        if (hasAccessKey != hasAccessSecret)
        {
            throw new InvalidOperationException(
                $"The RocketMQ settings of '{connectionName}' must set AccessKey and AccessSecret together.");
        }

        if (hasAccessKey)
        {
            builder.SetCredentialsProvider(new StaticSessionCredentialsProvider(settings.AccessKey!, settings.AccessSecret!));
        }

        return builder.Build();
    }

    private static string HealthCheckName(string connectionName) => $"rocketmq-{connectionName}-health";
}
