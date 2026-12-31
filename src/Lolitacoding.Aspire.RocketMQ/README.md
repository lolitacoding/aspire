# Lolitacoding.Aspire.RocketMQ

Aspire client integration for Apache RocketMQ 5.x. It registers a `ClientConfig`, a client factory,
logging and a health check for the official
[`RocketMQ.Client`](https://www.nuget.org/packages/RocketMQ.Client) package from the connection
string that an [.NET Aspire](https://learn.microsoft.com/dotnet/aspire/) hosting resource injects.

```shell
dotnet add package Lolitacoding.Aspire.RocketMQ
```

This package is used by services. The AppHost adds RocketMQ with
[`Lolitacoding.Aspire.Hosting.RocketMQ`](https://www.nuget.org/packages/Lolitacoding.Aspire.Hosting.RocketMQ),
which must enable the Proxy with `WithProxy()`: the official client speaks **gRPC and only gRPC**,
so it connects to the Proxy, not to the Broker's remoting ports. The client integration fails at
startup with an explanatory message when the connection string has no `Proxy` segment.

## Quick start

```csharp
using Lolitacoding.Aspire.RocketMQ;

builder.AddRocketMQClient("rocketmq");
```

The connection name is the name of the RocketMQ resource in the AppHost. `AddRocketMQClient` reads
`ConnectionStrings:rocketmq`, falls back to the `Aspire:RocketMQ:Client:ConnectionString` setting,
and registers:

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

## Creating clients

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
`response-code=40011 the invisibleTime is too small`.

Create a client once per application (typically in a hosted service or a singleton) instead of once
per message: clients start gRPC connections, discover routes and hold heartbeats.

For a short-lived client, use `ReleaseClientAsync` in a `finally` block. It disposes the client and
removes the factory's reference, so creating and releasing clients does not grow the tracking set:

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

Disposing a client directly is supported, but its reference remains tracked until the factory
stops. Shutdown rejects new creation, waits for in-flight creation and release operations, and
disposes clients that finish being created after shutdown starts.

RocketMQ's gRPC clients do not create topics automatically, so create each topic on the server (for
example with `mqadmin updateTopic`) before creating a producer or consumer. See the
[RocketMQ integration guide](https://github.com/lolitacoding/aspire/blob/main/docs/rocketmq.md#topics)
for the one-shot container the hosting package uses.

## Settings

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

## Documentation

- [RocketMQ integration guide](https://github.com/lolitacoding/aspire/blob/main/docs/rocketmq.md)
  — resource model, connection string, client lifecycle, logging and the gRPC-only limitation.
- [Repository](https://github.com/lolitacoding/aspire)

## License

[Apache-2.0](https://github.com/lolitacoding/aspire/blob/main/LICENSE).
