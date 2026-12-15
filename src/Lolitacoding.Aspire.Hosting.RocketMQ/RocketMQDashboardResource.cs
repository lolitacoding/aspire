using Aspire.Hosting.ApplicationModel;

namespace Lolitacoding.Aspire.Hosting.RocketMQ;

/// <summary>
/// Represents the RocketMQ Dashboard container.
/// </summary>
public sealed class RocketMQDashboardResource : ContainerResource, IResourceWithParent<RocketMQResource>
{
    /// <summary>
    /// The name of the HTTP endpoint that serves the dashboard (container port 8082).
    /// </summary>
    public const string HttpEndpointName = "http";

    /// <summary>
    /// The container port of the dashboard web UI.
    /// </summary>
    public const int Port = 8082;

    /// <summary>
    /// The name of the environment variable that carries the Java options of the dashboard image.
    /// </summary>
    public const string JavaOptionsEnvironmentVariable = "JAVA_OPTS";

    /// <summary>
    /// Initializes a new instance of the <see cref="RocketMQDashboardResource"/> class.
    /// </summary>
    /// <param name="name">The name of the resource.</param>
    /// <param name="parent">The logical RocketMQ resource this dashboard belongs to.</param>
    public RocketMQDashboardResource(string name, RocketMQResource parent)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(parent);

        Parent = parent;
    }

    /// <summary>
    /// Gets the logical RocketMQ resource this dashboard belongs to.
    /// </summary>
    public RocketMQResource Parent { get; }
}
