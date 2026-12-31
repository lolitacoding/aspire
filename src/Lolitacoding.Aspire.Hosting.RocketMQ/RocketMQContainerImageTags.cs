namespace Lolitacoding.Aspire.Hosting.RocketMQ;

/// <summary>
/// Container image names and tags used by the RocketMQ hosting integration.
/// </summary>
/// <remarks>
/// The values are verified against the official Apache RocketMQ image build pipeline
/// (<c>apache/rocketmq-docker</c>). See <c>docs/rocketmq.md</c>.
/// </remarks>
public static class RocketMQContainerImageTags
{
    /// <summary>
    /// The container registry that hosts the official RocketMQ server image.
    /// </summary>
    public const string Registry = "docker.io";

    /// <summary>
    /// The official RocketMQ server image, which contains the NameServer, Broker and Proxy binaries.
    /// </summary>
    public const string Image = "apache/rocketmq";

    /// <summary>
    /// The tag of <see cref="Image"/>. Fixed to the newest release that actually has a Docker tag: the 5.5.1
    /// release exists on GitHub, but the registry only serves 5.5.0 (verified 2026-10-17). Override with
    /// <c>WithImageTag</c> when a newer tag is published.
    /// </summary>
    public const string Tag = "5.5.0";

    /// <summary>
    /// The container registry that hosts the official RocketMQ Dashboard image.
    /// </summary>
    public const string DashboardRegistry = "docker.io";

    /// <summary>
    /// The official RocketMQ Dashboard image.
    /// </summary>
    public const string DashboardImage = "apacherocketmq/rocketmq-dashboard";

    /// <summary>
    /// The tag of <see cref="DashboardImage"/>. The image is pinned by <see cref="DashboardSHA"/>
    /// so changes to this tag do not silently change the deployed Dashboard.
    /// </summary>
    public const string DashboardTag = "latest";

    /// <summary>
    /// The verified multi-platform image digest of <see cref="DashboardImage"/>. Update it only after
    /// the container integration tests pass against the replacement image.
    /// </summary>
    public const string DashboardSHA = "ce78506bd6fe01095bf1b37c954625e363ba5afae5d1539b77f395785d445e33";
}
