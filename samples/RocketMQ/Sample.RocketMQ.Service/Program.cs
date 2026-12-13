using System.Text;
using Lolitacoding.Aspire.RocketMQ;
using Org.Apache.Rocketmq;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Log to the console only; the sample is meant to be run interactively.
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole();

// Reads ConnectionStrings:rocketmq, which the AppHost injects through WithReference.
builder.AddRocketMQClient("rocketmq");

WebApplication app = builder.Build();

app.MapGet("/", (IConfiguration configuration) => Results.Json(new
{
    service = "sample-api",
    connectionString = configuration.GetConnectionString("rocketmq"),
}));

// Sends one message with the client factory. In a real application the producer is created once and
// reused; it is created per request here so the sample stays short. The topic must already exist:
// RocketMQ's gRPC clients do not auto-create topics, and the sample AppHost creates 'sample-topic'.
app.MapPost("/messages", async (
    SendMessageRequest request,
    IRocketMQClientFactory factory) =>
{
    await using Producer producer = await factory.CreateProducerAsync(
        producerBuilder => producerBuilder.SetTopics([request.Topic]));

    ISendReceipt receipt = await producer.Send(
        new Message.Builder()
            .SetTopic(request.Topic)
            .SetTag("sample")
            .SetBody(Encoding.UTF8.GetBytes(request.Body))
            .Build());

    return Results.Ok(new { receipt.MessageId, request.Topic, request.Body });
});

app.MapHealthChecks("/health");

await app.RunAsync();

// The default topic is the one the AppHost creates before the service starts.
internal sealed record SendMessageRequest(string Body, string Topic = "sample-topic");
