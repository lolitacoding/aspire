// Service used by the integration tests. It reports the injected connection string and round-trips a message
// through RocketMQ with the client integration, which is how the tests assert that AddRocketMQClient and the
// connection string that the AppHost injects work end to end.
using System.Text;
using Lolitacoding.Aspire.RocketMQ;
using Org.Apache.Rocketmq;

var builder = WebApplication.CreateBuilder(args);

builder.AddRocketMQClient("rocketmq");

var app = builder.Build();

app.MapGet("/", (IConfiguration configuration) => Results.Json(new
{
    ConnectionString = configuration.GetConnectionString("rocketmq"),
}));

// Exercises the health check that AddRocketMQClient registers: it probes the Proxy endpoint over TCP.
app.MapHealthChecks("/health");

app.MapPost("/messaging/roundtrip", async (
    RoundTripRequest request,
    IRocketMQClientFactory factory,
    CancellationToken cancellationToken) =>
{
    // The consumer subscribes before the message is sent so that a brand new consumer group cannot miss it.
    var consumer = await factory.CreateSimpleConsumerAsync(consumerBuilder => consumerBuilder
        .SetConsumerGroup(request.ConsumerGroup)
        .SetAwaitDuration(TimeSpan.FromSeconds(5))
        .SetSubscriptionExpression(new Dictionary<string, FilterExpression>
        {
            [request.Topic] = FilterExpression.SubAll,
        }));

    try
    {
        var producer = await factory.CreateProducerAsync(
            producerBuilder => producerBuilder.SetTopics([request.Topic]));
        try
        {
            var body = Encoding.UTF8.GetBytes(request.Body);
            var receipt = await producer.Send(new Message.Builder()
                .SetTopic(request.Topic)
                .SetTag("roundtrip")
                .SetKeys([request.Key])
                .SetBody(body)
                .Build());

            for (var attempt = 0; attempt < 12; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // The Proxy rejects an invisible duration below 10 seconds (response code 40011).
                var messages = await consumer.Receive(16, TimeSpan.FromSeconds(10));
                var received = messages.FirstOrDefault(message => message.Body.AsSpan().SequenceEqual(body));

                if (received is not null)
                {
                    await consumer.Ack(received);
                    return Results.Ok(new RoundTripResult(
                        receipt.MessageId,
                        received.MessageId,
                        received.Topic,
                        Encoding.UTF8.GetString(received.Body)));
                }
            }

            return Results.Problem($"The message '{request.Body}' was not received within the timeout.");
        }
        finally
        {
            await factory.ReleaseClientAsync(producer);
        }
    }
    finally
    {
        await factory.ReleaseClientAsync(consumer);
    }
});

app.Run();

internal sealed record RoundTripRequest(string Topic, string ConsumerGroup, string Key, string Body);

internal sealed record RoundTripResult(string SendMessageId, string ReceiveMessageId, string Topic, string Body);
