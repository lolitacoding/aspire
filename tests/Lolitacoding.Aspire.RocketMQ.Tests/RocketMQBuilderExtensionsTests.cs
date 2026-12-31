using System.Net.Sockets;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;
using static Lolitacoding.Aspire.RocketMQ.Tests.RocketMQTestHelpers;

namespace Lolitacoding.Aspire.RocketMQ.Tests;

/// <summary>
/// Unit tests for the RocketMQ hosting integration. These tests never start a container, so they run without
/// Docker. They assert the resource model, annotations, environment variables, connection string and the health
/// check.
/// </summary>
public class RocketMQBuilderExtensionsTests
{
    [Fact]
    public async Task AddRocketMQRegistersTheNameServerAndTheBroker()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq");

        var resource = GetRocketMQResource(builder);
        var nameServer = Assert.IsType<RocketMQNameServerResource>(resource.NameServer);
        var broker = Assert.IsType<RocketMQBrokerResource>(resource.Broker);

        Assert.Equal("rocketmq-nameserver", nameServer.Name);
        Assert.Equal("rocketmq-broker", broker.Name);
        Assert.Same(resource, nameServer.Parent);
        Assert.Same(resource, broker.Parent);
        Assert.Null(resource.Proxy);
        Assert.Null(resource.Dashboard);

        AssertImage(nameServer, RocketMQContainerImageTags.Image, RocketMQContainerImageTags.Tag);
        AssertImage(broker, RocketMQContainerImageTags.Image, RocketMQContainerImageTags.Tag);

        var endpoint = Assert.Single(nameServer.Annotations.OfType<EndpointAnnotation>());
        Assert.Equal(RocketMQNameServerResource.EndpointName, endpoint.Name);
        Assert.Equal(RocketMQNameServerResource.Port, endpoint.TargetPort);
        Assert.Equal(ProtocolType.Tcp, endpoint.Protocol);
        Assert.Null(endpoint.Port);

        // The Broker registers itself inside the container network, so its remoting ports stay unpublished.
        Assert.Empty(broker.Annotations.OfType<EndpointAnnotation>());

        Assert.Equal(new object[] { "nameserver" }, await GetCommandLineArgsAsync(nameServer));
        Assert.Equal(new object[] { "broker" }, await GetCommandLineArgsAsync(broker));

        var brokerEnvironment = await GetEnvironmentVariablesAsync(broker);
        Assert.Equal(
            "rocketmq-nameserver:9876",
            brokerEnvironment[RocketMQNameServerResource.AddressEnvironmentVariable]);

        // The Broker may only start once the NameServer container runs. It cannot wait for the NameServer to be
        // healthy: health checks are inherited from the parent RocketMQ resource, which also probes the Proxy, and
        // the Proxy waits for the Broker.
        var brokerWait = Assert.Single(
            broker.Annotations.OfType<WaitAnnotation>(),
            wait => wait.Resource == nameServer);
        Assert.Equal(WaitType.WaitUntilStarted, brokerWait.WaitType);

        // The logical resource carries the connection string, so a single WithReference is enough.
        var healthCheck = Assert.Single(resource.Annotations.OfType<HealthCheckAnnotation>());
        Assert.Equal("rocketmq-health", healthCheck.Key);

        // A plain Resource never becomes Running on its own. The initial snapshot makes Aspire start the health
        // monitor, which is what WaitFor(rocketmq) waits for.
        var snapshot = Assert.Single(resource.Annotations.OfType<ResourceSnapshotAnnotation>()).InitialSnapshot;
        Assert.Equal(KnownResourceStates.Running, snapshot.State?.Text);
        Assert.Equal("RocketMQ", snapshot.ResourceType);
    }

    [Fact]
    public void AddRocketMQUsesTheRequestedNameServerHostPort()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq", nameServerPort: 19876);

        var endpoint = Assert.Single(GetRocketMQResource(builder).NameServer!.Annotations.OfType<EndpointAnnotation>());
        Assert.Equal(19876, endpoint.Port);
    }

    [Fact]
    public async Task AddRocketMQLetsTheCallbacksCustomizeTheNameServerAndTheBroker()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ(
            "rocketmq",
            configureNameServer: nameServer => nameServer.WithEnvironment("HEAP_OPTS", "-Xms256m -Xmx256m"),
            configureBroker: broker => broker.WithEnvironment("HEAP_OPTS", "-Xms512m -Xmx512m"));

        var resource = GetRocketMQResource(builder);

        Assert.Equal(
            "-Xms256m -Xmx256m",
            (await GetEnvironmentVariablesAsync(resource.NameServer!))["HEAP_OPTS"]);
        Assert.Equal(
            "-Xms512m -Xmx512m",
            (await GetEnvironmentVariablesAsync(resource.Broker!))["HEAP_OPTS"]);
    }

    [Fact]
    public void AddRocketMQRejectsAnEmptyName()
    {
        var builder = CreateBuilder();

        Assert.Throws<ArgumentException>(() => builder.AddRocketMQ(string.Empty));
    }

    [Fact]
    public async Task ConnectionStringContainsTheHostVisibleNameServerAddress()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq");
        var resource = GetRocketMQResource(builder);
        AllocateEndpoints(resource);

        var connectionString = await resource.ConnectionStringExpression.GetValueAsync(CancellationToken.None);

        Assert.Equal("NameServer=localhost:9876", connectionString);
    }

    [Fact]
    public async Task WithProxyAddsTheGrpcProxyAndExtendsTheConnectionString()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq").WithProxy();

        var resource = GetRocketMQResource(builder);
        var proxy = Assert.IsType<RocketMQProxyResource>(resource.Proxy);

        Assert.Equal("rocketmq-proxy", proxy.Name);
        Assert.Same(resource, proxy.Parent);
        AssertImage(proxy, RocketMQContainerImageTags.Image, RocketMQContainerImageTags.Tag);

        var endpoint = Assert.Single(proxy.Annotations.OfType<EndpointAnnotation>());
        Assert.Equal(RocketMQProxyResource.EndpointName, endpoint.Name);
        Assert.Equal(RocketMQProxyResource.GrpcPort, endpoint.TargetPort);
        Assert.Equal(ProtocolType.Tcp, endpoint.Protocol);

        // The official image only knows the nameserver/broker keywords, so the Proxy is started by a script. That
        // script first waits for the Broker to register with the NameServer: a Proxy that is started too early
        // fails with "create system broadcast topic DefaultHeartBeatSyncerTopic failed on cluster DefaultCluster".
        Assert.Equal(
            new object[] { "sh", "-c", RocketMQBuilderExtensions.ProxyStartCommand },
            await GetCommandLineArgsAsync(proxy));
        Assert.Contains("mqadmin clusterList", RocketMQBuilderExtensions.ProxyStartCommand, StringComparison.Ordinal);
        Assert.Contains("exec sh mqproxy", RocketMQBuilderExtensions.ProxyStartCommand, StringComparison.Ordinal);

        // The Proxy wins the address a client uses for its session; without this flag it would point the client
        // at its container port (8081) instead of the port the client used to reach the container.
        Assert.Contains(
            "\"useEndpointPortFromRequest\": true",
            RocketMQBuilderExtensions.ProxyStartCommand,
            StringComparison.Ordinal);
        Assert.Contains("rmq-proxy.json", RocketMQBuilderExtensions.ProxyStartCommand, StringComparison.Ordinal);
        Assert.Contains(
            "-Dcom.rocketmq.proxy.configPath=",
            RocketMQBuilderExtensions.ProxyStartCommand,
            StringComparison.Ordinal);

        var environment = await GetEnvironmentVariablesAsync(proxy);
        Assert.Equal(
            "rocketmq-nameserver:9876",
            environment[RocketMQNameServerResource.AddressEnvironmentVariable]);

        // The Proxy only waits for the Broker container to start; the startup script polls the NameServer until the
        // Broker registered, because the Broker becomes Running before it has joined the cluster.
        var proxyWait = Assert.Single(
            proxy.Annotations.OfType<WaitAnnotation>(),
            wait => wait.Resource == resource.Broker);
        Assert.Equal(WaitType.WaitUntilStarted, proxyWait.WaitType);

        AllocateEndpoints(resource, proxyPort: 18081);
        var connectionString = await resource.ConnectionStringExpression.GetValueAsync(CancellationToken.None);

        Assert.Equal("NameServer=localhost:9876;Proxy=localhost:18081", connectionString);
    }

    [Fact]
    public void WithProxyUsesTheRequestedHostPortAndTheConfiguredImageTag()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq")
               .WithImageTag("5.4.0")
               .WithProxy(port: 18081);

        var proxy = GetRocketMQResource(builder).Proxy!;
        var endpoint = Assert.Single(proxy.Annotations.OfType<EndpointAnnotation>());

        Assert.Equal(18081, endpoint.Port);
        AssertImage(proxy, RocketMQContainerImageTags.Image, "5.4.0");
    }

    [Fact]
    public void WithProxyThrowsWhenTheResourceWasNotCreatedByAddRocketMQ()
    {
        var builder = CreateBuilder();
        var resourceBuilder = builder.AddResource(new RocketMQResource("rocketmq"));

        var exception = Assert.Throws<InvalidOperationException>(() => resourceBuilder.WithProxy());

        Assert.Contains("AddRocketMQ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithProxyThrowsWhenItIsCalledTwice()
    {
        var builder = CreateBuilder();
        var rocketmq = builder.AddRocketMQ("rocketmq").WithProxy();

        Assert.Throws<InvalidOperationException>(() => rocketmq.WithProxy());
    }

    [Fact]
    public async Task WithDashboardAddsADashboardThatPointsAtThisDeploymentsNameServer()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq").WithDashboard(port: 18082);

        var resource = GetRocketMQResource(builder);
        var dashboard = Assert.IsType<RocketMQDashboardResource>(resource.Dashboard);

        Assert.Equal("rocketmq-dashboard", dashboard.Name);
        Assert.Same(resource, dashboard.Parent);
        AssertImage(dashboard, RocketMQContainerImageTags.DashboardImage, tag: null);
        Assert.Equal(RocketMQContainerImageTags.DashboardSHA,
            Assert.Single(dashboard.Annotations.OfType<ContainerImageAnnotation>()).SHA256);
        Assert.True(dashboard.TryGetContainerImageName(out var imageName));
        Assert.Equal($"docker.io/apacherocketmq/rocketmq-dashboard@sha256:{RocketMQContainerImageTags.DashboardSHA}", imageName);

        var endpoint = Assert.Single(dashboard.Annotations.OfType<EndpointAnnotation>());
        Assert.Equal(RocketMQDashboardResource.HttpEndpointName, endpoint.Name);
        Assert.Equal(RocketMQDashboardResource.Port, endpoint.TargetPort);
        Assert.Equal(18082, endpoint.Port);
        Assert.Equal("http", endpoint.UriScheme);

        var environment = await GetEnvironmentVariablesAsync(dashboard);
        Assert.Equal(
            "rocketmq-nameserver:9876",
            environment[RocketMQNameServerResource.AddressEnvironmentVariable]);

        // The application.yml inside the image binds rocketmq.config.namesrvAddrs and overrides NAMESRV_ADDR,
        // so the address is passed as a system property as well.
        var javaOptions = environment[RocketMQDashboardResource.JavaOptionsEnvironmentVariable];

        // An interpolated string is stored as a reference expression, so it is resolved like the orchestrator does.
        var javaOptionsValue = javaOptions is ReferenceExpression expression
            ? await expression.GetValueAsync(CancellationToken.None)
            : javaOptions;

        Assert.Equal(
            "-Drocketmq.config.namesrvAddrs=rocketmq-nameserver:9876",
            javaOptionsValue);

        // The URLs of the endpoints are created by the orchestrator before this callback runs; the callback only
        // customizes them, so the test provides the URL the orchestrator would have created.
        AllocateEndpoints(resource);
        var urls = new List<ResourceUrlAnnotation>
        {
            new()
            {
                Endpoint = new EndpointReference(dashboard, endpoint),
                Url = "http://localhost:18082",
            },
        };

        var urlContext = new ResourceUrlsCallbackContext(
            new DistributedApplicationExecutionContext(DistributedApplicationOperation.Run),
            dashboard,
            urls,
            CancellationToken.None);

        foreach (var annotation in dashboard.Annotations.OfType<ResourceUrlsCallbackAnnotation>())
        {
            await annotation.Callback(urlContext);
        }

        var url = Assert.Single(urls);
        Assert.Equal("RocketMQ Dashboard", url.DisplayText);
        Assert.Equal("http://localhost:18082", url.Url);

        var dashboardWait = Assert.Single(
            dashboard.Annotations.OfType<WaitAnnotation>(),
            wait => wait.Resource == resource.NameServer);
        Assert.Equal(WaitType.WaitUntilStarted, dashboardWait.WaitType);
    }

    [Fact]
    public void WithDashboardThrowsWhenItIsCalledTwice()
    {
        var builder = CreateBuilder();
        var rocketmq = builder.AddRocketMQ("rocketmq").WithDashboard();

        Assert.Throws<InvalidOperationException>(() => rocketmq.WithDashboard());
    }

    [Fact]
    public async Task WithDataVolumeMountsTheBrokerStoreInANamedVolume()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq").WithDataVolume();

        var resource = GetRocketMQResource(builder);
        var mount = Assert.Single(resource.Broker!.Annotations.OfType<ContainerMountAnnotation>());
        Assert.Equal(RocketMQBrokerResource.StoreMountPath, mount.Target);
        Assert.Equal(ContainerMountType.Volume, mount.Type);
        Assert.False(mount.IsReadOnly);
        Assert.Contains("rocketmq", mount.Source, StringComparison.Ordinal);

        // Docker creates the volume as root but the image runs as rocketmq, so a one-shot container has to hand
        // the store to that user before the Broker starts.
        var initializer = Assert.IsType<ContainerResource>(resource.StoreInitializer);
        Assert.Equal("rocketmq-store-init", initializer.Name);
        Assert.Contains(
            initializer.Annotations.OfType<ResourceRelationshipAnnotation>(),
            relationship => ReferenceEquals(relationship.Resource, resource));
        Assert.Equal(
            new object[] { "sh", "-c", $"chown -R rocketmq:rocketmq {RocketMQBrokerResource.StoreMountPath}" },
            await GetCommandLineArgsAsync(initializer));
        Assert.NotEmpty(initializer.Annotations.OfType<ContainerRuntimeArgsCallbackAnnotation>());

        var initializerMount = Assert.Single(initializer.Annotations.OfType<ContainerMountAnnotation>());
        Assert.Equal(mount.Source, initializerMount.Source);
        Assert.Equal(mount.Target, initializerMount.Target);

        Assert.Contains(
            resource.Broker.Annotations.OfType<WaitAnnotation>(),
            wait => ReferenceEquals(wait.Resource, initializer) && wait.WaitType == WaitType.WaitForCompletion);
    }

    [Fact]
    public void WithDataVolumeUsesTheRequestedVolumeName()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq").WithDataVolume("rocketmq-store");

        var resource = GetRocketMQResource(builder);
        var mount = Assert.Single(resource.Broker!.Annotations.OfType<ContainerMountAnnotation>());
        Assert.Equal("rocketmq-store", mount.Source);
        Assert.Equal(
            "rocketmq-store",
            Assert.Single(resource.StoreInitializer!.Annotations.OfType<ContainerMountAnnotation>()).Source);
    }

    [Fact]
    public void WithDataBindMountMountsTheBrokerStoreFromTheHost()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq").WithDataBindMount("rocketmq-data");

        var resource = GetRocketMQResource(builder);
        var mount = Assert.Single(resource.Broker!.Annotations.OfType<ContainerMountAnnotation>());
        Assert.Equal(RocketMQBrokerResource.StoreMountPath, mount.Target);
        Assert.Equal(ContainerMountType.BindMount, mount.Type);
        Assert.True(
            Path.IsPathRooted(mount.Source),
            $"The bind mount source '{mount.Source}' must be resolved to a path on the host.");
        Assert.EndsWith("rocketmq-data", mount.Source, StringComparison.Ordinal);

        var initializerMount = Assert.Single(resource.StoreInitializer!.Annotations.OfType<ContainerMountAnnotation>());
        Assert.Equal(ContainerMountType.BindMount, initializerMount.Type);
        Assert.Equal(mount.Source, initializerMount.Source);
    }

    [Fact]
    public void WithDataBindMountRejectsAnEmptySource()
    {
        var builder = CreateBuilder();
        var rocketmq = builder.AddRocketMQ("rocketmq");

        Assert.Throws<ArgumentException>(() => rocketmq.WithDataBindMount(string.Empty));
    }

    [Fact]
    public void WithDataVolumeThrowsWhenTheResourceWasNotCreatedByAddRocketMQ()
    {
        var builder = CreateBuilder();
        var resourceBuilder = builder.AddResource(new RocketMQResource("rocketmq"));

        var exception = Assert.Throws<InvalidOperationException>(() => resourceBuilder.WithDataVolume());

        Assert.Contains("AddRocketMQ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithImageTagAppliesToTheRocketMQContainersOnly()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq")
               .WithDashboard()
               .WithDataVolume("rocketmq-store")
               .WithImageTag("5.4.0")
               .WithProxy();

        var resource = GetRocketMQResource(builder);

        AssertImage(resource.NameServer!, RocketMQContainerImageTags.Image, "5.4.0");
        AssertImage(resource.Broker!, RocketMQContainerImageTags.Image, "5.4.0");
        AssertImage(resource.Proxy!, RocketMQContainerImageTags.Image, "5.4.0");
        AssertImage(resource.StoreInitializer!, RocketMQContainerImageTags.Image, "5.4.0");

        // The dashboard ships in a different image with its own versioning.
        AssertImage(resource.Dashboard!, RocketMQContainerImageTags.DashboardImage, tag: null);
        Assert.Equal(RocketMQContainerImageTags.DashboardSHA,
            Assert.Single(resource.Dashboard!.Annotations.OfType<ContainerImageAnnotation>()).SHA256);
    }

    [Fact]
    public void WithImageTagRejectsAnEmptyTag()
    {
        var builder = CreateBuilder();
        var rocketmq = builder.AddRocketMQ("rocketmq");

        Assert.Throws<ArgumentException>(() => rocketmq.WithImageTag(string.Empty));
    }

    [Fact]
    public async Task HealthCheckReportsHealthyWhenTheBrokerIsRunningAndRegistered()
    {
        using var listener = new NameServerListener();
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq");
        AllocateEndpoints(GetRocketMQResource(builder), nameServerPort: listener.Port);

        var result = await RunHealthCheckAsync(builder);

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task HealthCheckReportsHealthyWhenTheProxyAcceptsConnectionsToo()
    {
        using var nameServerListener = new NameServerListener();
        using var proxyListener = new Http2Listener();
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq").WithProxy();
        AllocateEndpoints(
            GetRocketMQResource(builder),
            nameServerPort: nameServerListener.Port,
            proxyPort: proxyListener.Port);

        var result = await RunHealthCheckAsync(builder);

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task HealthCheckReportsUnhealthyWhenTheProxyIsNotStarted()
    {
        using var nameServerListener = new NameServerListener();
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq").WithProxy();
        AllocateEndpoints(
            GetRocketMQResource(builder),
            nameServerPort: nameServerListener.Port,
            proxyPort: GetUnusedPort());

        var result = await RunHealthCheckAsync(builder);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("proxy", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void AddRocketMQRegistersTheResourceGraph()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq");

        var names = builder.Resources.Select(resource => resource.Name).ToArray();
        Assert.Contains("rocketmq", names);
        Assert.Contains("rocketmq-nameserver", names);
        Assert.Contains("rocketmq-broker", names);

        var resource = GetRocketMQResource(builder);

        // Every container belongs to the logical resource, which is how Aspire groups them in the dashboard.
        foreach (var child in new IResource?[] { resource.NameServer, resource.Broker })
        {
            Assert.Contains(
                child!.Annotations.OfType<ResourceRelationshipAnnotation>(),
                relationship => ReferenceEquals(relationship.Resource, resource));
        }

        // The Broker must only start once the NameServer accepts connections.
        var wait = Assert.Single(
            resource.Broker!.Annotations.OfType<ResourceRelationshipAnnotation>(),
            relationship => relationship.Type == "WaitFor");
        Assert.Same(resource.NameServer, wait.Resource);
    }

    [Fact]
    public void AddRocketMQRejectsANullName()
    {
        var builder = CreateBuilder();

        Assert.Throws<ArgumentNullException>(() => builder.AddRocketMQ(null!));
    }

    [Fact]
    public void AddRocketMQRejectsANullBuilder()
    {
        Assert.Throws<ArgumentNullException>(() => RocketMQBuilderExtensions.AddRocketMQ(null!, "rocketmq"));
    }

    [Fact]
    public async Task WithProxyInvokesTheContainerCallback()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq").WithProxy(configureContainer: proxy => proxy
            .WithEnvironment("PROXY_OPTS", "-Xms256m"));

        var environment = await GetEnvironmentVariablesAsync(GetRocketMQResource(builder).Proxy!);

        Assert.Equal("-Xms256m", environment["PROXY_OPTS"]);
    }

    [Fact]
    public async Task WithDashboardInvokesTheContainerCallback()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq").WithDashboard(configureContainer: dashboard => dashboard
            .WithEnvironment(RocketMQDashboardResource.JavaOptionsEnvironmentVariable, "-Xmx512m"));

        var environment = await GetEnvironmentVariablesAsync(GetRocketMQResource(builder).Dashboard!);

        // The callback runs after the integration sets JAVA_OPTS, so its value wins.
        Assert.Equal("-Xmx512m", environment[RocketMQDashboardResource.JavaOptionsEnvironmentVariable]);
    }

    [Fact]
    public void WithDashboardLetsTheContainerCallbackOverrideThePinnedImage()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq").WithDashboard(configureContainer: dashboard => dashboard.WithImageTag("custom"));

        var image = Assert.Single(GetRocketMQResource(builder).Dashboard!.Annotations.OfType<ContainerImageAnnotation>());
        Assert.Equal("custom", image.Tag);
        Assert.Null(image.SHA256);
    }

    [Fact]
    public void WithDashboardThrowsWhenTheResourceWasNotCreatedByAddRocketMQ()
    {
        var builder = CreateBuilder();
        var resourceBuilder = builder.AddResource(new RocketMQResource("rocketmq"));

        var exception = Assert.Throws<InvalidOperationException>(() => resourceBuilder.WithDashboard());

        Assert.Contains("AddRocketMQ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithDataBindMountThrowsWhenTheResourceWasNotCreatedByAddRocketMQ()
    {
        var builder = CreateBuilder();
        var resourceBuilder = builder.AddResource(new RocketMQResource("rocketmq"));

        var exception = Assert.Throws<InvalidOperationException>(
            () => resourceBuilder.WithDataBindMount("rocketmq-data"));

        Assert.Contains("AddRocketMQ", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithDataVolumeRejectsAReadOnlyMount()
    {
        var builder = CreateBuilder();

        var exception = Assert.Throws<ArgumentException>(
            () => builder.AddRocketMQ("rocketmq").WithDataVolume("rocketmq-store", isReadOnly: true));

        Assert.Contains("writable", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithDataBindMountRejectsAReadOnlyMount()
    {
        var builder = CreateBuilder();

        var exception = Assert.Throws<ArgumentException>(
            () => builder.AddRocketMQ("rocketmq").WithDataBindMount("rocketmq-data", isReadOnly: true));

        Assert.Contains("writable", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithImageTagAppliesToAProxyThatAlreadyExists()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq").WithProxy().WithImageTag("5.4.0");

        AssertImage(GetRocketMQResource(builder).Proxy!, RocketMQContainerImageTags.Image, "5.4.0");
    }

    [Fact]
    public async Task ConnectionStringUsesTheRequestedHostPorts()
    {
        var builder = CreateBuilder();

        builder.AddRocketMQ("rocketmq", nameServerPort: 19876).WithProxy(port: 18081);
        var resource = GetRocketMQResource(builder);
        AllocateEndpoints(resource, nameServerPort: 19876, proxyPort: 18081);

        var connectionString = await resource.ConnectionStringExpression.GetValueAsync(CancellationToken.None);

        Assert.Equal("NameServer=localhost:19876;Proxy=localhost:18081", connectionString);
    }

    [Fact]
    public void ConnectionStringIsEmptyWithoutANameServer()
    {
        var resource = new RocketMQResource("rocketmq");

        Assert.Same(ReferenceExpression.Empty, resource.ConnectionStringExpression);
    }
}
