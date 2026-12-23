using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Alexish.Archive;

public record Access(string Kind, Guid? Profile = null);
// Time/CreatedAt/SourceTime carry the object's own source creation date only.
// UpdatedAt is the object's own source modification date, ExportedAt the date
// stated by the source export. Linked message dates are never copied here.
public record IncomingMessage(string Id, string Role, string Text, JsonElement? Raw = null, string? ParentId = null, DateTimeOffset? Time = null, List<IncomingAttachment>? Attachments = null, DateTimeOffset? UpdatedAt = null, DateTimeOffset? ExportedAt = null);
public record IncomingAttachment(string Id,string Name,string Mime,JsonElement? Raw=null,DateTimeOffset? CreatedAt=null,DateTimeOffset? UpdatedAt=null,DateTimeOffset? ExportedAt=null);
public record IncomingEvent(string Id, string Kind, JsonElement Payload, DateTimeOffset? Time = null, DateTimeOffset? UpdatedAt = null, DateTimeOffset? ExportedAt = null);
public record IncomingChat(string Source, string Account, string Id, string Title, string? Url, string? Model,
    List<IncomingMessage> Messages, List<IncomingEvent>? Events = null, DateTimeOffset? CreatedAt = null,
    bool RefreshTitle = false, bool RefreshModel = false, string? ProjectId = null, string? ProjectName = null,
    DateTimeOffset? UpdatedAt = null, DateTimeOffset? ExportedAt = null);
public record IncomingProfile(string Source, string Account, string Id, string Kind, string Text, JsonElement? Raw = null, Guid? OriginChat = null, bool DerivedFromChats=false, DateTimeOffset? SourceTime = null,
    DateTimeOffset? CreatedAt = null, DateTimeOffset? UpdatedAt = null, DateTimeOffset? ExportedAt = null);
public sealed record SyncCheckRequest(string Source, string Account, string Id, string Checkpoint,
    string? Title = null, string? Model = null, bool RefreshTitle = false, bool RefreshModel = false);
public sealed record SyncMessageHashes(string Id, string[] Hashes);
public sealed record SyncEventHashes(string Id, string[] Hashes);
public sealed record SyncAttachmentRequest(string Message, string Id);
public sealed record SyncManifestRequest(string Source, string Account, string Id,
    SyncMessageHashes[] Messages, string[] Events, SyncAttachmentRequest[] Attachments,
    SyncEventHashes[]? EventVersions = null);
public sealed record SyncCheckResult(bool ChatExists, bool Matches, Guid? ChatId);
public sealed record SyncManifestResult(bool ChatExists, Guid? ChatId,
    Dictionary<string, Guid> Messages, string[] MissingMessages,
    Dictionary<string, string[]> MissingHashes, string[] MissingEvents,
    Dictionary<string, string[]> MissingAttachments);
public record EditRequest(string Text, int ExpectedVersion);
public record ProfileRequest(string Name, string Kind, Guid[] ReadCollections, Guid? WriteCollection);
public record CollectionPause(bool Paused);
public record AttachmentInfo(Guid Id, Guid MessageId, string Name, string Mime, long Size, string Sha256);
public static class Ids
{
    public static Guid Stable(params string[] parts) => new(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parts))).AsSpan(0, 16));
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string Token() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    public static bool Equal(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
