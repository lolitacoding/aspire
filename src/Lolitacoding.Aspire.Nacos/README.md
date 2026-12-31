# Lolitacoding.Aspire.Nacos

Aspire client integration for [Nacos](https://nacos.io) 3.x. It registers the Nacos clients from
the connection string that an [.NET Aspire](https://learn.microsoft.com/dotnet/aspire/) hosting
resource injects.
It targets .NET 11 and requires **Lolitacoding.Nacos 0.3.0 or later**. Dependencies declare minimum
versions without upper bounds. A future release with breaking changes still needs compatibility
checks before upgrading.

```shell
dotnet add package Lolitacoding.Aspire.Nacos
```

This package is used by services. The AppHost adds the Nacos server with
[`Lolitacoding.Aspire.Hosting.Nacos`](https://www.nuget.org/packages/Lolitacoding.Aspire.Hosting.Nacos)
and hands the connection string to the service with `WithReference(...)`.

## Quick start

```csharp
using Lolitacoding.Aspire.Nacos;

builder.AddNacosClient();
```

`AddNacosClient` reads `ConnectionStrings:nacos`, applies it to `NacosOptions.ServerAddresses`, then
runs the optional delegate so it can override any value:

```csharp
builder.AddNacosClient(configure: options => options.Optional = true);
```

It also reads the `NACOS_PORT` and `NACOS_GRPCPORT` connection properties that the hosting resource
injects and sets `NacosOptions.GrpcPortOffset` to their difference, because Aspire publishes each
container port on its own host port. When those properties are absent the default offset of `1000`
is kept, so a plain connection string still works.

The method throws `InvalidOperationException` at startup when the connection string is missing, so
a forgotten `WithReference` fails immediately rather than at the first request.

Pass a different `connectionName` when the AppHost adds the resource under another name (the
default is `"nacos"`):

```csharp
builder.AddNacosClient(
    connectionName: "nacos",
    configure: options =>
    {
        options.Namespace = "public";
        options.Optional = true;
    });
```

## Registration

`AddNacosClient` registers the shared client and every feature client, enough to read configuration
and discover services in code:

- `NacosClient`, the shared client that owns the module connections.
- `INacosConfigClient`, `INacosNamingClient`, `INacosLockClient` and `INacosAIClient`, each resolving
  to the corresponding client held by the shared `NacosClient`.

Modules connect on first use in SDK 0.3.0. DI owns and disposes the shared client. To connect
particular modules during startup, select them explicitly with the SDK's hosted service:

```csharp
using Lolitacoding.Nacos;
using Lolitacoding.Nacos.Extensions.DependencyInjection;

builder.Services.AddNacosHostedService(NacosModules.Config | NacosModules.Naming);
builder.Services.AddHealthChecks().AddNacosHealthCheck(NacosModules.Naming);
```

The health check reads local state for the required modules of the DI client. In SDK 0.3.0 these
DI extensions are supplied by the main `Lolitacoding.Nacos` package under the retained
`Lolitacoding.Nacos.Extensions.DependencyInjection` namespace. Remove the old standalone DI package
reference and rebuild consumers when upgrading.

`AddNacosClient` does not install Nacos as an `IConfiguration` source or register the instance
automatically. Add `Lolitacoding.Nacos.Extensions.Configuration` and `Lolitacoding.Nacos.AspNetCore`,
version 0.3.0 or later, for those adapters. The configuration source owns a separate Config-only
client. Its connection settings are under `Client` and do not inherit `AddNacosClient`'s computed
offset, so configure it from the same injected ports:

```csharp
using Lolitacoding.Nacos.AspNetCore;
using Lolitacoding.Nacos.Extensions.Configuration;

string serverAddress = builder.Configuration.GetConnectionString("nacos")!;
int? grpcPortOffset =
    int.TryParse(builder.Configuration["NACOS_PORT"], out int httpPort) &&
    int.TryParse(builder.Configuration["NACOS_GRPCPORT"], out int grpcPort)
        ? grpcPort - httpPort
        : null;

builder.AddNacosClient();
builder.AddNacosConfiguration(source =>
{
    source.Client.ServerAddresses = [serverAddress];
    source.Client.Optional = true;
    if (grpcPortOffset is int offset)
    {
        source.Client.GrpcPortOffset = offset;
    }
    source.DataIds = ["my-api.json"];
});
builder.Services.AddNacosServiceRegistration(options => options.ServiceName = "my-api");
```

This example uses the default resource name, `nacos`; use the matching connection property prefix
for another name. Without injected ports the source keeps the default offset of `1000`. Both the
DI client and the configuration source support independently assigned host ports. Automatic
service registration activates Naming. The configuration source activates its own Config client,
whose status is independent of a health check on the DI client.

## Documentation

- [Nacos integration guide](https://github.com/lolitacoding/aspire/blob/main/docs/nacos.md)
- [`Lolitacoding.Nacos`](https://github.com/lolitacoding/nacos-dotnet) — the Nacos client SDK and its
  configuration, discovery, locking and AI features.
- [Repository](https://github.com/lolitacoding/aspire)

## License

[Apache-2.0](https://github.com/lolitacoding/aspire/blob/main/LICENSE).
