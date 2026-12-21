using System.Text.Json;
using Npgsql;
using OkParty.Api.Billing;
using OkParty.Contracts.Content;

namespace OkParty.Api.Content;

public sealed class ContentService(NpgsqlDataSource dataSource, ContentTypeRegistry types, EntitlementService entitlements, OkParty.Api.Media.MediaService? media = null)
{
    public async Task<IReadOnlyList<ContentItemResponse>> ListOwnedAsync(Guid ownerUserId, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT id, content_type_id, title, description, visibility, status, current_version, created_at, updated_at
            FROM content_items WHERE owner_user_id = @owner_id ORDER BY updated_at DESC
            """);
        command.Parameters.AddWithValue("owner_id", ownerUserId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var items = new List<ContentItemResponse>();
        while (await reader.ReadAsync(ct)) items.Add(ReadItem(reader));
        return items;
    }

    public async Task<ContentDocumentResponse?> GetOwnedAsync(Guid ownerUserId, Guid contentId, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT i.id, i.content_type_id, i.title, i.description, i.visibility, i.status,
                   i.current_version, i.created_at, i.updated_at, v.schema_version, v.payload
            FROM content_items i
            JOIN content_versions v ON v.content_id = i.id AND v.version = i.current_version
            WHERE i.id = @id AND i.owner_user_id = @owner_id
            """);
        command.Parameters.AddWithValue("id", contentId);
        command.Parameters.AddWithValue("owner_id", ownerUserId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new ContentDocumentResponse(ReadItem(reader), reader.GetInt32(9),
            reader.GetFieldValue<JsonDocument>(10).RootElement.Clone());
    }


    public async Task<IReadOnlyList<ContentPackSnapshot>> GetOwnedPackSnapshotsAsync(Guid ownerUserId, IReadOnlyList<Guid> contentIds, CancellationToken ct)
    {
        if (contentIds.Count == 0) return Array.Empty<ContentPackSnapshot>();
        if (contentIds.Count > 20 || contentIds.Distinct().Count() != contentIds.Count)
            throw new ContentValidationException("content.pack_selection_invalid");

        var snapshots = new List<ContentPackSnapshot>(contentIds.Count);
        var totalPayloadCharacters = 0;
        foreach (var id in contentIds)
        {
            var document = await GetOwnedAsync(ownerUserId, id, ct);
            if (document is null || !string.Equals(document.Item.Status, "draft", StringComparison.OrdinalIgnoreCase))
                throw new ContentValidationException("content.pack_not_available");

            var definition = types.Find(document.Item.ContentTypeId);
            if (definition is null)
                throw new ContentValidationException("content.type_not_supported");
            var validation = definition.Validate(document.Payload, document.SchemaVersion);
            if (!validation.IsValid)
                throw new ContentValidationException(validation.ErrorCode ?? "content.payload_invalid");
            if (media is not null) await media.EnsureOwnedReferencesAsync(ownerUserId, document.Payload, ct);

            totalPayloadCharacters += document.Payload.GetRawText().Length;
            if (totalPayloadCharacters > 5_000_000)
                throw new ContentValidationException("content.pack_selection_too_large");

            snapshots.Add(new ContentPackSnapshot(
                id, document.Item.ContentTypeId, document.Item.CurrentVersion,
                document.SchemaVersion, document.Item.Title, document.Payload.Clone()));
        }
        return snapshots;
    }

    public async Task<ContentItemResponse> CreateAsync(Guid ownerUserId, CreateContentRequest request, CancellationToken ct)
    {
        ValidateMetadata(request.Title, request.Description);
        var definition = types.Find(request.ContentTypeId) ?? throw new ContentValidationException("content.type_not_supported");
        var validation = definition.Validate(request.Payload, definition.Descriptor.CurrentSchemaVersion);
        if (!validation.IsValid) throw new ContentValidationException(validation.ErrorCode!);
        if (media is not null) await media.EnsureOwnedReferencesAsync(ownerUserId, request.Payload, ct);

        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var entitlementSnapshot = await entitlements.ResolveAsync(ownerUserId, ct);
        var packLimit = entitlementSnapshot.Entitlements.TryGetValue("content.max_packs", out var packLimitValue)
            && packLimitValue.TryGetInt32(out var configuredLimit)
                ? Math.Clamp(configuredLimit, 0, 100_000)
                : 3;

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var ownerLock = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@owner_id::text, 0))", connection, transaction))
        {
            ownerLock.Parameters.AddWithValue("owner_id", ownerUserId);
            await ownerLock.ExecuteScalarAsync(ct);
        }
        await using (var count = new NpgsqlCommand(
            "SELECT COUNT(*) FROM content_items WHERE owner_user_id = @owner_id", connection, transaction))
        {
            count.Parameters.AddWithValue("owner_id", ownerUserId);
            var existingPacks = Convert.ToInt32(await count.ExecuteScalarAsync(ct));
            if (existingPacks >= packLimit)
                throw new ContentValidationException("billing.content.pack_limit_reached");
        }

        await using (var item = new NpgsqlCommand("""
            INSERT INTO content_items (id, owner_user_id, content_type_id, title, description, visibility, status, current_version, created_at, updated_at)
            VALUES (@id, @owner_id, @type, @title, @description, 'private', 'draft', 1, @now, @now)
            """, connection, transaction))
        {
            item.Parameters.AddWithValue("id", id);
            item.Parameters.AddWithValue("owner_id", ownerUserId);
            item.Parameters.AddWithValue("type", definition.Descriptor.ContentTypeId);
            item.Parameters.AddWithValue("title", request.Title.Trim());
            item.Parameters.AddWithValue("description", (object?)request.Description?.Trim() ?? DBNull.Value);
            item.Parameters.AddWithValue("now", now);
            await item.ExecuteNonQueryAsync(ct);
        }
        await InsertVersionAsync(connection, transaction, id, ownerUserId, 1, definition.Descriptor.CurrentSchemaVersion, request.Payload, now, ct);
        await transaction.CommitAsync(ct);
        return new ContentItemResponse(id, definition.Descriptor.ContentTypeId, request.Title.Trim(),
            request.Description?.Trim(), "Private", "Draft", 1, now, now);
    }

    public async Task<ContentItemResponse?> UpdateAsync(Guid ownerUserId, Guid contentId, UpdateContentRequest request, CancellationToken ct)
    {
        ValidateMetadata(request.Title, request.Description);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var find = new NpgsqlCommand("SELECT content_type_id, current_version, status FROM content_items WHERE id = @id AND owner_user_id = @owner_id FOR UPDATE", connection, transaction);
        find.Parameters.AddWithValue("id", contentId);
        find.Parameters.AddWithValue("owner_id", ownerUserId);
        string contentTypeId;
        int currentVersion;
        string status;
        await using (var reader = await find.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return null;
            contentTypeId = reader.GetString(0);
            currentVersion = reader.GetInt32(1);
            status = reader.GetString(2);
        }
        if (status != "draft") throw new ContentValidationException("content.only_drafts_editable");
        if (currentVersion != request.ExpectedVersion) throw new ContentConflictException();
        var definition = types.Find(contentTypeId) ?? throw new ContentValidationException("content.type_not_supported");
        var validation = definition.Validate(request.Payload, definition.Descriptor.CurrentSchemaVersion);
        if (!validation.IsValid) throw new ContentValidationException(validation.ErrorCode!);
        if (media is not null) await media.EnsureOwnedReferencesAsync(ownerUserId, request.Payload, ct);

        var nextVersion = currentVersion + 1;
        var now = DateTimeOffset.UtcNow;
        await using (var update = new NpgsqlCommand("""
            UPDATE content_items SET title = @title, description = @description, current_version = @version, updated_at = @now
            WHERE id = @id AND owner_user_id = @owner_id
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("title", request.Title.Trim());
            update.Parameters.AddWithValue("description", (object?)request.Description?.Trim() ?? DBNull.Value);
            update.Parameters.AddWithValue("version", nextVersion);
            update.Parameters.AddWithValue("now", now);
            update.Parameters.AddWithValue("id", contentId);
            update.Parameters.AddWithValue("owner_id", ownerUserId);
            await update.ExecuteNonQueryAsync(ct);
        }
        await InsertVersionAsync(connection, transaction, contentId, ownerUserId, nextVersion, definition.Descriptor.CurrentSchemaVersion, request.Payload, now, ct);
        await transaction.CommitAsync(ct);
        return new ContentItemResponse(contentId, contentTypeId, request.Title.Trim(),
            request.Description?.Trim(), "Private", "Draft", nextVersion, now, now);
    }

    public async Task<bool> DeleteOwnedAsync(Guid ownerUserId, Guid contentId, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var find = new NpgsqlCommand(
            "SELECT 1 FROM content_items WHERE id = @id AND owner_user_id = @owner_id FOR UPDATE",
            connection, transaction))
        {
            find.Parameters.AddWithValue("id", contentId);
            find.Parameters.AddWithValue("owner_id", ownerUserId);
            if (await find.ExecuteScalarAsync(ct) is null) return false;
        }

        // Remove dependent audit/report/version rows explicitly so deletion works
        // independently of database FK cascade configuration.
        foreach (var table in new[] { "content_reports", "content_moderation_events", "content_versions" })
        {
            await using var dependent = new NpgsqlCommand(
                $"DELETE FROM {table} WHERE content_id = @id", connection, transaction);
            dependent.Parameters.AddWithValue("id", contentId);
            await dependent.ExecuteNonQueryAsync(ct);
        }

        await using (var delete = new NpgsqlCommand(
            "DELETE FROM content_items WHERE id = @id AND owner_user_id = @owner_id",
            connection, transaction))
        {
            delete.Parameters.AddWithValue("id", contentId);
            delete.Parameters.AddWithValue("owner_id", ownerUserId);
            var deleted = await delete.ExecuteNonQueryAsync(ct) > 0;
            await transaction.CommitAsync(ct);
            return deleted;
        }
    }

    private static void ValidateMetadata(string title, string? description)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length is < 3 or > 100)
            throw new ContentValidationException("content.title_invalid");
        if (description?.Length > 1000) throw new ContentValidationException("content.description_too_long");
    }

    private static async Task InsertVersionAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid contentId, Guid ownerUserId, int version, int schemaVersion, JsonElement payload, DateTimeOffset now, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO content_versions (content_id, version, schema_version, payload, created_by_user_id, created_at)
            VALUES (@content_id, @version, @schema_version, @payload, @created_by, @now)
            """, connection, transaction);
        command.Parameters.AddWithValue("content_id", contentId);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("schema_version", schemaVersion);
        command.Parameters.AddWithValue("payload", NpgsqlTypes.NpgsqlDbType.Jsonb, payload.GetRawText());
        command.Parameters.AddWithValue("created_by", ownerUserId);
        command.Parameters.AddWithValue("now", now);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static ContentItemResponse ReadItem(NpgsqlDataReader reader) =>
        new(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4), reader.GetString(5), reader.GetInt32(6), reader.GetFieldValue<DateTimeOffset>(7),
            reader.GetFieldValue<DateTimeOffset>(8));
}

public class ContentValidationException(string errorCode) : Exception(errorCode)
{
    public string ErrorCode { get; } = errorCode;
}
public sealed class ContentConflictException() : Exception("content.version_conflict");
