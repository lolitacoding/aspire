using System.Buffers;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text.Json;

namespace Lolitacoding.Aspire.Hosting.RocketMQ;

/// <summary>Queries Broker registration through the NameServer's RocketMQ remoting endpoint.</summary>
internal static class RocketMQNameServerProbe
{
    // GET_BROKER_CLUSTER_INFO is a read-only NameServer operation. RocketMQ remoting encodes a frame as
    // a big-endian length, a header length/serialization marker, the JSON header, then the JSON body.
    private static readonly byte[] RequestHeader =
        "{\"code\":106,\"language\":\"JAVA\",\"version\":0,\"opaque\":1,\"flag\":0,\"serializeTypeCurrentRPC\":\"JSON\"}"u8.ToArray();
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(3);
    private const int MaximumFrameLength = 1024 * 1024;

    internal static async Task CheckBrokerRegistrationAsync(string host, int port, CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(RequestTimeout);
        var token = timeoutSource.Token;

        using var client = new TcpClient();
        await client.ConnectAsync(host, port, token).ConfigureAwait(false);
        var stream = client.GetStream();

        var request = new byte[8 + RequestHeader.Length];
        BinaryPrimitives.WriteInt32BigEndian(request, 4 + RequestHeader.Length);
        BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(4), RequestHeader.Length);
        RequestHeader.CopyTo(request.AsSpan(8));
        await stream.WriteAsync(request, token).ConfigureAwait(false);

        var lengthBuffer = new byte[4];
        await stream.ReadExactlyAsync(lengthBuffer, token).ConfigureAwait(false);
        var frameLength = BinaryPrimitives.ReadInt32BigEndian(lengthBuffer);
        if (frameLength is < 5 or > MaximumFrameLength)
        {
            throw new InvalidOperationException("The NameServer returned an invalid RocketMQ remoting frame length.");
        }

        var frame = new byte[frameLength];
        await stream.ReadExactlyAsync(frame, token).ConfigureAwait(false);
        ValidateResponse(frame);
    }

    internal static void ValidateResponse(ReadOnlyMemory<byte> frame)
    {
        if (frame.Length < 5)
        {
            throw new InvalidOperationException("The NameServer returned an incomplete RocketMQ remoting response.");
        }

        var headerMarker = BinaryPrimitives.ReadInt32BigEndian(frame.Span);
        var headerLength = headerMarker & 0x00ffffff;
        if ((headerMarker >>> 24) != 0 || headerLength < 1 || headerLength >= frame.Length - 4)
        {
            throw new InvalidOperationException("The NameServer returned an invalid JSON remoting header.");
        }

        using var header = JsonDocument.Parse(frame.Slice(4, headerLength));
        if (!header.RootElement.TryGetProperty("code", out var code) || !code.TryGetInt32(out var responseCode) || responseCode != 0 ||
            !header.RootElement.TryGetProperty("opaque", out var opaque) || !opaque.TryGetInt32(out var requestId) || requestId != 1)
        {
            throw new InvalidOperationException("The NameServer rejected the Broker registration query.");
        }

        // RocketMQ's FastJSON serializer writes Map<Long, string> keys without quotes (for example
        // brokerAddrs:{0:"host:10911"}). Normalize only those property tokens, never text inside a string.
        using var body = JsonDocument.Parse(QuoteNumericPropertyNames(frame.Span[(4 + headerLength)..]));
        if (body.RootElement.TryGetProperty("brokerAddrTable", out var brokers) && brokers.ValueKind == JsonValueKind.Object)
        {
            foreach (var broker in brokers.EnumerateObject())
            {
                if (broker.Value.TryGetProperty("brokerAddrs", out var addresses) && addresses.ValueKind == JsonValueKind.Object &&
                    addresses.EnumerateObject().Any(address => address.Value.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(address.Value.GetString())))
                {
                    return;
                }
            }
        }

        throw new InvalidOperationException("No Broker is registered with the RocketMQ NameServer.");
    }

    private static byte[] QuoteNumericPropertyNames(ReadOnlySpan<byte> body)
    {
        var output = new ArrayBufferWriter<byte>(body.Length);
        var inString = false;
        var escaped = false;
        byte previousToken = 0;
        for (var index = 0; index < body.Length; index++)
        {
            var value = body[index];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (value == (byte)'\\')
                {
                    escaped = true;
                }
                else if (value == (byte)'"')
                {
                    inString = false;
                }
            }
            else if (value == (byte)'"')
            {
                inString = true;
                previousToken = value;
            }
            else
            {
                if ((previousToken is (byte)'{' or (byte)',') && (value is >= (byte)'0' and <= (byte)'9' or (byte)'-'))
                {
                    var firstDigit = index + (value == (byte)'-' ? 1 : 0);
                    var end = firstDigit;
                    while (end < body.Length && body[end] is >= (byte)'0' and <= (byte)'9')
                    {
                        end++;
                    }

                    var colon = end;
                    while (colon < body.Length && body[colon] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t')
                    {
                        colon++;
                    }

                    if (end > firstDigit && colon < body.Length && body[colon] == (byte)':')
                    {
                        output.Write("\""u8);
                        output.Write(body[index..end]);
                        output.Write("\""u8);
                        previousToken = (byte)'"';
                        index = end - 1;
                        continue;
                    }
                }

                if (value is not ((byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t'))
                {
                    previousToken = value;
                }
            }

            output.Write(body.Slice(index, 1));
        }

        return output.WrittenSpan.ToArray();
    }
}
