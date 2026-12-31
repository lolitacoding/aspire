using System.Text.Json;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Lolitacoding.Aspire.Hosting.Nacos;

/// <summary>Checks the Nacos readiness result, including failures returned with HTTP 200.</summary>
internal sealed class NacosHealthCheck(NacosResource resource, IHttpClientFactory httpClientFactory) : IHealthCheck
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        // Resolving an unallocated EndpointReference waits for allocation, potentially forever.
        EndpointAnnotation? endpoint = resource.Annotations.OfType<EndpointAnnotation>()
            .SingleOrDefault(annotation => annotation.Name == NacosResource.HttpEndpointName);
        if (endpoint?.AllocatedEndpoint is null)
        {
            return HealthCheckResult.Unhealthy("The Nacos HTTP endpoint is not allocated yet.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);

        try
        {
            string? address = await resource.HttpEndpoint.Property(EndpointProperty.Url)
                .GetValueAsync(timeout.Token).ConfigureAwait(false);
            var uri = new Uri(new Uri(address!, UriKind.Absolute), NacosBuilderExtensions.ReadinessPath);
            using HttpClient httpClient = httpClientFactory.CreateClient($"{resource.Name}-health");
            using HttpResponseMessage response = await httpClient.GetAsync(uri, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using JsonDocument document = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
            JsonElement root = document.RootElement;

            // Nacos reports module startup failures as {code:30000,...} with HTTP 200.
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("code", out JsonElement code)
                && code.ValueKind == JsonValueKind.Number
                && code.TryGetInt32(out int value) && value == 0
                && root.TryGetProperty("data", out JsonElement data)
                && data.ValueKind == JsonValueKind.String
                && data.GetString() == "ok")
            {
                return HealthCheckResult.Healthy("Nacos reports that its modules are ready.");
            }

            return HealthCheckResult.Unhealthy("Nacos has not reported a successful readiness result.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("The Nacos readiness probe failed.", exception);
        }
    }
}
