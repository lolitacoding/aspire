# Lolitacoding.Aspire.Nacos

Aspire client integration for [Nacos](https://nacos.io) 3.x. It registers the Nacos clients from
the connection string that an [.NET Aspire](https://learn.microsoft.com/dotnet/aspire/) hosting
resource injects.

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

- `NacosClient`, the shared client that owns the connection.
- `INacosConfigClient`, `INacosNamingClient`, `INacosLockClient` and `INacosAIClient`, each resolving
  to the corresponding client held by the shared `NacosClient`.
- An `IHostedService` that connects the shared client on startup and disposes it on shutdown.

It does not install Nacos as an `IConfiguration` source or register the instance automatically.
Add those separately, reusing the same address:

```csharp
using Lolitacoding.Nacos.AspNetCore;
using Lolitacoding.Nacos.Extensions.Configuration;

string serverAddress = builder.Configuration.GetConnectionString("nacos")!;

builder.AddNacosClient();
builder.Configuration.AddNacosConfiguration(options =>
{
    options.ServerAddresses = [serverAddress];
    options.DataIds = ["my-api.json"];
    options.Optional = true;
});
builder.Services.AddNacosServiceRegistration(options => options.ServiceName = "my-api");
```

## Documentation

- [Nacos integration guide](https://github.com/lolitacoding/aspire/blob/main/docs/nacos.md)
- [`Lolitacoding.Nacos`](https://github.com/lolitacoding/nacos-dotnet) — the Nacos client SDK and its
  configuration, discovery, locking and AI features.
- [Repository](https://github.com/lolitacoding/aspire)

## License

[Apache-2.0](https://github.com/lolitacoding/aspire/blob/main/LICENSE).
