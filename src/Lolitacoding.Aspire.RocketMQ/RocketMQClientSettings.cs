namespace Lolitacoding.Aspire.RocketMQ;

/// <summary>
/// Provides the settings that the RocketMQ client integration binds from configuration.
/// </summary>
/// <remarks>
/// Values are read from the <see cref="SectionName"/> configuration section and can be overridden with the
/// <c>configureSettings</c> callback of <c>AddRocketMQClient</c>.
/// </remarks>
public sealed class RocketMQClientSettings
{
    /// <summary>
    /// The name of the configuration section that the settings are bound from.
    /// </summary>
    public const string SectionName = "Aspire:RocketMQ:Client";

    /// <summary>
    /// Gets or sets the connection string of the deployment, in the
    /// <c>NameServer=host:port[;Proxy=host:port]</c> format.
    /// </summary>
    /// <remarks>
    /// The connection string that the AppHost injects (<c>ConnectionStrings:&lt;name&gt;</c>) takes precedence over
    /// this value. The <c>Proxy</c> segment is required: the official RocketMQ .NET client speaks gRPC and only
    /// connects to the RocketMQ Proxy.
    /// </remarks>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// Gets or sets the namespace of the client. RocketMQ namespaces are an optional way to isolate topics and
    /// consumer groups.
    /// </summary>
    public string? Namespace { get; set; }

    /// <summary>
    /// Gets or sets the timeout of a request that the client sends to the Proxy.
    /// </summary>
    public TimeSpan? RequestTimeout { get; set; }

    /// <summary>
    /// Gets or sets a value that indicates whether the client connects to the Proxy over TLS.
    /// </summary>
    public bool SslEnabled { get; set; }

    /// <summary>
    /// Gets or sets the access key that the client uses to authenticate against an ACL-enabled Proxy.
    /// </summary>
    /// <remarks>
    /// Must be set together with <see cref="AccessSecret"/>. See <c>docs/rocketmq.md</c>.
    /// </remarks>
    public string? AccessKey { get; set; }

    /// <summary>
    /// Gets or sets the access secret that the client uses to authenticate against an ACL-enabled Proxy.
    /// </summary>
    public string? AccessSecret { get; set; }

    /// <summary>
    /// Gets or sets a value that indicates whether the health check of the client integration is disabled.
    /// </summary>
    public bool DisableHealthChecks { get; set; }
}
