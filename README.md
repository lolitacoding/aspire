# Lolitacoding Aspire integrations

[.NET Aspire](https://learn.microsoft.com/dotnet/aspire/) integrations maintained by Lolitacoding.
Each package lives in its own folder under `src/`, and each integration has its own guide.

This repository targets **.NET 11** and **Aspire 17**. Each integration's hosting and client packages
share a version based on the Aspire release, with an optional fourth number for integration updates.
Aspire SDK dependencies require **17.0.1 or later**, with no upper version bound. The Nacos client
integration requires **Lolitacoding.Nacos 0.3.0 or later**. These are the tested baselines; a later
release with breaking changes still needs compatibility checks before upgrading.

## Integrations

| Integration | Packages | Guide |
| --- | --- | --- |
| Nacos | [`Lolitacoding.Aspire.Hosting.Nacos`](src/Lolitacoding.Aspire.Hosting.Nacos/README.md)<br>[`Lolitacoding.Aspire.Nacos`](src/Lolitacoding.Aspire.Nacos/README.md) | [docs/nacos.md](docs/nacos.md) |
| Apache RocketMQ | [`Lolitacoding.Aspire.Hosting.RocketMQ`](src/Lolitacoding.Aspire.Hosting.RocketMQ/README.md)<br>[`Lolitacoding.Aspire.RocketMQ`](src/Lolitacoding.Aspire.RocketMQ/README.md) | [docs/rocketmq.md](docs/rocketmq.md) |

## Nacos in one minute

```bash
# In the AppHost project.
dotnet add package Lolitacoding.Aspire.Hosting.Nacos

# In each service project.
dotnet add package Lolitacoding.Aspire.Nacos
```

AppHost:

```csharp
using Lolitacoding.Aspire.Hosting.Nacos;

IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

IResourceBuilder<NacosResource> nacos = builder.AddNacos("nacos")
    .WithDataVolume();

builder.AddDotnetProject("my-api", "../MyApi/MyApi.csproj")
    .WithReference(nacos)
    .WaitFor(nacos);

builder.Build().Run();
```

Service:

```csharp
using Lolitacoding.Aspire.Nacos;

builder.AddNacosClient(configure: options => options.Optional = true);
```

The Nacos SDK connects modules on first use. Select startup connections explicitly with
`AddNacosHostedService` when the application needs them ready before it starts serving requests.
See [docs/nacos.md](docs/nacos.md) for ports, persistence, authentication and how the client derives
the gRPC port offset from the values the hosting resource injects, including for an independent
`IConfiguration` source.

## RocketMQ in one minute

```bash
# In the AppHost project.
dotnet add package Lolitacoding.Aspire.Hosting.RocketMQ

# In each service project.
dotnet add package Lolitacoding.Aspire.RocketMQ
```

AppHost:

```csharp
using Lolitacoding.Aspire.Hosting.RocketMQ;

IResourceBuilder<RocketMQResource> rocketmq = builder.AddRocketMQ("rocketmq")
    .WithProxy()          // the official .NET client speaks gRPC to the Proxy
    .WithDashboard()
    .WithDataVolume();

builder.AddDotnetProject("my-api", "../MyApi/MyApi.csproj")
    .WithReference(rocketmq)
    .WaitFor(rocketmq);
```

RocketMQ's gRPC clients do not auto-create topics, so create the topics the application uses with a
one-shot `mqadmin updateTopic` container; [docs/rocketmq.md](docs/rocketmq.md#topics) shows the
container the sample AppHost uses.

Service:

```csharp
using Lolitacoding.Aspire.RocketMQ;

builder.AddRocketMQClient("rocketmq");
```

See [docs/rocketmq.md](docs/rocketmq.md) for the resource model, connection string, client factory,
settings and the gRPC-only limitation of the official client.

## Repository layout

```text
├─ src/                     # the integration packages, one project per folder
├─ tests/                   # unit and container-based integration tests
├─ samples/Nacos/           # runnable AppHost and service
├─ samples/RocketMQ/        # runnable AppHost and service
├─ docs/                    # integration guides and release notes
└─ .github/workflows/       # CI and OIDC publishing
```

## Building and testing

```bash
dotnet restore Lolitacoding.Aspire.slnx
dotnet build Lolitacoding.Aspire.slnx -c Release
dotnet test tests/Lolitacoding.Aspire.Nacos.Tests/Lolitacoding.Aspire.Nacos.Tests.csproj -c Release --no-build
dotnet test tests/Lolitacoding.Aspire.RocketMQ.Tests/Lolitacoding.Aspire.RocketMQ.Tests.csproj -c Release --no-build
dotnet pack Lolitacoding.Aspire.slnx -c Release -o artifacts
```

The unit tests do not need a container runtime. The Nacos and RocketMQ end-to-end tests do; they skip
themselves when Docker or Podman is not reachable:

```bash
dotnet test tests/Lolitacoding.Aspire.Nacos.IntegrationTests/Lolitacoding.Aspire.Nacos.IntegrationTests.csproj -c Release
dotnet test tests/Lolitacoding.Aspire.RocketMQ.IntegrationTests/Lolitacoding.Aspire.RocketMQ.IntegrationTests.csproj -c Release
```

The Nacos test verifies initial configuration loading and hot reload through the sample API. The
RocketMQ tests verify message round trips and an unconsumed message surviving a full restart. CI
requires both container suites to execute before publishing.

To try an integration end to end, run one of the sample AppHosts with Docker running:

```bash
dotnet run --project samples/Nacos/Sample.Nacos.AppHost
dotnet run --project samples/RocketMQ/Sample.RocketMQ.AppHost
```

## Related repositories

* [`lolitacoding/nacos-dotnet`](https://github.com/lolitacoding/nacos-dotnet) — the Nacos client SDK.

## License

Apache-2.0.
