# Lolitacoding.Aspire.Hosting.Nacos

Aspire hosting integration for [Nacos](https://nacos.io) 3.x. It adds a Nacos server container to an
[.NET Aspire](https://learn.microsoft.com/dotnet/aspire/) AppHost and exposes a connection string
for the services that reference it.
The package targets .NET 11 and requires Aspire **17.0.1 or later**, with no upper version bound.
Later releases with breaking changes need compatibility checks before upgrading.

```shell
dotnet add package Lolitacoding.Aspire.Hosting.Nacos
```

This is the AppHost half of the Nacos integration. Services consume the injected connection string
with [`Lolitacoding.Aspire.Nacos`](https://www.nuget.org/packages/Lolitacoding.Aspire.Nacos).

## Quick start

```csharp
using Lolitacoding.Aspire.Hosting.Nacos;

IDistributedApplicationBuilder builder = DistributedApplication.CreateBuilder(args);

// Standalone Nacos with authentication disabled and data kept in a named volume.
IResourceBuilder<NacosResource> nacos = builder.AddNacos("nacos")
    .WithDataVolume();

builder.AddDotnetProject("my-api", "../MyApi/MyApi.csproj")
    .WithReference(nacos)   // injects ConnectionStrings__nacos
    .WaitFor(nacos);        // starts only once Nacos reports ready

builder.Build().Run();
```

The resource name (`"nacos"`) is also the connection string name. `WithReference` injects
`ConnectionStrings__nacos` into the referenced project, and `WaitFor` delays the project until the
readiness health check succeeds.

## Configuration

`AddNacos` returns an `IResourceBuilder<NacosResource>`, so the standard Aspire container methods
apply. The package adds these Nacos-specific helpers:

| Method | Effect |
| --- | --- |
| `WithDataVolume(name)` | Persists `/home/nacos/data` in a named volume (auto-named when omitted). |
| `WithDataBindMount(source)` | Persists `/home/nacos/data` in a host directory. |
| `WithAuthentication()` | Sets `NACOS_AUTH_ENABLE=true`. No account exists yet: create the administrator once with `POST /nacos/v3/auth/user/admin?password=...` on the container's main port, as described in the [FAQ](https://github.com/lolitacoding/nacos-dotnet/blob/main/docs/faq.md#how-do-i-authenticate). |

```csharp
builder.AddNacos("nacos")
    .WithDataVolume("nacos-data")
    .WithAuthentication();
```

The image defaults to `docker.io/nacos/nacos-server:v3.2.4`, which is exercised by the container
integration tests. Override the version with the standard Aspire method:

```csharp
builder.AddNacos("nacos").WithImageTag("your-verified-tag");
```

The container image requires a signing key and a server identity from 3.2 on, whether or not
authentication is enabled, and exits without them. `AddNacos` therefore always sets development
values for `NACOS_AUTH_TOKEN`, `NACOS_AUTH_IDENTITY_KEY` and `NACOS_AUTH_IDENTITY_VALUE`; override
them with the standard `WithEnvironment` when the deployment is not a local one.

## Ports

`AddNacos` does not pin host ports. Each endpoint is published on a free port that Aspire picks.
The ports inside the container are fixed:

| Endpoint | Container port | What it is |
| --- | --- | --- |
| `http` | 8848 | Server API; what a Nacos client connects to. |
| `grpc` | 9848 | Client gRPC (main port + 1000 inside the container). |
| `grpc-server` | 9849 | Server-to-server gRPC (main port + 1001). |
| `console` | 8080 | Web console. |

A Nacos client normally derives the gRPC port by adding `1000` to the main port, which is wrong once
the two are published independently. The resource therefore also injects `NACOS_PORT` and
`NACOS_GRPCPORT`; `AddNacosClient` in
[`Lolitacoding.Aspire.Nacos`](https://www.nuget.org/packages/Lolitacoding.Aspire.Nacos) sets
`NacosOptions.GrpcPortOffset` to the difference between them.
The client integration requires `Lolitacoding.Nacos` **0.3.0 or later**. Its independent
`IConfiguration` source accepts the same offset through `source.Client.GrpcPortOffset`; see the
[configuration example](https://github.com/lolitacoding/aspire/blob/main/docs/nacos.md#2-consume-the-connection-string).
Both clients support independently assigned host ports when configured this way.

A client that reads only the connection string has to be told the offset. Either configure
`NacosOptions.GrpcPortOffset` explicitly, or pin the ports at a known distance:

```csharp
// 18848 / 19848 / 19849; the console still gets a free port.
builder.AddNacos(
    "nacos",
    httpPort: 18848,
    grpcPort: 19848,
    grpcServerPort: 19849);
```

Each port can also be set after `AddNacos` with `WithHttpPort`, `WithGrpcPort`,
`WithGrpcServerPort` and `WithConsolePort`.

The console is a separate application in Nacos 3.x, listening on container port `8080`; its host
port is independent of the API, so the dashboard's `console` link is the one that opens the UI. The
`http` link points at the API root, which answers 404 by design.

## Documentation

- [Nacos integration guide](https://github.com/lolitacoding/aspire/blob/main/docs/nacos.md)
- [Repository](https://github.com/lolitacoding/aspire)
- [`Lolitacoding.Nacos`](https://github.com/lolitacoding/nacos-dotnet) — the Nacos client SDK.

## License

[Apache-2.0](https://github.com/lolitacoding/aspire/blob/main/LICENSE).
