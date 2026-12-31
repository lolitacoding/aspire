using System.Net.Sockets;
using Aspire.Hosting.ApplicationModel;
using Lolitacoding.Aspire.Hosting.RocketMQ;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Aspire.Hosting;

/// <summary>
/// Provides extension methods for adding RocketMQ resources to an <see cref="IDistributedApplicationBuilder"/>.
/// </summary>
public static class RocketMQBuilderExtensions
{
    // The Proxy fails its startup when the Broker has not registered with the NameServer yet ("create system
    // broadcast topic ... failed on cluster ..."). The official docker-compose template addresses the same race
    // with 'restart: on-failure'; waiting for the Broker here keeps the container alive on the first attempt and
    // works with every container runtime. mqadmin is part of the image and reads the NAMESRV_ADDR we set.
    //
    // The Proxy answers QueryRoute with the address the client used, but it replaces the port with its own gRPC
    // listener port (8081) unless useEndpointPortFromRequest is enabled. A host process reaches the container
    // through a port that the container runtime assigned, so the client would be sent back to 8081, which is only
    // open inside the container. Echoing the port from the request keeps the route on the port the client can
    // actually reach. The Proxy only reads that setting from rmq-proxy.json, so the file shipped in the image is
    // copied and extended; when the copy fails the Proxy still starts with the shipped configuration.
    internal const string ProxyStartCommand =
        "CONF=/tmp/rmq-proxy.json; " +
        "sed 's/^{/{\\n  \"useEndpointPortFromRequest\": true,/' \"$ROCKETMQ_HOME/conf/rmq-proxy.json\" > \"$CONF\" " +
        "&& export JAVA_OPT_EXT=\"$JAVA_OPT_EXT -Dcom.rocketmq.proxy.configPath=$CONF\"; " +
        "until ./mqadmin clusterList -n \"$NAMESRV_ADDR\" 2>/dev/null | grep -q DefaultCluster; do sleep 2; done; " +
        "exec sh mqproxy";

    /// <summary>
    /// Adds a RocketMQ deployment (NameServer and Broker containers) to the application model.
    /// </summary>
    /// <param name="builder">The <see cref="IDistributedApplicationBuilder"/>.</param>
    /// <param name="name">The name of the resource.</param>
    /// <param name="nameServerPort">
    /// An optional host port for the NameServer endpoint. When <see langword="null"/> the port is assigned
    /// dynamically.
    /// </param>
    /// <param name="configureNameServer">An optional callback that customizes the NameServer container resource.</param>
    /// <param name="configureBroker">An optional callback that customizes the Broker container resource.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    /// <remarks>
    /// <para>
    /// The containers use the official <c>apache/rocketmq</c> image and rely on its default configuration: the
    /// Broker joins the <c>DefaultCluster</c> and stores its data in <c>/home/rocketmq/store</c>.
    /// </para>
    /// <para>
    /// Host processes reach RocketMQ through the gRPC Proxy. Call <c>WithProxy</c> to add it; the connection
    /// string only contains a <c>Proxy=</c> segment when the Proxy exists. The Broker's remoting ports are not
    /// published to the host on purpose, because a Broker that is reachable from the host must advertise a host
    /// address in <c>brokerIP1</c>, which containers could then no longer resolve.
    /// </para>
    /// </remarks>
    public static IResourceBuilder<RocketMQResource> AddRocketMQ(
        this IDistributedApplicationBuilder builder,
        [ResourceName] string name,
        int? nameServerPort = null,
        Action<IResourceBuilder<RocketMQNameServerResource>>? configureNameServer = null,
        Action<IResourceBuilder<RocketMQBrokerResource>>? configureBroker = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(name);

        var resource = new RocketMQResource(name);
        var nameServer = new RocketMQNameServerResource($"{name}-nameserver", resource);
        var broker = new RocketMQBrokerResource($"{name}-broker", resource);

        resource.NameServer = nameServer;
        resource.Broker = broker;

        // Query Broker registration through the host-visible NameServer and check the Broker container state;
        // a listening NameServer or Proxy alone does not prove that the Broker is available.
        builder.Services.AddHealthChecks().Add(new HealthCheckRegistration(
            HealthCheckKey(resource),
            serviceProvider => new RocketMQHealthCheck(resource, serviceProvider.GetRequiredService<ResourceNotificationService>()),
            failureStatus: null,
            tags: null));

        var resourceBuilder = builder.AddResource(resource)
            .WithHealthCheck(HealthCheckKey(resource))
            // This resource is not a container, so nothing would ever move it to the Running state and Aspire would
            // never start the health monitor: WaitForResourceHealthyAsync("rocketmq") would wait forever even
            // though the containers are up. Starting in Running makes the health check the single source of truth
            // for readiness; it reports Unhealthy until the Broker is running and registered and the optional
            // Proxy answers HTTP/2.
            .WithInitialState(new CustomResourceSnapshot
            {
                ResourceType = "RocketMQ",
                State = KnownResourceStates.Running,
                Properties = [],
            });

        var nameServerBuilder = builder.AddResource(nameServer)
            .WithImage(RocketMQContainerImageTags.Image, RocketMQContainerImageTags.Tag)
            .WithImageRegistry(RocketMQContainerImageTags.Registry)
            .WithEndpoint(
                name: RocketMQNameServerResource.EndpointName,
                targetPort: RocketMQNameServerResource.Port,
                port: nameServerPort,
                protocol: ProtocolType.Tcp)
            .WithArgs(RocketMQNameServerResource.Role)
            .WithParentRelationship(resource);

        var brokerBuilder = builder.AddResource(broker)
            .WithImage(RocketMQContainerImageTags.Image, RocketMQContainerImageTags.Tag)
            .WithImageRegistry(RocketMQContainerImageTags.Registry)
            .WithEnvironment(RocketMQNameServerResource.AddressEnvironmentVariable, nameServer.ContainerHostAndPort)
            .WithArgs(RocketMQBrokerResource.Role)
            .WithParentRelationship(resource);

        WaitForResource(brokerBuilder, nameServer, WaitType.WaitUntilStarted);

        configureNameServer?.Invoke(nameServerBuilder);
        configureBroker?.Invoke(brokerBuilder);

        return resourceBuilder;
    }

    /// <summary>
    /// Adds the RocketMQ Proxy container, which serves the gRPC protocol used by the official .NET client.
    /// </summary>
    /// <param name="builder">The RocketMQ resource builder.</param>
    /// <param name="port">
    /// An optional host port for the gRPC endpoint. When <see langword="null"/> the port is assigned dynamically.
    /// </param>
    /// <param name="configureContainer">An optional callback that customizes the Proxy container resource.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    /// <exception cref="InvalidOperationException">A Proxy was already added to the resource.</exception>
    public static IResourceBuilder<RocketMQResource> WithProxy(
        this IResourceBuilder<RocketMQResource> builder,
        int? port = null,
        Action<IResourceBuilder<RocketMQProxyResource>>? configureContainer = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var resource = builder.Resource;
        var nameServer = GetNameServer(resource, "WithProxy");

        if (resource.Proxy is not null)
        {
            throw new InvalidOperationException($"The RocketMQ resource '{resource.Name}' already has a proxy.");
        }

        var proxy = new RocketMQProxyResource($"{resource.Name}-proxy", resource);
        resource.Proxy = proxy;

        var proxyBuilder = builder.ApplicationBuilder.AddResource(proxy)
            .WithImage(RocketMQContainerImageTags.Image, resource.ImageTag ?? RocketMQContainerImageTags.Tag)
            .WithImageRegistry(RocketMQContainerImageTags.Registry)
            .WithEndpoint(
                name: RocketMQProxyResource.EndpointName,
                targetPort: RocketMQProxyResource.GrpcPort,
                port: port,
                protocol: ProtocolType.Tcp)
            .WithEnvironment(RocketMQNameServerResource.AddressEnvironmentVariable, nameServer.ContainerHostAndPort)
            .WithArgs("sh", "-c", ProxyStartCommand)
            .WithParentRelationship(resource);

        if (resource.Broker is { } broker)
        {
            WaitForResource(proxyBuilder, broker, WaitType.WaitUntilStarted);
        }

        configureContainer?.Invoke(proxyBuilder);

        return builder;
    }

    /// <summary>
    /// Adds the RocketMQ Dashboard container and points it at the NameServer of this deployment.
    /// </summary>
    /// <param name="builder">The RocketMQ resource builder.</param>
    /// <param name="port">
    /// An optional host port for the dashboard UI. When <see langword="null"/> the port is assigned dynamically.
    /// </param>
    /// <param name="configureContainer">An optional callback that customizes the dashboard container resource.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    /// <exception cref="InvalidOperationException">A dashboard was already added to the resource.</exception>
    public static IResourceBuilder<RocketMQResource> WithDashboard(
        this IResourceBuilder<RocketMQResource> builder,
        int? port = null,
        Action<IResourceBuilder<RocketMQDashboardResource>>? configureContainer = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var resource = builder.Resource;
        var nameServer = GetNameServer(resource, "WithDashboard");

        if (resource.Dashboard is not null)
        {
            throw new InvalidOperationException($"The RocketMQ resource '{resource.Name}' already has a dashboard.");
        }

        var dashboard = new RocketMQDashboardResource($"{resource.Name}-dashboard", resource);
        resource.Dashboard = dashboard;

        var dashboardBuilder = builder.ApplicationBuilder.AddResource(dashboard)
            .WithImage(RocketMQContainerImageTags.DashboardImage, RocketMQContainerImageTags.DashboardTag)
            .WithImageSHA256(RocketMQContainerImageTags.DashboardSHA)
            .WithImageRegistry(RocketMQContainerImageTags.DashboardRegistry)
            .WithHttpEndpoint(
                name: RocketMQDashboardResource.HttpEndpointName,
                targetPort: RocketMQDashboardResource.Port,
                port: port)
            // NAMESRV_ADDR is the value the dashboard documentation references, but the configuration file that
            // ships in the image binds 'rocketmq.config.namesrvAddrs' and overwrites it. Passing the same value as
            // a system property (Spring gives system properties priority over application.yml) makes it stick.
            .WithEnvironment(RocketMQNameServerResource.AddressEnvironmentVariable, nameServer.ContainerHostAndPort)
            .WithEnvironment(
                RocketMQDashboardResource.JavaOptionsEnvironmentVariable,
                $"-Drocketmq.config.namesrvAddrs={nameServer.ContainerHostAndPort}")
            .WithParentRelationship(resource)
            .WithUrlForEndpoint(RocketMQDashboardResource.HttpEndpointName, url => url.DisplayText = "RocketMQ Dashboard");

        WaitForResource(dashboardBuilder, nameServer, WaitType.WaitUntilStarted);

        configureContainer?.Invoke(dashboardBuilder);

        return builder;
    }

    /// <summary>
    /// Adds a named volume for the Broker message store (<c>/home/rocketmq/store</c>).
    /// </summary>
    /// <param name="builder">The RocketMQ resource builder.</param>
    /// <param name="name">
    /// The name of the volume. When <see langword="null"/> the volume is named after the resource.
    /// </param>
    /// <param name="isReadOnly">
    /// Must be <see langword="false"/>: the Broker writes to its store, so a read-only mount cannot be used.
    /// </param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    /// <remarks>
    /// A Docker volume is created owned by <c>root</c>, while the official image runs as the <c>rocketmq</c> user.
    /// The method therefore adds a one-shot <c>&lt;name&gt;-store-init</c> container, which mounts the same volume and
    /// hands it to <c>rocketmq</c>; the Broker waits for it to complete.
    /// </remarks>
    public static IResourceBuilder<RocketMQResource> WithDataVolume(
        this IResourceBuilder<RocketMQResource> builder,
        string? name = null,
        bool isReadOnly = false)
    {
        ArgumentNullException.ThrowIfNull(builder);
        RejectReadOnlyStore(isReadOnly);

        var broker = builder.ApplicationBuilder.CreateResourceBuilder(GetBroker(builder.Resource, "WithDataVolume"));
        var volumeName = name ?? VolumeNameGenerator.Generate(builder, "store");

        broker.WithVolume(volumeName, RocketMQBrokerResource.StoreMountPath, isReadOnly);
        AddStoreInitializer(
            builder,
            broker,
            initializer => initializer.WithVolume(volumeName, RocketMQBrokerResource.StoreMountPath));

        return builder;
    }

    /// <summary>
    /// Adds a bind mount for the Broker message store (<c>/home/rocketmq/store</c>).
    /// </summary>
    /// <param name="builder">The RocketMQ resource builder.</param>
    /// <param name="source">
    /// The source of the bind mount. Must be an absolute path, relative to the AppHost directory or a
    /// <c>.</c>-prefixed path.
    /// </param>
    /// <param name="isReadOnly">
    /// Must be <see langword="false"/>: the Broker writes to its store, so a read-only mount cannot be used.
    /// </param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    /// <remarks>
    /// The official image runs as the <c>rocketmq</c> user, so the host directory must be writable by that user.
    /// The method therefore adds a one-shot <c>&lt;name&gt;-store-init</c> container, which hands the directory to
    /// <c>rocketmq</c>; the Broker waits for it to complete. On Linux that changes the owner of the host directory.
    /// </remarks>
    public static IResourceBuilder<RocketMQResource> WithDataBindMount(
        this IResourceBuilder<RocketMQResource> builder,
        string source,
        bool isReadOnly = false)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(source);
        RejectReadOnlyStore(isReadOnly);

        var broker = builder.ApplicationBuilder.CreateResourceBuilder(GetBroker(builder.Resource, "WithDataBindMount"));

        broker.WithBindMount(source, RocketMQBrokerResource.StoreMountPath, isReadOnly);
        AddStoreInitializer(
            builder,
            broker,
            initializer => initializer.WithBindMount(source, RocketMQBrokerResource.StoreMountPath));

        return builder;
    }

    /// <summary>
    /// Changes the tag of the RocketMQ image used by the NameServer, the Broker and the Proxy containers.
    /// </summary>
    /// <param name="builder">The RocketMQ resource builder.</param>
    /// <param name="tag">The image tag.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    /// <remarks>
    /// The dashboard uses a different image; customize it through the <c>configureContainer</c> callback of
    /// <see cref="WithDashboard(IResourceBuilder{RocketMQResource}, int?, Action{IResourceBuilder{RocketMQDashboardResource}}?)"/>.
    /// </remarks>
    public static IResourceBuilder<RocketMQResource> WithImageTag(
        this IResourceBuilder<RocketMQResource> builder,
        string tag)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(tag);

        var resource = builder.Resource;
        resource.ImageTag = tag;

        // The tag is remembered on the resource so that a Proxy added afterwards uses it as well.
        ApplyImageTag(builder.ApplicationBuilder, resource.NameServer, tag);
        ApplyImageTag(builder.ApplicationBuilder, resource.Broker, tag);
        ApplyImageTag(builder.ApplicationBuilder, resource.Proxy, tag);
        ApplyImageTag(builder.ApplicationBuilder, resource.StoreInitializer, tag);

        return builder;
    }

    private static string HealthCheckKey(RocketMQResource resource) => $"{resource.Name}-health";

    /// <summary>
    /// The Broker writes to its store, so a read-only mount would only fail later, inside the container.
    /// </summary>
    private static void RejectReadOnlyStore(bool isReadOnly)
    {
        if (isReadOnly)
        {
            throw new ArgumentException(
                "The RocketMQ Broker store must be writable, so a read-only mount cannot be used.",
                nameof(isReadOnly));
        }
    }

    private static void ApplyImageTag<T>(
        IDistributedApplicationBuilder applicationBuilder,
        T? container,
        string tag)
        where T : ContainerResource
    {
        if (container is not null)
        {
            applicationBuilder.CreateResourceBuilder(container).WithImageTag(tag);
        }
    }

    /// <summary>
    /// Makes <paramref name="builder"/> wait for <paramref name="dependency"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="ResourceBuilderExtensions.WaitFor{T}(IResourceBuilder{T}, IResourceBuilder{IResource})"/> cannot
    /// be used between the containers of one RocketMQ deployment: it redirects a wait on a child resource to that
    /// child's parent, and every container (NameServer, Broker, Proxy and Dashboard) is a child of the same logical
    /// RocketMQ resource, so the redirection would make a resource wait for its own parent. The annotations below
    /// are exactly the ones <c>WaitFor</c> adds for a dependency that has no child redirection.
    /// </para>
    /// <para>
    /// The containers wait for each other to <em>start</em>, not to become healthy. Health checks are inherited from
    /// the parent (<see cref="RocketMQResource"/> has the only registered one, probing the NameServer and the Proxy),
    /// so a child can only become healthy once the whole deployment is ready. Waiting for the NameServer to be
    /// healthy would therefore require the Proxy, which waits for the Broker, which waits for the NameServer, and the
    /// deployment would never start. The order the containers need is provided by the start wait plus the Proxy's
    /// own "wait for the Broker to register" script.
    /// </para>
    /// </remarks>
    private static void WaitForResource<T>(
        IResourceBuilder<T> builder,
        IResource dependency,
        WaitType waitType)
        where T : IResourceWithWaitSupport
    {
        // Aspire keeps its set of relationship types internal, so the value of its "WaitFor" type is repeated here.
        builder.WithRelationship(dependency, "WaitFor");
        builder.WithAnnotation(new WaitAnnotation(dependency, waitType));
    }

    /// <summary>
    /// Adds the one-shot container that makes the Broker store writable for the <c>rocketmq</c> user.
    /// </summary>
    private static void AddStoreInitializer(
        IResourceBuilder<RocketMQResource> builder,
        IResourceBuilder<RocketMQBrokerResource> broker,
        Action<IResourceBuilder<ContainerResource>> configureMount)
    {
        var resource = builder.Resource;

        if (resource.StoreInitializer is not null)
        {
            throw new InvalidOperationException(
                $"The RocketMQ resource '{resource.Name}' already has a Broker store mount.");
        }

        var initializer = builder.ApplicationBuilder
            .AddContainer($"{resource.Name}-store-init", RocketMQContainerImageTags.Image)
            .WithArgs(
                "sh",
                "-c",
                $"chown -R {RocketMQBrokerResource.UserName}:{RocketMQBrokerResource.UserName} " +
                RocketMQBrokerResource.StoreMountPath)
            .WithImageRegistry(RocketMQContainerImageTags.Registry)
            .WithImageTag(resource.ImageTag ?? RocketMQContainerImageTags.Tag)
            // The volume (or a host directory created by another user) belongs to root. The initializer runs as
            // root only long enough to hand the store to the user the Broker runs as, then exits.
            .WithContainerRuntimeArgs("--user", "0")
            .WithParentRelationship(resource);

        configureMount(initializer);

        resource.StoreInitializer = initializer.Resource;

        WaitForResource(broker, initializer.Resource, WaitType.WaitForCompletion);
    }

    private static RocketMQNameServerResource GetNameServer(RocketMQResource resource, string caller)
    {
        return resource.NameServer
            ?? throw new InvalidOperationException(
                $"The RocketMQ resource '{resource.Name}' has no NameServer. Create it with AddRocketMQ before calling {caller}.");
    }

    private static RocketMQBrokerResource GetBroker(RocketMQResource resource, string caller)
    {
        return resource.Broker
            ?? throw new InvalidOperationException(
                $"The RocketMQ resource '{resource.Name}' has no Broker. Create it with AddRocketMQ before calling {caller}.");
    }
}
