using Pulse.Core.Realtime;
using Xunit;

namespace Pulse.Core.Tests;

public sealed class WsProtocolTests
{
    [Fact]
    public void Parse_ConnectedFrame_ExtractsHeartbeatAndSequence()
    {
        const string json = """
        {"type":"server.connected","data":{"heartbeat_interval_seconds":30,"latest_sequence":36287}}
        """;

        var frame = WsProtocol.Parse(json);
        var connected = Assert.IsType<WsFrame.Connected>(frame);
        Assert.Equal(30, connected.HeartbeatSeconds);
        Assert.Equal(36287, connected.LatestSequence);
    }

    [Fact]
    public void Parse_MessageCreatedEvent_ExtractsEmbeddedMessage()
    {
        const string json = """
        {
          "id": "evt-1",
          "type": "message.created",
          "sequence": 36288,
          "aggregate": { "type": "message", "id": "msg-1" },
          "data": {
            "message": {
              "id": "msg-1",
              "title": "106831321051384",
              "body": "【测试】您的验证码为：601910",
              "channel": "imessage",
              "priority": "high",
              "status": "unread",
              "created_at": "2026-12-27T10:14:09Z"
            }
          }
        }
        """;

        var frame = WsProtocol.Parse(json);
        var ev = Assert.IsType<WsFrame.Event>(frame);
        Assert.Equal("message.created", ev.Type);
        Assert.Equal(36288, ev.Sequence);
        Assert.Equal("msg-1", ev.AggregateId);
        Assert.NotNull(ev.Message);
        Assert.Equal("imessage", ev.Message!.Channel);
        Assert.Equal("high", ev.Message.Priority);
    }

    [Fact]
    public void Parse_ResyncRequired_ExtractsLatestSequence()
    {
        const string json = """
        {"type":"server.resync_required","data":{"latest_sequence":999}}
        """;

        var frame = WsProtocol.Parse(json);
        var resync = Assert.IsType<WsFrame.ResyncRequired>(frame);
        Assert.Equal(999, resync.LatestSequence);
    }

    [Theory]
    [InlineData("https://pulse.example.com:8443/", "tk_abc", "wss://pulse.example.com:8443/api/v1/ws?ticket=tk_abc")]
    [InlineData("http://localhost:8080", "tk_123", "ws://localhost:8080/api/v1/ws?ticket=tk_123")]
    public void BuildWsUri_ValidBaseUrl_ProducesExpectedWssOrWsUri(string baseUrl, string ticket, string expected)
    {
        var uri = WsProtocol.BuildWsUri(baseUrl, ticket);
        Assert.NotNull(uri);
        Assert.Equal(expected, uri!.ToString());
    }
}
