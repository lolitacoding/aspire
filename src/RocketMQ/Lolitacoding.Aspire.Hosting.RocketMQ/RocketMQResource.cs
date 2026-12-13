using Aspire.Hosting.ApplicationModel;

namespace Lolitacoding.Aspire.Hosting.RocketMQ;

/// <summary>
/// Represents a logical RocketMQ deployment that aggregates the NameServer, the Broker and, optionally,
/// a gRPC Proxy and the RocketMQ Dashboard.
/// </summary>
/// <remarks>
/// The connection string (<see cref="ConnectionStringExpression"/>) is exposed by this resource so that a
/// single <c>WithReference(rocketmq)</c> call hands the full connection information to a referencing service.
/// See <c>docs/rocketmq.md</c> for the verified container details.
/// </remarks>
public sealed class RocketMQResource : Resource, IResourceWithConnectionString
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RocketMQResource"/> class.
    /// </summary>
    /// <param name="name">The name of the resource.</param>
    public RocketMQResource(string name)
        : base(name)
    {
    }

    /// <summary>
    /// Gets the NameServer resource of this deployment.
    /// </summary>
    public RocketMQNameServerResource? NameServer { get; internal set; }

    /// <summary>
    /// Gets the Broker resource of this deployment.
    /// </summary>
    public RocketMQBrokerResource? Broker { get; internal set; }

    /// <summary>
    /// Gets the gRPC Proxy resource of this deployment, or <see langword="null"/> when <c>WithProxy</c> was not
    /// called.
    /// </summary>
    public RocketMQProxyResource? Proxy { get; internal set; }

    /// <summary>
    /// Gets the RocketMQ Dashboard resource of this deployment, or <see langword="null"/> when <c>WithDashboard</c>
    /// was not called.
    /// </summary>
    public RocketMQDashboardResource? Dashboard { get; internal set; }

    /// <summary>
    /// Gets or sets the image tag that <c>WithImageTag</c> requested for the RocketMQ containers. It is stored on
    /// the resource so that containers added later (for example the Proxy) use the same tag.
    /// </summary>
    internal string? ImageTag { get; set; }

    /// <summary>
    /// Gets or sets the one-shot container that prepares the Broker store mount, when <c>WithDataVolume</c> or
    /// <c>WithDataBindMount</c> was used.
    /// </summary>
    internal ContainerResource? StoreInitializer { get; set; }

    /// <summary>
    /// Gets the connection string expression of the resource.
    /// </summary>
    /// <remarks>
    /// <c>NameServer=host:port</c>, extended with <c>;Proxy=host:port</c> when the Proxy is enabled.
    /// </remarks>
    public ReferenceExpression ConnectionStringExpression
    {
        get
        {
            var builder = new ReferenceExpressionBuilder();

            if (NameServer is not null)
            {
                builder.Append($"NameServer={NameServer.NameServerEndpoint.Property(EndpointProperty.HostAndPort)}");
            }

            if (Proxy is not null)
            {
                // The Proxy is the only endpoint a host process can use to send and consume messages: the
                // official .NET client speaks the gRPC protocol and only knows how to talk to a Proxy.
                builder.Append($";Proxy={Proxy.ProxyEndpoint.Property(EndpointProperty.HostAndPort)}");
            }

            return builder.IsEmpty ? ReferenceExpression.Empty : builder.Build();
        }
    }
}
