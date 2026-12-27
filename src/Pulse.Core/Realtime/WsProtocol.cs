using System.Text.Json;
using Pulse.Core.Models;

namespace Pulse.Core.Realtime;

public abstract record WsFrame
{
    public sealed record Connected(int HeartbeatSeconds, long LatestSequence) : WsFrame;
    public sealed record Resumed(long ThroughSequence, bool HasMore) : WsFrame;
    public sealed record ResyncRequired(long LatestSequence) : WsFrame;
    public sealed record ServerError(string Code, string Message, bool Retryable) : WsFrame;
    public sealed record Pong(string RequestId) : WsFrame;
    public sealed record Event(
        string Id,
        string Type,
        long Sequence,
        PulseMessage? Message = null,
        string? AggregateId = null,
        string? RawStatus = null) : WsFrame;
    public sealed record Other(string Type) : WsFrame;
}

public static class WsProtocol
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static WsFrame? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch
        {
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!root.TryGetProperty("type", out var typeProp) || typeProp.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var type = typeProp.GetString();
            if (string.IsNullOrEmpty(type))
            {
                return null;
            }

            var hasData = root.TryGetProperty("data", out var dataProp) && dataProp.ValueKind == JsonValueKind.Object;

            switch (type)
            {
                case "server.connected":
                    if (!hasData) return null;
                    if (!TryGetInt(dataProp, "heartbeat_interval_seconds", out var hb)) return null;
                    if (!TryGetLong(dataProp, "latest_sequence", out var latest)) return null;
                    return new WsFrame.Connected(hb, latest);

                case "server.resumed":
                    if (!hasData) return null;
                    if (!TryGetLong(dataProp, "through_sequence", out var through)) return null;
                    var hasMore = TryGetBool(dataProp, "has_more", out var hm) && hm;
                    return new WsFrame.Resumed(through, hasMore);

                case "server.resync_required":
                    if (!hasData) return null;
                    if (!TryGetLong(dataProp, "latest_sequence", out var resyncLatest)) return null;
                    return new WsFrame.ResyncRequired(resyncLatest);

                case "server.error":
                    if (!hasData) return null;
                    var code = GetString(dataProp, "code");
                    if (string.IsNullOrEmpty(code)) return null;
                    var msg = GetString(dataProp, "message") ?? "";
                    var retryable = TryGetBool(dataProp, "retryable", out var r) && r;
                    return new WsFrame.ServerError(code, msg, retryable);

                case "server.pong":
                    var reqId = GetString(root, "request_id") ?? "";
                    return new WsFrame.Pong(reqId);

                default:
                    if (type.StartsWith("server.", StringComparison.Ordinal))
                    {
                        return new WsFrame.Other(type);
                    }

                    var id = GetString(root, "id");
                    if (string.IsNullOrEmpty(id) || !TryGetLong(root, "sequence", out var seq))
                    {
                        return new WsFrame.Other(type);
                    }

                    PulseMessage? embeddedMsg = null;
                    string? rawStatus = null;
                    if (hasData)
                    {
                        if (dataProp.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.Object)
                        {
                            try
                            {
                                embeddedMsg = msgEl.Deserialize<PulseMessage>(JsonOptions);
                            }
                            catch
                            {
                                // Ignore malformed embedded message.
                            }
                        }

                        rawStatus = GetString(dataProp, "status");
                    }

                    string? aggregateId = null;
                    if (root.TryGetProperty("aggregate", out var aggEl) && aggEl.ValueKind == JsonValueKind.Object)
                    {
                        aggregateId = GetString(aggEl, "id");
                    }

                    return new WsFrame.Event(id, type, seq, embeddedMsg, aggregateId, rawStatus);
            }
        }
    }

    public static Uri? BuildWsUri(string baseUrl, string ticket)
    {
        var normalized = baseUrl.Trim().TrimEnd('/');
        string wsBase;
        if (normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            wsBase = "wss://" + normalized["https://".Length..];
        }
        else if (normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            wsBase = "ws://" + normalized["http://".Length..];
        }
        else
        {
            return null;
        }

        var schemeIdx = wsBase.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx < 0 || schemeIdx + 3 >= wsBase.Length)
        {
            return null;
        }

        var full = $"{wsBase}/api/v1/ws?ticket={Uri.EscapeDataString(ticket)}";
        return Uri.TryCreate(full, UriKind.Absolute, out var uri) ? uri : null;
    }

    public static string BuildClientResumeFrame(long afterSequence, string? requestId = null)
    {
        var reqId = requestId ?? Guid.NewGuid().ToString();
        return JsonSerializer.Serialize(new
        {
            type = "client.resume",
            request_id = reqId,
            data = new { after_sequence = afterSequence },
        });
    }

    public static string BuildClientPingFrame(string? requestId = null)
    {
        var reqId = requestId ?? Guid.NewGuid().ToString();
        return JsonSerializer.Serialize(new
        {
            type = "client.ping",
            request_id = reqId,
            data = new { },
        });
    }

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool TryGetInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var prop)) return false;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value)) return true;
        if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out value)) return true;
        return false;
    }

    private static bool TryGetLong(JsonElement obj, string name, out long value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var prop)) return false;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out value)) return true;
        if (prop.ValueKind == JsonValueKind.String && long.TryParse(prop.GetString(), out value)) return true;
        return false;
    }

    private static bool TryGetBool(JsonElement obj, string name, out bool value)
    {
        value = false;
        if (!obj.TryGetProperty(name, out var prop)) return false;
        if (prop.ValueKind == JsonValueKind.True) { value = true; return true; }
        if (prop.ValueKind == JsonValueKind.False) { value = false; return true; }
        if (prop.ValueKind == JsonValueKind.String && bool.TryParse(prop.GetString(), out value)) return true;
        return false;
    }
}
