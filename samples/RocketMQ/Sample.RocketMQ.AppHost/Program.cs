using Aspire.Hosting.ApplicationModel;
using Lolitacoding.Aspire.Hosting.RocketMQ;

IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

// A single-node RocketMQ deployment for local development. The Proxy is required by the official
// .NET client, the Dashboard is a convenient UI, and the store lives in a named volume so messages
// survive a restart of the AppHost.
IResourceBuilder<RocketMQResource> rocketmq = builder.AddRocketMQ("rocketmq")
    .WithProxy()
    .WithDashboard()
    .WithDataVolume();

// RocketMQ does not auto-create topics for the gRPC clients: the Producer fetches the topic route
// before it sends and fails with "No topic route info" for an unknown topic. This one-shot container
// creates the topic the sample API uses, once the Broker has registered with the NameServer.
string nameServerAddress = $"{rocketmq.Resource.NameServer!.Name}:{RocketMQNameServerResource.Port}";

IResourceBuilder<ContainerResource> topics = builder
    .AddContainer("rocketmq-topics", RocketMQContainerImageTags.Image)
    .WithImageRegistry(RocketMQContainerImageTags.Registry)
    .WithImageTag(RocketMQContainerImageTags.Tag)
    .WithEnvironment(RocketMQNameServerResource.AddressEnvironmentVariable, nameServerAddress)
    .WithArgs(
        "sh",
        "-c",
        """
        until ./mqadmin clusterList -n "$NAMESRV_ADDR" 2>/dev/null | grep -q DefaultCluster; do sleep 2; done
        ./mqadmin updateTopic -n "$NAMESRV_ADDR" -c DefaultCluster -t sample-topic -r 8 -w 8
        """);

// Referencing the resource injects ConnectionStrings__rocketmq into the service. The service also
// waits for the topic container, so its first send cannot fail with "No topic route info".
builder.AddDotnetProject("sample-api", "../Sample.RocketMQ.Service/Sample.RocketMQ.Service.csproj")
    .WithHttpEndpoint()
    .WithReference(rocketmq)
    .WaitFor(rocketmq)
    .WaitForCompletion(topics);

builder.Build().Run();
