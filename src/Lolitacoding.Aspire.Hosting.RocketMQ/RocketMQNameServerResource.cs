using Aspire.Hosting.ApplicationModel;

namespace Lolitacoding.Aspire.Hosting.RocketMQ;

/// <summary>
/// Represents the RocketMQ NameServer container.
/// </summary>
public sealed class RocketMQNameServerResource : ContainerResource, IResourceWithParent<RocketMQResource>
{
    /// <summary>
    /// The name of the endpoint that serves the NameServer remoting protocol (container port 9876).
    /// </summary>
    public const string EndpointName = "nameserver";

    /// <summary>
    /// The container port of the NameServer remoting protocol.
    /// </summary>
    public const int Port = 9876;

    /// <summary>
    /// The name of the environment variable that tells the RocketMQ Broker and Proxy containers where the
    /// NameServer is.
    /// </summary>
    public const string AddressEnvironmentVariable = "NAMESRV_ADDR";

    /// <summary>
    /// The value of the container argument that makes the official image start the NameServer.
    /// </summary>
    internal const string Role = "nameserver";

    /// <summary>
    /// Initializes a new instance of the <see cref="RocketMQNameServerResource"/> class.
    /// </summary>
    /// <param name="name">The name of the resource.</param>
    /// <param name="parent">The logical RocketMQ resource this NameServer belongs to.</param>
    public RocketMQNameServerResource(string name, RocketMQResource parent)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(parent);

        Parent = parent;
    }

    /// <summary>
    /// Gets the logical RocketMQ resource this NameServer belongs to.
    /// </summary>
    public RocketMQResource Parent { get; }

    /// <summary>
    /// Gets the endpoint that serves the NameServer remoting protocol (container port 9876).
    /// </summary>
    public EndpointReference NameServerEndpoint => new(this, EndpointName);

    /// <summary>
    /// Gets the <c>host:port</c> address that other containers use to reach this NameServer. Containers address
    /// each other by resource name, which is the Aspire convention for container-to-container communication.
    /// </summary>
    internal string ContainerHostAndPort => $"{Name}:{Port}";
}
