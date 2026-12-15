using Aspire.Hosting.ApplicationModel;

namespace Lolitacoding.Aspire.Hosting.RocketMQ;

/// <summary>
/// Represents the RocketMQ Proxy container, which exposes the gRPC protocol used by modern clients.
/// </summary>
/// <remarks>
/// The Proxy is the only entry point the host can use for sending and consuming messages: the official .NET
/// client (<c>RocketMQ.Client</c>) speaks gRPC and connects to port <see cref="GrpcPort"/>. The Proxy's
/// remoting listener (container port 8080) is not published because only legacy remoting clients use it.
/// </remarks>
public sealed class RocketMQProxyResource : ContainerResource, IResourceWithParent<RocketMQResource>
{
    /// <summary>
    /// The name of the endpoint that serves the gRPC protocol (container port 8081).
    /// </summary>
    public const string EndpointName = "proxy";

    /// <summary>
    /// The container port of the gRPC service.
    /// </summary>
    public const int GrpcPort = 8081;

    /// <summary>
    /// The container port of the remoting (HTTP) service.
    /// </summary>
    public const int RemotingPort = 8080;

    /// <summary>
    /// Initializes a new instance of the <see cref="RocketMQProxyResource"/> class.
    /// </summary>
    /// <param name="name">The name of the resource.</param>
    /// <param name="parent">The logical RocketMQ resource this Proxy belongs to.</param>
    public RocketMQProxyResource(string name, RocketMQResource parent)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(parent);

        Parent = parent;
    }

    /// <summary>
    /// Gets the logical RocketMQ resource this Proxy belongs to.
    /// </summary>
    public RocketMQResource Parent { get; }

    /// <summary>
    /// Gets the endpoint that serves the gRPC protocol (container port 8081).
    /// </summary>
    public EndpointReference ProxyEndpoint => new(this, EndpointName);
}
