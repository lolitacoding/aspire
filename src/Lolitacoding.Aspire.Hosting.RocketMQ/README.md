# Lolitacoding.Aspire.Hosting.RocketMQ

Aspire hosting integration for Apache RocketMQ 5.x. It runs the official NameServer, Broker and
optional gRPC Proxy and Dashboard containers from an
[.NET Aspire](https://learn.microsoft.com/dotnet/aspire/) AppHost and injects a connection string
into the services that reference it.

```shell
dotnet add package Lolitacoding.Aspire.Hosting.RocketMQ
```

This is the AppHost half of the RocketMQ integration. Services consume the injected connection
string with [`Lolitacoding.Aspire.RocketMQ`](https://www.nuget.org/packages/Lolitacoding.Aspire.RocketMQ).

The official .NET client speaks **gRPC and only gRPC**, so it connects to the RocketMQ Proxy, not to
the Broker's remoting ports. Enable the Proxy with `WithProxy()`.

## Quick start

```csharp
using Lolitacoding.Aspire.Hosting.RocketMQ;

IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

IResourceBuilder<RocketMQResource> rocketmq = builder.AddRocketMQ("rocketmq")
    .WithProxy()          // required by the official .NET client
    .WithDashboard()      // optional web UI
    .WithDataVolume();    // keep the Broker store across restarts

// gRPC clients require an existing topic; create it once the Broker registered.
IResourceBuilder<ContainerResource> topics = builder
    .AddContainer("rocketmq-topics", RocketMQContainerImageTags.Image)
    .WithImageRegistry(RocketMQContainerImageTags.Registry)
    .WithImageTag(RocketMQContainerImageTags.Tag)
    .WithEnvironment(
        RocketMQNameServerResource.AddressEnvironmentVariable,
        $"{rocketmq.Resource.NameServer!.Name}:{RocketMQNameServerResource.Port}")
    .WithArgs(
        "sh",
        "-c",
        """
        until ./mqadmin clusterList -n "$NAMESRV_ADDR" 2>/dev/null | grep -q DefaultCluster; do sleep 2; done
        ./mqadmin updateTopic -n "$NAMESRV_ADDR" -c DefaultCluster -t orders -r 8 -w 8
        """);

builder.AddDotnetProject("my-api", "../MyApi/MyApi.csproj")
    .WithReference(rocketmq)   // injects ConnectionStrings__rocketmq
    .WaitFor(rocketmq)         // starts only once RocketMQ is healthy
    .WaitForCompletion(topics);

builder.Build().Run();
```

The resource name (`"rocketmq"`) is also the connection string name.

### Topics

RocketMQ creates a topic automatically only for remoting clients. The gRPC client used by
`Lolitacoding.Aspire.RocketMQ` fetches the topic route from the NameServer before it can send or
subscribe, so a topic must exist before a `Producer` or consumer is created; otherwise the client
throws `CODE: 17 DESC: No topic route info in name server for the topic: ...`.

The one-shot `rocketmq-topics` container above waits for `mqadmin clusterList` to report
`DefaultCluster` (which means the Broker registered) and then runs `mqadmin updateTopic`. The command
is idempotent, so it also works when the topic already exists in a persisted store. Waiting for
completion keeps a referencing service from sending before the topics exist. Pass the same number of
read and write queues (`-r 8 -w 8`); passing only `-r` leaves the Broker's default of 8 write queues
and a consumer can miss messages.

## Hosting API

| Method | Description |
| --- | --- |
| `AddRocketMQ(name, nameServerPort?, configureNameServer?, configureBroker?)` | Adds the NameServer and Broker containers. |
| `WithProxy(port?, configureContainer?)` | Adds the gRPC Proxy (required by `RocketMQ.Client`). |
| `WithDashboard(port?, configureContainer?)` | Adds the RocketMQ Dashboard, pointed at this deployment's NameServer. |
| `WithDataVolume(name?, isReadOnly?)` | Persists `/home/rocketmq/store` in a named volume and adds a one-shot initializer that hands the volume to the `rocketmq` user. `isReadOnly` must be `false`. |
| `WithDataBindMount(source, isReadOnly?)` | Persists `/home/rocketmq/store` in a directory on the host and adds the same initializer. `isReadOnly` must be `false`. |
| `WithImageTag(tag)` | Pins the tag of the `apache/rocketmq` image (NameServer, Broker, Proxy and the store initializer). |

The `configureNameServer`, `configureBroker` and `configureContainer` callbacks receive the usual
`IResourceBuilder<T>`, so container-level behavior such as `WithLifetime`, `WithEnvironment`,
`WithAnnotation` or resource limits can be applied to any container. The logical `AddRocketMQ`
resource is not a container, so those methods do not apply to it directly.

## Resources, ports and connection string

| Resource | Container name | Endpoint name | Container port | Published to the host |
| --- | --- | --- | --- | --- |
| NameServer | `<name>-nameserver` | `nameserver` | 9876 | yes (TCP) |
| Broker | `<name>-broker` | - | 10909/10911/10912 | no |
| Proxy (optional) | `<name>-proxy` | `proxy` | 8081 (gRPC), 8080 (remoting) | gRPC only |
| Dashboard (optional) | `<name>-dashboard` | `http` | 8082 | yes (HTTP) |
| Store initializer (only with `WithDataVolume`/`WithDataBindMount`) | `<name>-store-init` | - | - | no |

Host ports are assigned dynamically by Aspire unless you pass them to `AddRocketMQ`
(`nameServerPort`), `WithProxy(port)` or `WithDashboard(port)`.

`WithReference(rocketmq)` injects `ConnectionStrings__rocketmq`:

```text
NameServer=host:9876
```

With the Proxy enabled:

```text
NameServer=host:9876;Proxy=host:8081
```

`Proxy` is the address clients use to send and consume messages; its port is the host port that
Aspire assigned. `NameServer` is the host-visible NameServer address, useful for administrative
tools; it is not enough to send messages, because the Broker advertises an address inside the
container network.

## Image tags and health checks

The server image is pinned to `docker.io/apache/rocketmq:5.5.0`, the newest release that actually
has a Docker tag. Override it with `WithImageTag`. The Dashboard is pinned to the verified digest in
`RocketMQContainerImageTags.DashboardSHA`. Its container callback can override the image using
`WithImageTag` or `WithImageSHA256`.

The integration queries the NameServer's Broker registry and requires the Broker container to be
running, including deployments without a Proxy. This prevents a listening NameServer or a stale
registration from marking an unavailable Broker as healthy. When the Proxy is present, the check
also requires the HTTP/2 handshake that gRPC uses. Broker remoting ports remain private to the
container network.

## Documentation

- [RocketMQ integration guide](https://github.com/lolitacoding/aspire/blob/main/docs/rocketmq.md) —
  full details on container configuration, persistence, health checks, the connection string and
  the sample AppHost.
- [Repository](https://github.com/lolitacoding/aspire)

## License

[Apache-2.0](https://github.com/lolitacoding/aspire/blob/main/LICENSE).
