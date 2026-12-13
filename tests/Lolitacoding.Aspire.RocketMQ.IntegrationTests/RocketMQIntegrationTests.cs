using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Org.Apache.Rocketmq;
using Xunit;

namespace Lolitacoding.Aspire.RocketMQ.IntegrationTests;

/// <summary>
/// End-to-end tests that run against one shared RocketMQ deployment (NameServer, Broker, Proxy and Dashboard) and
/// the sample service that references it.
/// </summary>
/// <remarks>
/// These tests require a running container runtime (Docker or Podman) and a reachable container registry. When no
/// runtime is detected they skip themselves; they are also tagged with <c>Category=Integration</c> so that the unit
/// test run can exclude them with <c>dotnet test --filter "Category!=Integration"</c>.
/// </remarks>
[Collection(RocketMQAppCollectionDefinition.Name)]
[Trait("Category", "Integration")]
public class RocketMQIntegrationTests
{
    private readonly RocketMQAppFixture _fixture;

    /// <summary>
    /// Initializes a new instance of the <see cref="RocketMQIntegrationTests"/> class.
    /// </summary>
    /// <param name="fixture">The shared deployment of the collection.</param>
    public RocketMQIntegrationTests(RocketMQAppFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task RocketMqBecomesHealthyAndTheConnectionStringReachesReferencingServices()
    {
        using var cancellationTokenSource = new CancellationTokenSource(RocketMQAppFixture.StartupTimeout);
        var cancellationToken = cancellationTokenSource.Token;

        var app = await _fixture.GetApplicationAsync(cancellationToken);
        var connectionString = await app.GetConnectionStringAsync("rocketmq", cancellationToken);

        Assert.NotNull(connectionString);
        Assert.StartsWith("NameServer=", connectionString, StringComparison.Ordinal);
        Assert.Contains(";Proxy=", connectionString, StringComparison.Ordinal);

        // WaitFor(rocketmq) guarantees that the service is only started once RocketMQ is healthy, so the injected
        // value must already be available.
        using var client = app.CreateHttpClient("service");
        var injected = await client.GetStringAsync("/", cancellationToken);

        Assert.Contains("NameServer=", injected, StringComparison.Ordinal);
        Assert.Contains(";Proxy=", injected, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HostProcessSendsAndConsumesAMessageThroughTheProxyEndpoint()
    {
        using var cancellationTokenSource = new CancellationTokenSource(RocketMQAppFixture.StartupTimeout);
        var cancellationToken = cancellationTokenSource.Token;

        var app = await _fixture.GetApplicationAsync(cancellationToken);
        var connectionString = await app.GetConnectionStringAsync("rocketmq", cancellationToken);
        Assert.NotNull(connectionString);

        // The AppHost creates the topics with a one-shot container; the consumer cannot be built before the
        // topic exists, because the client fetches its route during Build.
        await app.ResourceNotifications.WaitForResourceAsync(
            "rocketmq-topics",
            [KnownResourceStates.Exited, KnownResourceStates.Finished],
            cancellationToken);

        var proxy = GetSegment(connectionString, "Proxy");
        var topic = "orders";
        var consumerGroup = $"orders-group-{Guid.NewGuid():N}";
        var body = Encoding.UTF8.GetBytes($"hello-{Guid.NewGuid():N}");

        var clientConfig = new ClientConfig.Builder()
            .SetEndpoints(proxy)
            .EnableSsl(false)
            .Build();

        // The consumer subscribes before the message is sent, so a brand new consumer group cannot miss it.
        await using var consumer = await new SimpleConsumer.Builder()
            .SetClientConfig(clientConfig)
            .SetConsumerGroup(consumerGroup)
            .SetAwaitDuration(TimeSpan.FromSeconds(5))
            .SetSubscriptionExpression(new Dictionary<string, FilterExpression>
            {
                [topic] = FilterExpression.SubAll,
            })
            .Build();

        await using var producer = await new Producer.Builder()
            .SetClientConfig(clientConfig)
            .SetTopics([topic])
            .Build();

        var message = new Message.Builder()
            .SetTopic(topic)
            .SetTag("acceptance")
            .SetBody(body)
            .Build();

        // The Proxy can accept connections before the Broker has registered with the NameServer, so the first send
        // is retried. The RocketMQ client also retries internally; the outer loop only makes the test explicit.
        var sent = false;

        for (var attempt = 0; attempt < 10 && !sent; attempt++)
        {
            try
            {
                var receipt = await producer.Send(message);
                Assert.False(string.IsNullOrEmpty(receipt.MessageId), "The send receipt has no message id.");
                sent = true;
            }
            catch (Exception) when (attempt < 9)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }

        Assert.True(sent, "The message could not be sent through the Proxy.");

        MessageView? received = null;

        for (var attempt = 0; attempt < 12 && received is null; attempt++)
        {
            // The Proxy rejects an invisible duration below 10 seconds (response code 40011).
            var messages = await consumer.Receive(16, TimeSpan.FromSeconds(10));
            received = messages.FirstOrDefault(candidate => candidate.Body.AsSpan().SequenceEqual(body));
        }

        Assert.NotNull(received);
        Assert.Equal(topic, received.Topic);

        await consumer.Ack(received);
    }

    [Fact]
    public async Task TheSampleServiceRoundTripsAMessageWithTheClientIntegration()
    {
        using var cancellationTokenSource = new CancellationTokenSource(RocketMQAppFixture.StartupTimeout);
        var cancellationToken = cancellationTokenSource.Token;

        var app = await _fixture.GetApplicationAsync(cancellationToken);

        var request = new
        {
            topic = "roundtrip",
            consumerGroup = $"roundtrip-group-{Guid.NewGuid():N}",
            key = Guid.NewGuid().ToString("N"),
            body = $"payload-{Guid.NewGuid():N}",
        };

        using var client = app.CreateHttpClient("service");
        using var response = await client.PostAsJsonAsync("/messaging/roundtrip", request, cancellationToken);

        Assert.True(
            response.IsSuccessStatusCode,
            $"The service returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(cancellationToken)}");

        var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);

        Assert.Equal(request.body, result.GetProperty("body").GetString());
        Assert.Equal(request.topic, result.GetProperty("topic").GetString());
        Assert.False(string.IsNullOrEmpty(result.GetProperty("sendMessageId").GetString()));
        Assert.False(string.IsNullOrEmpty(result.GetProperty("receiveMessageId").GetString()));
    }

    [Fact]
    public async Task TheSampleServiceExposesTheRocketMqHealthCheck()
    {
        using var cancellationTokenSource = new CancellationTokenSource(RocketMQAppFixture.StartupTimeout);
        var cancellationToken = cancellationTokenSource.Token;

        var app = await _fixture.GetApplicationAsync(cancellationToken);

        using var client = app.CreateHttpClient("service");
        using var response = await client.GetAsync("/health", cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        Assert.True(response.IsSuccessStatusCode, $"The health endpoint returned {(int)response.StatusCode}: {body}");
        Assert.Contains("Healthy", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDashboardServesItsUi()
    {
        using var cancellationTokenSource = new CancellationTokenSource(RocketMQAppFixture.StartupTimeout);
        var cancellationToken = cancellationTokenSource.Token;

        var app = await _fixture.GetApplicationAsync(cancellationToken);
        await app.ResourceNotifications.WaitForResourceAsync(
            "rocketmq-dashboard",
            KnownResourceStates.Running,
            cancellationToken);

        using var client = app.CreateHttpClient("rocketmq-dashboard", RocketMQDashboardResource.HttpEndpointName);

        // The dashboard is a Spring Boot application; the container is "Running" before the UI answers.
        HttpResponseMessage? response = null;

        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                response = await client.GetAsync("/", cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    break;
                }
            }
            catch (HttpRequestException)
            {
                // The port may not be listening yet.
            }

            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
        }

        using (response)
        {
            Assert.NotNull(response);
            Assert.True(response.IsSuccessStatusCode, $"The dashboard returned {(int)response.StatusCode}.");
        }
    }

    private static string GetSegment(string connectionString, string key)
    {
        var segment = connectionString
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(parts => parts.Split('=', 2))
            .FirstOrDefault(parts => parts.Length == 2 && parts[0].Equals(key, StringComparison.OrdinalIgnoreCase));

        Assert.NotNull(segment);

        return segment[1];
    }
}
