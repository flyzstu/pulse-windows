using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Pulse.Core.Models;

public sealed record ErrorDetail(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("request_id")] string? RequestId = null);

public sealed record ErrorEnvelope(
    [property: JsonPropertyName("error")] ErrorDetail? Error);

public sealed record AuthInfo(
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("login_url")] string LoginUrl = "");

public sealed record AuthInfoEnvelope(
    [property: JsonPropertyName("data")] AuthInfo Data);

public sealed record HandoffRequest(
    [property: JsonPropertyName("code")] string Code);

public sealed record HandoffData(
    [property: JsonPropertyName("session")] string Session);

public sealed record HandoffEnvelope(
    [property: JsonPropertyName("data")] HandoffData Data);

public sealed record SessionInfo(
    [property: JsonPropertyName("authenticated")] bool Authenticated = false,
    [property: JsonPropertyName("mode")] string? Mode = null);

public sealed record SessionEnvelope(
    [property: JsonPropertyName("data")] SessionInfo Data);

public sealed record SourceSummary(
    [property: JsonPropertyName("id")] string Id = "",
    [property: JsonPropertyName("name")] string Name = "");

public sealed record PulseMessage(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("body")] string? Body = null,
    [property: JsonPropertyName("source")] SourceSummary? Source = null,
    [property: JsonPropertyName("channel")] string Channel = "",
    [property: JsonPropertyName("priority")] string Priority = "normal",
    [property: JsonPropertyName("status")] string Status = "unread",
    [property: JsonPropertyName("starred")] bool Starred = false,
    [property: JsonPropertyName("dedup_key")] string? DedupKey = null,
    [property: JsonPropertyName("tags")] IReadOnlyList<string>? Tags = null,
    [property: JsonPropertyName("reply_count")] long ReplyCount = 0,
    [property: JsonPropertyName("payload")] JsonObject? Payload = null,
    [property: JsonPropertyName("created_at")] string CreatedAt = "",
    [property: JsonPropertyName("read_at")] string? ReadAt = null,
    [property: JsonPropertyName("archived_at")] string? ArchivedAt = null)
{
    public DateTimeOffset? CreatedAtUtc =>
        DateTimeOffset.TryParse(CreatedAt, out var dt) ? dt.ToUniversalTime() : null;
}

public sealed record MessageEnvelope(
    [property: JsonPropertyName("data")] PulseMessage Data);

public sealed record PageMeta(
    [property: JsonPropertyName("has_more")] bool HasMore = false,
    [property: JsonPropertyName("next_cursor")] string? NextCursor = null);

public sealed record MessageListEnvelope(
    [property: JsonPropertyName("data")] List<PulseMessage> Data,
    [property: JsonPropertyName("meta")] PageMeta? Meta = null);

public sealed record MessagePage(
    IReadOnlyList<PulseMessage> Messages,
    bool HasMore,
    string? NextCursor);

public sealed record UpdateMessageRequest(
    [property: JsonPropertyName("status")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Status = null,
    [property: JsonPropertyName("starred")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    bool? Starred = null);

public sealed record TagSummary(
    [property: JsonPropertyName("tag")] string Tag,
    [property: JsonPropertyName("total")] long Total = 0,
    [property: JsonPropertyName("unread")] long Unread = 0);

public sealed record TagListEnvelope(
    [property: JsonPropertyName("data")] List<TagSummary> Data);

public sealed record MarkAllReadRequest(
    [property: JsonPropertyName("channel")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Channel = null,
    [property: JsonPropertyName("priority")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Priority = null,
    [property: JsonPropertyName("tag")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Tag = null);

public sealed record MarkAllReadResult(
    [property: JsonPropertyName("updated")] int Updated = 0);

public sealed record MarkAllReadEnvelope(
    [property: JsonPropertyName("data")] MarkAllReadResult Data);

public sealed record PulseChannel(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("slug")] string Slug,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string? Description = null,
    [property: JsonPropertyName("push_enabled")] bool PushEnabled = true,
    [property: JsonPropertyName("push_scope")] string PushScope = "all",
    [property: JsonPropertyName("created_at")] string CreatedAt = "");

public sealed record ChannelListEnvelope(
    [property: JsonPropertyName("data")] List<PulseChannel> Data);

public sealed record RegisterDeviceRequest(
    [property: JsonPropertyName("installation_id")] string InstallationId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("platform")] string Platform,
    [property: JsonPropertyName("user_agent")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? UserAgent = null);

public sealed record DeviceRecord(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("installation_id")] string InstallationId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("identifier")] string Identifier,
    [property: JsonPropertyName("platform")] string Platform,
    [property: JsonPropertyName("enabled")] bool Enabled = true,
    [property: JsonPropertyName("min_priority")] string MinPriority = "low");

public sealed record DeviceEnvelope(
    [property: JsonPropertyName("data")] DeviceRecord Data);

public sealed record WsTicket(
    [property: JsonPropertyName("ticket")] string Ticket,
    [property: JsonPropertyName("expires_at")] string ExpiresAt = "");

public sealed record WsTicketEnvelope(
    [property: JsonPropertyName("data")] WsTicket Data);

public sealed record PulseEvent(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("sequence")] long Sequence,
    [property: JsonPropertyName("occurred_at")] string OccurredAt = "",
    [property: JsonPropertyName("data")] JsonObject? Data = null);

public sealed record EventListEnvelope(
    [property: JsonPropertyName("data")] List<PulseEvent> Data);
