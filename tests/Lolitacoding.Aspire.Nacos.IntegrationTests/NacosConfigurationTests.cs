using System.Net.Http.Json;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Aspire.Hosting.Testing;
using Lolitacoding.Nacos;
using Lolitacoding.Nacos.Client;
using Lolitacoding.Nacos.Config;
using Xunit;

namespace Lolitacoding.Aspire.Nacos.IntegrationTests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class NacosConfigurationCollectionDefinition
{
    public const string Name = "Nacos sample configuration";
}

/// <summary>Exercises the sample's actual configuration provider against the pinned Nacos image.</summary>
[Collection(NacosConfigurationCollectionDefinition.Name)]
[Trait("Category", "Integration")]
public sealed class NacosConfigurationTests
{
    [Fact]
    public async Task Sample_reads_initial_configuration_and_receives_pushed_updates()
    {
        if (!ContainerRuntime.IsAvailable())
        {
            Assert.Skip("No container runtime was detected. Set NACOS_TESTS_ASSUME_CONTAINER_RUNTIME=1 for a custom endpoint.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        CancellationToken cancellationToken = timeout.Token;
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.Sample_Nacos_AppHost>(cancellationToken);
        var nacos = builder.Resources.OfType<ContainerResource>().Single(resource => resource.Name == "nacos");

        // Give this run a fresh server without touching the developer's sample data volume.
        foreach (ContainerMountAnnotation mount in nacos.Annotations.OfType<ContainerMountAnnotation>().ToList())
        {
            nacos.Annotations.Remove(mount);
        }

        DotnetProjectResource service = builder.Resources.OfType<DotnetProjectResource>()
            .Single(resource => resource.Name == "sample-api");
        builder.CreateResourceBuilder(service).WithExplicitStart();

        await using DistributedApplication app = await builder.BuildAsync(cancellationToken);
        await app.StartAsync(cancellationToken);
        await app.ResourceNotifications.WaitForResourceHealthyAsync("nacos", cancellationToken);
        string? connectionString = await app.GetConnectionStringAsync("nacos", cancellationToken);
        Assert.NotNull(connectionString);
        Uri httpEndpoint = app.GetEndpoint("nacos", "http");
        Uri grpcEndpoint = app.GetEndpoint("nacos", "grpc");
        await using NacosClient publisher = NacosClient.Create(new NacosOptions
        {
            ServerAddresses = [connectionString],
            Namespace = "public",
            GrpcPortOffset = grpcEndpoint.Port - httpEndpoint.Port,
        });
        await publisher.ConnectModulesAsync(NacosModules.Config, cancellationToken);
        var key = new NacosConfigKey("sample-api.json", "DEFAULT_GROUP", "public");
        string initial = $"initial-{Guid.NewGuid():N}";
        string updated = $"updated-{Guid.NewGuid():N}";

        await PublishAndWaitAsync(publisher, key, initial, cancellationToken);
        ExecuteCommandResult started = await app.ResourceCommands.ExecuteCommandAsync(
            service, KnownResourceCommands.StartCommand, cancellationToken);
        Assert.True(started.Success, started.Message);
        await app.ResourceNotifications.WaitForResourceAsync("sample-api", KnownResourceStates.Running, cancellationToken);
        using HttpClient http = app.CreateHttpClient("sample-api");
        await WaitForGreetingAsync(http, initial, cancellationToken);

        await PublishAndWaitAsync(publisher, key, updated, cancellationToken);
        await WaitForGreetingAsync(http, updated, cancellationToken);
    }

    private static async Task PublishAndWaitAsync(
        NacosClient publisher,
        NacosConfigKey key,
        string greeting,
        CancellationToken cancellationToken)
    {
        string content = JsonSerializer.Serialize(new { App = new { Greeting = greeting } });
        await publisher.Config.PublishConfigAsync(key, content, "json", ct: cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        while (true)
        {
            NacosConfigResult result = await publisher.Config.GetConfigAsync(key, timeout.Token);
            if (result.Content == content)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), timeout.Token);
        }
    }

    private static async Task WaitForGreetingAsync(HttpClient http, string greeting, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));

        while (true)
        {
            try
            {
                JsonElement response = await http.GetFromJsonAsync<JsonElement>("/", timeout.Token);
                if (response.GetProperty("greeting").GetString() == greeting)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // The resource can be Running before Kestrel opens its HTTP listener.
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), timeout.Token);
        }
    }
}
