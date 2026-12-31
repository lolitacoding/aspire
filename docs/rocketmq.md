# RocketMQ integration

[.NET Aspire](https://learn.microsoft.com/dotnet/aspire/) orchestrates a distributed application
from an _AppHost_ project. These two packages let an AppHost run a single-node Apache RocketMQ 5.x
deployment for local development and hand its address to the services that need it. They are part of
the [Lolitacoding Aspire integrations](https://github.com/lolitacoding/aspire) repository and target
.NET 11 with Aspire 17.

| Package | Install it in | Use it for |
| --- | --- | --- |
| `Lolitacoding.Aspire.Hosting.RocketMQ` | The AppHost project | `AddRocketMQ(...)` adds the NameServer, Broker and optional Proxy/Dashboard containers. |
| `Lolitacoding.Aspire.RocketMQ` | Each service that talks to RocketMQ | `AddRocketMQClient(...)` reads the injected connection string and registers the clients. |

```bash
# In the AppHost project.
dotnet add package Lolitacoding.Aspire.Hosting.RocketMQ

# In each service project.
dotnet add package Lolitacoding.Aspire.RocketMQ
```

The client integration uses the official
[`RocketMQ.Client`](https://www.nuget.org/packages/RocketMQ.Client) package. That client speaks
**gRPC and only gRPC**, so it connects to the RocketMQ Proxy, not to the Broker's remoting ports.
Enable the Proxy with `WithProxy()`; the client integration fails at startup with an explanatory
message when the connection string has no `Proxy` segment.

## 1. Add RocketMQ to the AppHost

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

RocketMQ creates a topic automatically only for the remoting clients. The gRPC clients used by
`Lolitacoding.Aspire.RocketMQ` fetch the topic route from the NameServer before they can send or
subscribe, so a topic must exist before a `Producer` or a consumer is created; otherwise the client
throws `CODE: 17 DESC: No topic route info in name server for the topic: ...`. The one-shot
`rocketmq-topics` container above waits for `mqadmin clusterList` to report `DefaultCluster` (which
means the Broker registered) and then runs `mqadmin updateTopic` for each topic. `updateTopic` is
idempotent, so it also works when the topic already exists in a persisted store. Waiting for the
container with `WaitForCompletion` keeps a referencing service from sending before the topics exist.

Pass the same number of read and write queues (`-r 8 -w 8`, the Broker defaults). `updateTopic`
keeps the Broker's default of 8 write queues when only `-r` is given, and the Broker accepts
messages for queues that no consumer reads: a producer then places roughly half of its messages in
queues that a consumer subscribed to the topic's 4 read queues never pulls from, so receives
intermittently return nothing.

## 2. Consume the connection string

```csharp
using Lolitacoding.Aspire.RocketMQ;

builder.AddRocketMQClient("rocketmq");
```

`AddRocketMQClient` reads `ConnectionStrings:rocketmq`, falls back to the
`Aspire:RocketMQ:Client:ConnectionString` setting, and registers:

| Service | Lifetime | Description |
| --- | --- | --- |
| `ClientConfig` | singleton | Preconfigured for the Proxy endpoint, namespace, timeout, TLS and ACL credentials. |
| `IRocketMQClientFactory` | singleton | Creates and owns `Producer`/`PushConsumer`/`SimpleConsumer` clients. |
| `RocketMQClientSettings` | singleton | The effective settings, including the resolved connection string. |
| `IHostedService` | singleton | Routes the client logs into the host logger and shuts the clients down on stop. |
| Health check | - | TCP probe of the Proxy endpoint, unless `DisableHealthChecks` is set. |

`AddKeyedRocketMQClient(connectionName, ...)` registers the same services under the
`connectionName` key, so one application can talk to several deployments
(`[FromKeyedServices("rocketmq-a")] IRocketMQClientFactory`).

### Creating clients

The factory applies the registered `ClientConfig` for you. A callback only supplies what is
specific to the client — typically the topics and the consumer group. The factory keeps the clients
it creates and shuts them down when the host stops, so a long-lived client does not need an explicit
`DisposeAsync`.

```csharp
// Producer: the topics must be declared.
Producer producer = await factory.CreateProducerAsync(builder => builder
    .SetTopics(["orders", "order-events"])
    .SetMaxAttempts(3));

await producer.Send(new Message.Builder()
    .SetTopic("orders")
    .SetBody(Encoding.UTF8.GetBytes("hello"))
    .Build());
```

```csharp
// Push consumer: the client invokes the listener on its own threads.
PushConsumer consumer = await factory.CreatePushConsumerAsync(builder => builder
    .SetConsumerGroup("orders-consumer")
    .SetSubscriptionExpression(new Dictionary<string, FilterExpression>
    {
        ["orders"] = FilterExpression.SubAll,
    })
    .SetMessageListener(new OrderListener()));
```

```csharp
// Simple (pull) consumer: receive a batch on demand.
SimpleConsumer consumer = await factory.CreateSimpleConsumerAsync(builder => builder
    .SetConsumerGroup("orders-pull")
    .SetAwaitDuration(TimeSpan.FromSeconds(10))
    .SetSubscriptionExpression(new Dictionary<string, FilterExpression>
    {
        ["orders"] = FilterExpression.SubAll,
    }));

IReadOnlyList<MessageView> messages = await consumer.Receive(16, TimeSpan.FromSeconds(10));

foreach (MessageView message in messages)
{
    await consumer.Ack(message);
}
```

`Receive` takes an invisible duration, and the Proxy rejects values below 10 seconds with
`response-code=40011 the invisibleTime is too small`. Ten seconds is also the shortest value that
keeps a received but unacknowledged message hidden from other consumers.

Create a client once per application (typically in a hosted service or a singleton) instead of once
per message: clients start gRPC connections, discover routes and hold heartbeats.

For a short-lived client, use `ReleaseClientAsync` in a `finally` block. It disposes the client and
removes the factory's reference:

```csharp
Producer producer = await factory.CreateProducerAsync(builder => builder.SetTopics(["orders"]));
try
{
    await producer.Send(message);
}
finally
{
    await factory.ReleaseClientAsync(producer);
}
```

Direct disposal remains supported, but the factory retains that reference until shutdown. Factory
shutdown rejects new creation, waits for in-flight creation and release operations, and also
disposes clients whose creation finishes after shutdown begins. Concurrent shutdown calls share
one completion.

## 3. Settings

Settings are bound from the `Aspire:RocketMQ:Client` configuration section and can be overridden
with the `configureSettings` callback of `AddRocketMQClient`:

```json
{
  "Aspire": {
    "RocketMQ": {
      "Client": {
        "Namespace": "tenant-a",
        "RequestTimeout": "00:00:10",
        "DisableHealthChecks": false
      }
    }
  }
}
```

| Setting | Description |
| --- | --- |
| `ConnectionString` | `NameServer=host:port;Proxy=host:port`. The value the AppHost injects wins over this. |
| `Namespace` | Optional RocketMQ namespace that isolates topics and consumer groups. |
| `RequestTimeout` | Timeout of a request that the client sends to the Proxy. |
| `SslEnabled` | Connects to the Proxy over TLS. |
| `AccessKey` | Access key for an ACL-enabled Proxy. Must be set together with `AccessSecret`. |
| `AccessSecret` | Access secret for an ACL-enabled Proxy. |
| `DisableHealthChecks` | Disables the TCP health check of the Proxy. |

## 4. Resources, ports and connection string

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

`Proxy` is the address clients use to send and consume messages. Its port is the host port that
Aspire assigned (8081 is only the container port). The Proxy answers the gRPC route query with the
same host and port the client connected to, so the client keeps using that host port for its
session; see [Container configuration](#container-configuration). `NameServer` is the host-visible
NameServer address, which is useful for administrative tools; it is not enough to send messages,
because the Broker advertises an address inside the container network.

## 5. Hosting API

| Method | Description |
| --- | --- |
| `AddRocketMQ(name, nameServerPort?, configureNameServer?, configureBroker?)` | Adds the NameServer and Broker containers. |
| `WithProxy(port?, configureContainer?)` | Adds the gRPC Proxy (required by `RocketMQ.Client`). |
| `WithDashboard(port?, configureContainer?)` | Adds the RocketMQ Dashboard, pointed at this deployment's NameServer. |
| `WithDataVolume(name?, isReadOnly?)` | Persists `/home/rocketmq/store` in a named volume and adds a one-shot initializer that hands the volume to the `rocketmq` user. `isReadOnly` must be `false`, because the Broker writes to its store. |
| `WithDataBindMount(source, isReadOnly?)` | Persists `/home/rocketmq/store` in a directory on the host and adds a one-shot initializer that hands the directory to the `rocketmq` user. `isReadOnly` must be `false`, because the Broker writes to its store. |
| `WithImageTag(tag)` | Pins the tag of the `apache/rocketmq` image (NameServer, Broker, Proxy and the store initializer). |

The `configureNameServer`, `configureBroker` and `configureContainer` callbacks receive the usual
`IResourceBuilder<T>`, so container-level behavior such as `WithLifetime`, `WithEnvironment`,
`WithAnnotation` or resource limits can be applied to any container. The logical `AddRocketMQ`
resource is not a container, so `WithLifetime` and friends do not apply to it directly.

### Container configuration

* NameServer starts with the `nameserver` argument of the official image; the Broker starts with
  `broker`.
* The Broker and the Dashboard receive `NAMESRV_ADDR=<name>-nameserver:9876`.
* The Proxy starts with the same `NAMESRV_ADDR`, but only after the Broker has registered with the
  NameServer: the startup command polls `mqadmin clusterList` and then runs `sh mqproxy`. Starting
  `mqproxy` immediately fails with `create system broadcast topic DefaultHeartBeatSyncerTopic failed
  on cluster DefaultCluster`, because the Proxy creates its system topics through the Broker; the
  official `docker-compose` template works around the same race with `restart: on-failure`.
* The Proxy answers the gRPC `QueryRoute` call with the address the client used, but it substitutes
  its own gRPC listener port (8081) unless `useEndpointPortFromRequest` is enabled. A host process
  reaches the container through the port that Aspire assigned, which is usually not 8081, so the
  client would be sent to a port that only exists inside the container. The startup command copies
  the `rmq-proxy.json` that ships in the image to `/tmp`, adds `"useEndpointPortFromRequest": true`
  and starts the Proxy with `-Dcom.rocketmq.proxy.configPath=` pointing at the copy. The Proxy then
  echoes the port from the request, which is the port the client can reach. When the copy cannot be
  written, the Proxy still starts with the shipped configuration.
* The Dashboard additionally receives
  `JAVA_OPTS=-Drocketmq.config.namesrvAddrs=<name>-nameserver:9876`. Both variables are set because
  the `application.yml` inside the image binds `rocketmq.config.namesrvAddrs` (defaulting to
  `127.0.0.1:9876`) and overwrites the value read from `NAMESRV_ADDR`; a system property wins over
  `application.yml`.
* Default JVM heaps are 1 GB (NameServer) and 2 GB (Broker). Lower them with, for example,
  `configureBroker: c => c.WithEnvironment("HEAP_OPTS", "-Xms512m -Xmx512m")`.
* The containers of one deployment start in order: the Broker waits for the NameServer to start, and
  the Proxy and the Dashboard wait for the Broker and the NameServer respectively. Aspire's `WaitFor`
  cannot express a wait between resources that share a parent, so the integration adds the same
  wait annotations that `WaitFor` would add. The waits use `WaitUntilStarted`, not
  `WaitUntilHealthy`: health checks are inherited from the parent `RocketMQ` resource, which probes
  the Proxy as well, so waiting for the NameServer to be healthy would require the Proxy, which
  waits for the Broker, which waits for the NameServer. The container order plus the Proxy's
  `mqadmin clusterList` poll is what the deployment needs; the health check gates `WaitFor(rocketmq)`
  for the services that use RocketMQ.
* `WithDataVolume` and `WithDataBindMount` add a one-shot `<name>-store-init` container. The
  official image runs as the non-root `rocketmq` user, while Docker creates a new named volume (and
  a host directory owned by another user) as `root`; the initializer runs as `root`, executes
  `chown -R rocketmq:rocketmq /home/rocketmq/store`, exits, and the Broker waits for it to finish.
  With a bind mount on Linux this changes the owner of the host directory. The initializer is part
  of the resource model, so it is visible in the dashboard like any other container. A read-only
  mount is rejected with an `ArgumentException`: the Broker must be able to write to its store.
* No configuration is mounted from the host: RocketMQ's defaults (`DefaultCluster`, `ASYNC_MASTER`,
  store in `/home/rocketmq/store`) are enough for local development, and avoiding a mount also
  avoids the version-dependent configuration path inside the image. The only exception is the
  Proxy's copy of `rmq-proxy.json`, which the container writes itself (see above) so that the route
  uses the port the client connected to. The Broker's `autoCreateTopicEnable` default only helps the
  remoting clients: the gRPC clients used here still need the topic to exist, so create topics
  explicitly (see [Topics](#topics)).

### Image tags

The server image is pinned to `docker.io/apache/rocketmq:5.5.0`, the newest release that actually
has a Docker tag (the 5.5.1 release exists on GitHub, but the registry only serves 5.5.0 as of
2026-10-17). Override it with `WithImageTag`. The Dashboard uses
`docker.io/apacherocketmq/rocketmq-dashboard` and is pinned to the verified digest in
`RocketMQContainerImageTags.DashboardSHA`. To use another Dashboard build, call `WithImageTag(...)`
or `WithImageSHA256(...)` in the `configureContainer` callback. Setting a tag clears the default
digest, so standard Aspire image customization continues to work.

## 6. Health checks

Neither the NameServer, the Broker nor the Proxy exposes an HTTP readiness endpoint. The integration
queries the NameServer's read-only Broker cluster information API and requires a registered Broker
address. It also requires the Broker container to be `Running`: after a Broker exits, its registration
can remain in the NameServer until its heartbeat expires. This check applies with and without a Proxy
and does not publish the Broker's remoting ports to the host.

When the Proxy is present, the check also requires it to complete the HTTP/2 handshake that gRPC
requires. A plain TCP connect is not enough: container platform port forwarders accept (and
immediately reset) connections while the container process is still starting, so a TCP probe would
report the Proxy as ready before `mqproxy` is listening.

The logical RocketMQ resource is not a container, so nothing would move it to the `Running` state
and Aspire would never start its health monitor. The integration therefore gives it an initial
snapshot with `State = Running`; the health check is the readiness signal, and it stays `Unhealthy`
until the Broker is running and registered and the optional Proxy answers HTTP/2. Without the initial
snapshot, `WaitFor(rocketmq)` would wait forever even after the containers were up. The checks establish
deployment readiness; they do not verify topic creation, message delivery or application credentials.

`AddRocketMQClient` independently registers a TCP probe of the Proxy endpoint. A TCP connect proves
that the process is listening; the topics themselves are the application's responsibility (see
[Topics](#topics)). The RocketMQ client retries internally, and the integration tests keep an
explicit retry loop around the first send for deployments that are still settling.

## 7. Logging, metrics and tracing

* The RocketMQ client writes to `$HOME/logs/rocketmq/rocketmq-client.log` through NLog by default.
  The integration calls `MqLogManager.UseLoggerFactory(...)` when the host starts, which is the usage
  the official client documents, so client logs land in the application's logging pipeline and in
  the Aspire dashboard.
* The client publishes no `System.Diagnostics.Activity`, so there is nothing to trace and no
  `DisableTracing` setting exists.
* The client's metrics are exported by an internal `MeterProvider` whose endpoint is configured by
  the server through the gRPC telemetry stream. The integration therefore does not call `AddMeter`,
  and there is no `DisableMetrics` setting either.

## 8. Run the sample

`samples/RocketMQ/Sample.RocketMQ.AppHost` orchestrates the deployment together with
`samples/RocketMQ/Sample.RocketMQ.Service`:

```bash
dotnet run --project samples/RocketMQ/Sample.RocketMQ.AppHost
```

The AppHost starts RocketMQ, waits for it to become healthy, creates the `sample-topic` topic with a
one-shot `mqadmin updateTopic` container, and only then starts the API with the connection string.
The sample exposes:

* `GET /` — the injected connection string.
* `POST /messages` with `{ "body": "hello" }` — sends a message through one shared producer, created
  by a hosted service with the client factory. It warms the route for `sample-topic` at startup;
  pass a `topic` to use another topic that already exists.
* `GET /health` — the health check endpoint.

Open the RocketMQ Dashboard from the Aspire dashboard to inspect topics and consumer groups.

## 9. Running the tests

The unit tests need neither a container runtime nor a network:

```bash
dotnet test tests/Lolitacoding.Aspire.RocketMQ.Tests/Lolitacoding.Aspire.RocketMQ.Tests.csproj -c Release
```

The end-to-end tests start the official containers through Aspire:

```bash
dotnet test tests/Lolitacoding.Aspire.RocketMQ.IntegrationTests/Lolitacoding.Aspire.RocketMQ.IntegrationTests.csproj -c Release
```

They skip themselves when no Docker or Podman runtime is reachable. Set
`ROCKETMQ_TESTS_ASSUME_CONTAINER_RUNTIME=1` when the runtime listens on a non-default endpoint, or
`ROCKETMQ_TESTS_DISABLE_CONTAINER_RUNTIME=1` to force the skip path on a machine that has one.

## 10. Not supported (yet)

| Capability | Why |
| --- | --- |
| Remoting (non-gRPC) clients connecting to the Broker from the host | Requires `brokerIP1` plus fixed 10909/10911/10912 host ports, which breaks the container network addressing that the Proxy and Dashboard rely on. |
| ACL (`aclEnable`, access key/secret key, TLS/mTLS) in the server containers | Requires a mounted Broker configuration file and additional verification. The client integration can send ACL credentials, but the hosting integration does not configure the server side. |
| Clusters (multiple Brokers, DLedger, Controller mode) | Out of scope; this integration targets single-node development. |
| Health checks in publish/manifest mode | The NameServer registration query, container state check and HTTP/2 probe run inside the AppHost process and are only meaningful in run mode. |
