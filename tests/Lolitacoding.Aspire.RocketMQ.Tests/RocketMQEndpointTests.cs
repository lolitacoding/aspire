using Lolitacoding.Aspire.RocketMQ;
using Xunit;

namespace Lolitacoding.Aspire.RocketMQ.Tests;

/// <summary>
/// Unit tests for <see cref="RocketMQEndpoint"/>, which splits the <c>host:port</c> addresses of a connection
/// string into the form the RocketMQ client and the health check consume.
/// </summary>
public class RocketMQEndpointTests
{
    [Theory]
    [InlineData("localhost:8081", "localhost", 8081)]
    [InlineData("127.0.0.1:8081", "127.0.0.1", 8081)]
    [InlineData("rocketmq-proxy:8081", "rocketmq-proxy", 8081)]
    [InlineData("[::1]:8081", "::1", 8081)]
    [InlineData("[2001:db8::1]:8081", "2001:db8::1", 8081)]
    [InlineData("host.docker.internal:65535", "host.docker.internal", 65535)]
    [InlineData("localhost:1", "localhost", 1)]
    public void SplitsHostAndPortAddresses(string address, string expectedHost, int expectedPort)
    {
        var (host, port) = RocketMQEndpoint.SplitHostAndPort(address, "rocketmq");

        Assert.Equal(expectedHost, host);
        Assert.Equal(expectedPort, port);
    }

    [Theory]
    [InlineData("http://localhost:8081", "localhost")]
    [InlineData("http://localhost:8081/", "localhost")]
    [InlineData("HTTPS://localhost:8081", "localhost")]
    [InlineData("https://[::1]:8081", "::1")]
    public void RemovesAnHttpScheme(string address, string expectedHost)
    {
        var (host, port) = RocketMQEndpoint.SplitHostAndPort(address, "rocketmq");

        Assert.Equal(expectedHost, host);
        Assert.Equal(8081, port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("localhost")]
    [InlineData("localhost:")]
    [InlineData("localhost:http")]
    [InlineData("localhost:0")]
    [InlineData("localhost:65536")]
    [InlineData(":8081")]
    [InlineData("https://proxy:443/path")]
    public void RejectsAddressesThatAreNotHostAndPortPairs(string address)
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => RocketMQEndpoint.SplitHostAndPort(address, "rocketmq"));

        Assert.Contains(address, exception.Message, StringComparison.Ordinal);
        Assert.Contains("rocketmq", exception.Message, StringComparison.Ordinal);
    }
}
