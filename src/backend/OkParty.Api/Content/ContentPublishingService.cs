using System.Text.Json;
using Npgsql;
using OkParty.Api.Media;
using OkParty.Api.Content;
using OkParty.Contracts.Content;

namespace OkParty.Api.Content;

/// <summary>
/// Shared publishing, discovery and reporting lifecycle for every registered content type.
/// Game payloads remain opaque and are validated by their registered game-owned definitions.
/// </summary>
public sealed class ContentPublishingService(
    NpgsqlDataSource dataSource,
    ContentTypeRegistry types,
    MediaService? media = null)
{
    public async Task<IReadOnlyList<ContentItemResponse>> DiscoverAsync(
        string? contentTypeId, string? query, int limit, int offset, CancellationToken ct)
    {
        var safeLimit = Math.Clamp(limit, 1, 50);
        var safeOffset = Math.Clamp(offset, 0, 10_000);
        await using var command = dataSource.CreateCommand("""
            SELECT i.id, i.content_type_id, i.title, i.description, i.visibility, i.status, i.current_version, i.created_at, i.updated_at, v.payload
            FROM content_items i
            JOIN content_versions v ON v.content_id = i.id AND v.version = i.current_version
            WHERE i.status = 'published' AND i.visibility = 'public' AND i.moderation_state = 'clear'
              AND (@type IS NULL OR content_type_id = @type)
              AND (@query IS NULL OR title ILIKE '%' || @query || '%' OR COALESCE(description, '') ILIKE '%' || @query || '%')
            ORDER BY published_at DESC NULLS LAST, id
            LIMIT @limit OFFSET @offset
            """);
        command.Parameters.AddWithValue("type", NpgsqlTypes.NpgsqlDbType.Text, (object?)NormalizeOptional(contentTypeId, 120) ?? DBNull.Value);
        command.Parameters.AddWithValue("query", NpgsqlTypes.NpgsqlDbType.Text, (object?)NormalizeOptional(query, 100) ?? DBNull.Value);
        command.Parameters.AddWithValue("limit", safeLimit);
        command.Parameters.AddWithValue("offset", safeOffset);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var items = new List<ContentItemResponse>();
        while (await reader.ReadAsync(ct)) items.Add(ReadItem(reader));
        return items;
    }

    public async Task<ContentDocumentResponse?> GetPublicAsync(Guid contentId, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT i.id, i.content_type_id, i.title, i.description, i.visibility, i.status,
                   i.current_version, i.created_at, i.updated_at, v.schema_version, v.payload
            FROM content_items i
            JOIN content_versions v ON v.content_id = i.id AND v.version = i.current_version
            WHERE i.id = @id AND i.status = 'published'
              AND i.visibility IN ('public', 'unlisted') AND i.moderation_state = 'clear'
            """);
        command.Parameters.AddWithValue("id", contentId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new ContentDocumentResponse(ReadItem(reader), reader.GetInt32(9),
            reader.GetFieldValue<JsonDocument>(10).RootElement.Clone());
    }

    public async Task<ContentItemResponse?> PublishAsync(
        Guid ownerUserId, Guid contentId, string visibility, CancellationToken ct)
    {
        var normalized = visibility.Trim().ToLowerInvariant();
        if (normalized is not ("public" or "unlisted"))
            throw new ContentValidationException("content.visibility_invalid");

        await using var command = dataSource.CreateCommand("""
            UPDATE content_items
            SET status = 'published', visibility = @visibility, published_at = now(),
                updated_at = now()
            WHERE id = @id AND owner_user_id = @owner_id AND status = 'draft'
            RETURNING id, content_type_id, title, description, visibility, status,
                      current_version, created_at, updated_at
            """);
        command.Parameters.AddWithValue("id", contentId);
        command.Parameters.AddWithValue("owner_id", ownerUserId);
        command.Parameters.AddWithValue("visibility", normalized);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadItem(reader) : null;
    }

    public async Task<ContentItemResponse?> UnpublishAsync(Guid ownerUserId, Guid contentId, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE content_items
            SET status = 'draft', visibility = 'private', published_at = NULL, updated_at = now()
            WHERE id = @id AND owner_user_id = @owner_id AND status = 'published'
            RETURNING id, content_type_id, title, description, visibility, status,
                      current_version, created_at, updated_at
            """);
        command.Parameters.AddWithValue("id", contentId);
        command.Parameters.AddWithValue("owner_id", ownerUserId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadItem(reader) : null;
    }

    public async Task<bool> ReportAsync(Guid reporterUserId, Guid contentId, string reason, string? details, CancellationToken ct)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "copyright", "inappropriate", "spam", "harassment", "other"
        };
        var normalizedReason = reason.Trim().ToLowerInvariant();
        if (!allowed.Contains(normalizedReason))
            throw new ContentValidationException("content.report_reason_invalid");
        if (details?.Length > 1000)
            throw new ContentValidationException("content.report_details_too_long");

        await using var command = dataSource.CreateCommand("""
            INSERT INTO content_reports (id, content_id, reporter_user_id, reason, details, status, created_at)
            SELECT @id, i.id, @reporter, @reason, @details, 'open', now()
            FROM content_items i
            WHERE i.id = @content_id AND i.status = 'published'
              AND i.visibility IN ('public', 'unlisted') AND i.owner_user_id <> @reporter
            ON CONFLICT (content_id, reporter_user_id) DO NOTHING
            """);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("content_id", contentId);
        command.Parameters.AddWithValue("reporter", reporterUserId);
        command.Parameters.AddWithValue("reason", normalizedReason);
        command.Parameters.AddWithValue("details", (object?)details?.Trim() ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(ct) > 0;
    }

    /// <summary>Resolve owner drafts or published public/unlisted content into immutable room snapshots.</summary>
    public async Task<IReadOnlyList<ContentPackSnapshot>> GetPlayableSnapshotsAsync(
        Guid? ownerUserId, IReadOnlyList<Guid> contentIds, CancellationToken ct)
    {
        if (contentIds.Count == 0) return Array.Empty<ContentPackSnapshot>();
        if (contentIds.Count > 20 || contentIds.Distinct().Count() != contentIds.Count)
            throw new ContentValidationException("content.pack_selection_invalid");

        var snapshots = new List<ContentPackSnapshot>(contentIds.Count);
        var totalCharacters = 0;
        foreach (var id in contentIds)
        {
            ContentDocumentResponse? document = null;
            if (ownerUserId is not null)
                document = await GetOwnedPlayableAsync(ownerUserId.Value, id, ct);
            document ??= await GetPublicAsync(id, ct);
            if (document is null)
                throw new ContentValidationException("content.pack_not_available");

            var definition = types.Find(document.Item.ContentTypeId);
            if (definition is null)
                throw new ContentValidationException("content.type_not_supported");
            var validation = definition.Validate(document.Payload, document.SchemaVersion);
            if (!validation.IsValid)
                throw new ContentValidationException(validation.ErrorCode ?? "content.payload_invalid");
            if (media is not null)
                await media.EnsureOwnedReferencesAsync(await GetAssetOwnerIdAsync(id, ct), document.Payload, ct);

            totalCharacters += document.Payload.GetRawText().Length;
            if (totalCharacters > 5_000_000)
                throw new ContentValidationException("content.pack_selection_too_large");
            snapshots.Add(new ContentPackSnapshot(id, document.Item.ContentTypeId,
                document.Item.CurrentVersion, document.SchemaVersion, document.Item.Title, document.Payload.Clone()));
        }
        return snapshots;
    }

    private async Task<ContentDocumentResponse?> GetOwnedPlayableAsync(Guid ownerUserId, Guid id, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT i.id, i.content_type_id, i.title, i.description, i.visibility, i.status,
                   i.current_version, i.created_at, i.updated_at, v.schema_version, v.payload
            FROM content_items i
            JOIN content_versions v ON v.content_id = i.id AND v.version = i.current_version
            WHERE i.id = @id AND i.owner_user_id = @owner
              AND (i.status = 'draft' OR (i.status = 'published' AND i.moderation_state = 'clear'))
            """);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("owner", ownerUserId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new ContentDocumentResponse(ReadItem(reader), reader.GetInt32(9),
            reader.GetFieldValue<JsonDocument>(10).RootElement.Clone());
    }

    private async Task<Guid> GetAssetOwnerIdAsync(Guid contentId, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT owner_user_id FROM content_items WHERE id = @id
            """);
        command.Parameters.AddWithValue("id", contentId);
        return (Guid)(await command.ExecuteScalarAsync(ct)
            ?? throw new ContentValidationException("content.pack_not_available"));
    }

    private static string? NormalizeOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength) trimmed = trimmed[..maxLength];
        return trimmed;
    }

    private static string? ReadPreviewImage(NpgsqlDataReader reader)
    {
        for (var ordinal = 9; ordinal < reader.FieldCount; ordinal++)
        {
            if (reader.GetDataTypeName(ordinal) != "jsonb" || reader.IsDBNull(ordinal)) continue;
            using var payload = reader.GetFieldValue<JsonDocument>(ordinal);
            var root = payload.RootElement;
            var scene = root.TryGetProperty("scene", out var current) ? current
                : root.TryGetProperty("scenes", out var legacy) && legacy.ValueKind == JsonValueKind.Array && legacy.GetArrayLength() > 0 ? legacy[0]
                : default;
            return scene.ValueKind == JsonValueKind.Object && scene.TryGetProperty("previewImage", out var image)
                && image.ValueKind == JsonValueKind.String ? image.GetString() : null;
        }
        return null;
    }

    private static ContentItemResponse ReadItem(NpgsqlDataReader reader) =>
        new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4),
            reader.GetString(5), reader.GetInt32(6), reader.GetFieldValue<DateTimeOffset>(7),
            reader.GetFieldValue<DateTimeOffset>(8), ReadPreviewImage(reader.GetFieldValue<JsonDocument>(9).RootElement));
}
