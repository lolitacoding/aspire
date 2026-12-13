using Lolitacoding.Aspire.RocketMQ;
using Xunit;

namespace Lolitacoding.Aspire.RocketMQ.Tests;

/// <summary>
/// Unit tests for <see cref="RocketMQConnectionString"/>, the parser that turns the connection string the AppHost
/// injects into the NameServer and Proxy addresses.
/// </summary>
public class RocketMQConnectionStringTests
{
    [Fact]
    public void ParsesBothSegments()
    {
        var connection = RocketMQConnectionString.Parse("NameServer=localhost:9876;Proxy=localhost:8081");

        Assert.Equal("localhost:9876", connection.NameServer);
        Assert.Equal("localhost:8081", connection.Proxy);
    }

    [Fact]
    public void ParsesAConnectionStringWithOnlyTheProxy()
    {
        var connection = RocketMQConnectionString.Parse("Proxy=localhost:8081");

        Assert.Null(connection.NameServer);
        Assert.Equal("localhost:8081", connection.Proxy);
    }

    [Fact]
    public void ParsesAnEmptyConnectionString()
    {
        var connection = RocketMQConnectionString.Parse(string.Empty);

        Assert.Null(connection.NameServer);
        Assert.Null(connection.Proxy);
    }

    [Fact]
    public void IgnoresEmptySegmentsAndSurroundingWhitespace()
    {
        var connection = RocketMQConnectionString.Parse("  NameServer = localhost:9876 ;; Proxy = localhost:8081 ; ");

        Assert.Equal("localhost:9876", connection.NameServer);
        Assert.Equal("localhost:8081", connection.Proxy);
    }

    [Fact]
    public void MatchesTheKeysCaseInsensitively()
    {
        var connection = RocketMQConnectionString.Parse("nameserver=localhost:9876;PROXY=localhost:8081");

        Assert.Equal("localhost:9876", connection.NameServer);
        Assert.Equal("localhost:8081", connection.Proxy);
    }

    [Fact]
    public void LetsTheLastDuplicateWin()
    {
        var connection = RocketMQConnectionString.Parse(
            "Proxy=localhost:8081;Proxy=localhost:8082");

        Assert.Equal("localhost:8082", connection.Proxy);
    }

    [Fact]
    public void RejectsASegmentWithoutAValue()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => RocketMQConnectionString.Parse("NameServer=localhost:9876;Proxy"));

        Assert.Contains("'Proxy'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsASegmentWithAnEmptyKey()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => RocketMQConnectionString.Parse("=localhost:8081"));

        Assert.Contains("key=value", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsUnknownKeys()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => RocketMQConnectionString.Parse("NameServer=localhost:9876;Broker=localhost:10911"));

        Assert.Contains("Broker", exception.Message, StringComparison.Ordinal);
        Assert.Contains("NameServer", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Proxy", exception.Message, StringComparison.Ordinal);
    }
}
