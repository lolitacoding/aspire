using System.Net;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Lolitacoding.Aspire.Hosting.Nacos;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Lolitacoding.Aspire.Nacos.Tests;

public sealed class NacosHealthCheckTests
{
    [Fact]
    public async Task Reports_healthy_only_when_the_readiness_body_succeeds()
    {
        using var handler = new ReadinessHandler(HttpStatusCode.OK, "{\"code\":0,\"data\":\"ok\"}");

        HealthCheckResult result = await CreateCheck(handler).CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        result.Status.ShouldBe(HealthStatus.Healthy);
        handler.RequestUri!.AbsolutePath.ShouldBe(NacosBuilderExtensions.ReadinessPath);
    }

    [Theory]
    [InlineData("{\"code\":30000,\"message\":\"naming not in readiness\"}")]
    [InlineData("{\"code\":0,\"data\":\"starting\"}")]
    [InlineData("{\"code\":\"0\",\"data\":\"ok\"}")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("not json")]
    public async Task Reports_unhealthy_for_http_200_without_a_ready_result(string body)
    {
        using var handler = new ReadinessHandler(HttpStatusCode.OK, body);

        HealthCheckResult result = await CreateCheck(handler).CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        result.Status.ShouldBe(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task Reports_unhealthy_for_an_unsuccessful_http_status()
    {
        using var handler = new ReadinessHandler(HttpStatusCode.ServiceUnavailable, "{\"code\":0,\"data\":\"ok\"}");

        HealthCheckResult result = await CreateCheck(handler).CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        result.Status.ShouldBe(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task Does_not_wait_for_an_unallocated_endpoint()
    {
        NacosResource resource = DistributedApplication.CreateBuilder().AddNacos("nacos").Resource;
        using var factory = new TestHttpClientFactory(new ReadinessHandler(HttpStatusCode.OK, "{}"));
        var check = new NacosHealthCheck(resource, factory);

        HealthCheckResult result = await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

        result.Status.ShouldBe(HealthStatus.Unhealthy);
        result.Description!.ShouldContain("not allocated");
    }

    [Fact]
    public async Task Preserves_caller_cancellation()
    {
        using var handler = new ReadinessHandler(HttpStatusCode.OK, "{}");
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(
            () => CreateCheck(handler).CheckHealthAsync(new HealthCheckContext(), cancellation.Token));
    }

    private static NacosHealthCheck CreateCheck(ReadinessHandler handler)
    {
        NacosResource resource = DistributedApplication.CreateBuilder().AddNacos("nacos").Resource;
        EndpointAnnotation endpoint = resource.Annotations.OfType<EndpointAnnotation>()
            .Single(annotation => annotation.Name == "http");
        endpoint.AllocatedEndpoint = new AllocatedEndpoint(endpoint, "localhost", 18848, "localhost");
        return new NacosHealthCheck(resource, new TestHttpClientFactory(handler));
    }

    private sealed class TestHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory, IDisposable
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);

        public void Dispose() => handler.Dispose();
    }

    private sealed class ReadinessHandler(HttpStatusCode statusCode, string body) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(statusCode) { Content = new StringContent(body) });
        }
    }
}
