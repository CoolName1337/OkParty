using System.Text.Json;

namespace OkParty.Contracts.Content;

public enum ContentVisibility { Private, Unlisted, Public }
public enum ContentStatus { Draft, Published, Archived }

public sealed record ContentTypeDescriptor(string ContentTypeId, string DisplayName, string Description, int CurrentSchemaVersion, string EditorKind);
public sealed record ContentValidationResult(bool IsValid, string? ErrorCode)
{
    public static ContentValidationResult Accept() => new(true, null);
    public static ContentValidationResult Reject(string errorCode) => new(false, errorCode);
}

/// <summary>Game-owned payload validation; the platform owns storage, versions and access.</summary>
public interface IContentTypeDefinition
{
    ContentTypeDescriptor Descriptor { get; }
    ContentValidationResult Validate(JsonElement payload, int schemaVersion);
}

public sealed record CreateContentRequest(string ContentTypeId, string Title, string? Description, JsonElement Payload);
public sealed record UpdateContentRequest(string Title, string? Description, JsonElement Payload, int ExpectedVersion);
public sealed record PublishContentRequest(string Visibility = "public");
public sealed record ReportContentRequest(string Reason, string? Details);
public sealed record ContentItemResponse(Guid Id, string ContentTypeId, string Title, string? Description, string Visibility, string Status, int CurrentVersion, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string? PreviewImage = null);
public sealed record ContentDocumentResponse(ContentItemResponse Item, int SchemaVersion, JsonElement Payload);

/// <summary>Immutable, ownership-checked content snapshot pinned into a room/game launch.</summary>
public sealed record ContentPackSnapshot(
    Guid ContentId, string ContentTypeId, int Version, int SchemaVersion, string Title, JsonElement Payload);
