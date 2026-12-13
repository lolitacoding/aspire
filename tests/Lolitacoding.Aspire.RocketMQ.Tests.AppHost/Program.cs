// AppHost that the RocketMQ integration tests run against. The Proxy is what the official RocketMQ .NET client
// talks to, and the Broker store uses a stable volume name so that the data volume survives a restart.
using Aspire.Hosting.ApplicationModel;
using Lolitacoding.Aspire.Hosting.RocketMQ;

IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

IResourceBuilder<RocketMQResource> rocketmq = builder.AddRocketMQ("rocketmq")
    .WithProxy()
    .WithDashboard()
    .WithDataVolume("rocketmq-tests-store");

// The gRPC clients of RocketMQ do not auto-create topics: the Producer and the SimpleConsumer fetch the topic
// route from the NameServer before they can send or subscribe, and fail with "No topic route info" for an unknown
// topic. Topics are therefore created by a one-shot container that waits for the Broker to register first.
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
        ./mqadmin updateTopic -n "$NAMESRV_ADDR" -c DefaultCluster -t orders -r 8 -w 8
        ./mqadmin updateTopic -n "$NAMESRV_ADDR" -c DefaultCluster -t roundtrip -r 8 -w 8
        """);

builder.AddDotnetProject("service", "../Lolitacoding.Aspire.RocketMQ.Tests.Service/Lolitacoding.Aspire.RocketMQ.Tests.Service.csproj")
    .WithHttpEndpoint()
    .WithReference(rocketmq)
    .WaitFor(rocketmq)
    .WaitForCompletion(topics);

builder.Build().Run();
