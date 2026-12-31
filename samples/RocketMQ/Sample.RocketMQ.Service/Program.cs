using System.Text;
using Lolitacoding.Aspire.RocketMQ;
using Org.Apache.Rocketmq;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Log to the console only; the sample is meant to be run interactively.
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole();

// Reads ConnectionStrings:rocketmq, which the AppHost injects through WithReference.
builder.AddRocketMQClient("rocketmq");
builder.Services.AddSingleton<SampleMessageProducer>();
builder.Services.AddHostedService(services => services.GetRequiredService<SampleMessageProducer>());

WebApplication app = builder.Build();

app.MapGet("/", (IConfiguration configuration) => Results.Json(new
{
    service = "sample-api",
    connectionString = configuration.GetConnectionString("rocketmq"),
}));

// The hosted service creates one producer before the API starts accepting requests. Reuse its
// connections and route cache across requests; the sample AppHost creates 'sample-topic' first.
app.MapPost("/messages", async (
    SendMessageRequest request,
    SampleMessageProducer producer) =>
{
    ISendReceipt receipt = await producer.SendAsync(request);

    return Results.Ok(new { receipt.MessageId, request.Topic, request.Body });
});

app.MapHealthChecks("/health");

await app.RunAsync();

// The default topic is the one the AppHost creates before the service starts.
internal sealed record SendMessageRequest(string Body, string Topic = "sample-topic");

internal sealed class SampleMessageProducer(IRocketMQClientFactory factory) : IHostedService
{
    private Producer? _producer;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _producer = await factory.CreateProducerAsync(producerBuilder => producerBuilder.SetTopics(["sample-topic"]));
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_producer is not null)
        {
            await factory.ReleaseClientAsync(_producer).AsTask().WaitAsync(cancellationToken);
        }
    }

    internal async Task<ISendReceipt> SendAsync(SendMessageRequest request)
    {
        var producer = _producer ?? throw new InvalidOperationException("The message producer has not started.");
        return await producer.Send(new Message.Builder()
            .SetTopic(request.Topic)
            .SetTag("sample")
            .SetBody(Encoding.UTF8.GetBytes(request.Body))
            .Build());
    }
}
