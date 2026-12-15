using Aspire.Hosting.ApplicationModel;

namespace Lolitacoding.Aspire.Hosting.RocketMQ;

/// <summary>
/// Represents the RocketMQ Broker container.
/// </summary>
/// <remarks>
/// The Broker registers itself with the NameServer using the address it detects inside the container network.
/// Its remoting ports (10909/10911/10912) are deliberately not published to the host: host processes reach
/// RocketMQ through the Proxy instead. See <c>docs/rocketmq.md</c>.
/// </remarks>
public sealed class RocketMQBrokerResource : ContainerResource, IResourceWithParent<RocketMQResource>
{
    /// <summary>
    /// The container port of the Broker's main remoting listener.
    /// </summary>
    public const int Port = 10911;

    /// <summary>
    /// The container port of the Broker's fast (VIP) channel listener.
    /// </summary>
    public const int FastPort = 10909;

    /// <summary>
    /// The container port of the Broker's high-availability listener.
    /// </summary>
    public const int HaPort = 10912;

    /// <summary>
    /// The absolute path of the message store directory inside the container.
    /// </summary>
    public const string StoreMountPath = "/home/rocketmq/store";

    /// <summary>
    /// The value of the container argument that makes the official image start the Broker.
    /// </summary>
    internal const string Role = "broker";

    /// <summary>
    /// The non-root user the official image runs as, and the owner of the message store directory.
    /// </summary>
    internal const string UserName = "rocketmq";

    /// <summary>
    /// Initializes a new instance of the <see cref="RocketMQBrokerResource"/> class.
    /// </summary>
    /// <param name="name">The name of the resource.</param>
    /// <param name="parent">The logical RocketMQ resource this Broker belongs to.</param>
    public RocketMQBrokerResource(string name, RocketMQResource parent)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(parent);

        Parent = parent;
    }

    /// <summary>
    /// Gets the logical RocketMQ resource this Broker belongs to.
    /// </summary>
    public RocketMQResource Parent { get; }
}
