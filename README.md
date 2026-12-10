# Lolitacoding Aspire integrations

[.NET Aspire](https://learn.microsoft.com/dotnet/aspire/) integrations maintained by Lolitacoding.
Each integration lives in its own folder, ships one or more packages, and has its own guide.

This repository targets **.NET 11** and **Aspire 17**.

## Integrations

| Integration | Packages | Guide |
| --- | --- | --- |
| Nacos | `Lolitacoding.Aspire.Hosting.Nacos`<br>`Lolitacoding.Aspire.Nacos` | [docs/nacos.md](docs/nacos.md) |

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

See [docs/nacos.md](docs/nacos.md) for ports, persistence, authentication and how the client derives
the gRPC port offset from the values the hosting resource injects.

## Repository layout

```text
├─ src/Nacos/                 # the Nacos integration packages
├─ tests/                     # unit tests
├─ samples/Nacos/             # runnable AppHost and service
├─ docs/                      # integration guides and release notes
└─ .github/workflows/         # CI and OIDC publishing
```

## Building and testing

```bash
dotnet restore Lolitacoding.Aspire.slnx
dotnet build Lolitacoding.Aspire.slnx -c Release
dotnet test tests/Lolitacoding.Aspire.Nacos.Tests/Lolitacoding.Aspire.Nacos.Tests.csproj -c Release --no-build
dotnet pack Lolitacoding.Aspire.slnx -c Release -o artifacts
```

The unit tests do not need a container runtime. To try the integration end to end, run the sample
AppHost with Docker running:

```bash
dotnet run --project samples/Nacos/Sample.Nacos.AppHost
```

## Related repositories

* [`lolitacoding/nacos-dotnet`](https://github.com/lolitacoding/nacos-dotnet) — the Nacos client SDK.

## License

Apache-2.0.
