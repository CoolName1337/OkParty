using System.Security.Cryptography;
using Npgsql;
using OkParty.Api.Games;
using OkParty.Api.Identity;
using OkParty.Api.Rooms;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Media;

public sealed record DubbingTakeResponse(Guid Id, string LineId, int SceneIndex, string FileName, string ContentType, long SizeBytes, int DurationMs, DateTimeOffset CreatedAt);

/// <summary>
/// Stores controller recordings separately from account-owned media assets.
/// A take is scoped to one live room and one room member, so guests can record without an account.
/// </summary>
public sealed class DubbingRecordingService(
    NpgsqlDataSource dataSource,
    IMediaStorage storage,
    IRoomRepository rooms,
    IGameSessionRepository sessions)
{
    public const long MaxTakeBytes = 10L * 1024 * 1024;
    public const long MaxRoomRecordingBytes = 512L * 1024 * 1024;
    public const long MaxParticipantRecordingBytes = 100L * 1024 * 1024;
    public const int MaxParticipantAttempts = 100;

    private static readonly HashSet<string> AudioTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "audio/webm", "audio/ogg", "audio/mp4", "audio/mpeg", "audio/wav"
    };

    public async Task<DubbingTakeResponse> UploadAsync(
        string roomCode, GuestIdentity identity, IFormFile file, string lineId, int durationMs, CancellationToken ct)
    {
        if (file.Length <= 0 || file.Length > MaxTakeBytes)
            throw new MediaValidationException("dubbing.recording.size_invalid");
        if (durationMs is < 100 or > 120000)
            throw new MediaValidationException("dubbing.recording.duration_invalid");

        var contentType = NormalizeAudioType(file.ContentType);
        if (!AudioTypes.Contains(contentType))
            throw new MediaValidationException("dubbing.recording.type_unsupported");

        var room = await rooms.GetByCodeAsync(roomCode, ct);
        if (room is null || room.Status != RoomStatus.InGame || room.GameSetup.GameId != "dubbing")
            throw new MediaValidationException("dubbing.room_not_recording");

        var member = room.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
        if (member is null || member.IsBigScreen ||
            (member.Role == RoomRole.Host && !room.GameSetup.HostParticipatesAsPlayer))
            throw new MediaValidationException("dubbing.recording.not_a_player");

        var session = await sessions.GetByRoomIdAsync(room.Id, ct);
        if (session is null || session.GameId != "dubbing" ||
            !session.State.TryGetProperty("phase", out var phase) ||
            phase.GetString() != "recording")
            throw new MediaValidationException("dubbing.not_recording");

        if (string.IsNullOrWhiteSpace(lineId) || lineId.Length > 120)
            throw new MediaValidationException("dubbing.recording.line_invalid");
        var sceneIndex = session.State.GetProperty("sceneIndex").GetInt32();
        var scenes = session.State.GetProperty("scenes");
        if (sceneIndex < 0 || sceneIndex >= scenes.GetArrayLength())
            throw new MediaValidationException("dubbing.recording.scene_invalid");
        var currentScene = scenes[sceneIndex];
        var lines = currentScene.GetProperty("lines");
        var targetLine = lines.EnumerateArray().FirstOrDefault(x =>
            x.TryGetProperty("id", out var value) && value.GetString() == lineId);
        if (targetLine.ValueKind == System.Text.Json.JsonValueKind.Undefined)
            throw new MediaValidationException("dubbing.recording.line_invalid");
        if (session.State.GetProperty("performanceMode").GetString() == "sequential")
        {
            var activeIndex = session.State.GetProperty("activeLineIndex").GetInt32();
            if (activeIndex < 0 || activeIndex >= lines.GetArrayLength() ||
                lines[activeIndex].GetProperty("id").GetString() != lineId)
                throw new MediaValidationException("dubbing.recording.not_your_turn");
            var activeMemberIndex = session.State.GetProperty("activeMemberIndex").GetInt32();
            var members = session.State.GetProperty("members");
            if (activeMemberIndex < 0 || activeMemberIndex >= members.GetArrayLength() ||
                members[activeMemberIndex].GetProperty("memberId").GetString() != member.MemberId)
                throw new MediaValidationException("dubbing.recording.not_your_turn");
        }
        if (session.State.GetProperty("participationMode").GetString() == "by-role")
        {
            var assignedMember = session.State.GetProperty("members").EnumerateArray()
                .FirstOrDefault(x => x.GetProperty("memberId").GetString() == member.MemberId);
            var roleId = targetLine.GetProperty("roleId").GetString();
            if (assignedMember.ValueKind == System.Text.Json.JsonValueKind.Undefined ||
                !assignedMember.GetProperty("roleIds").EnumerateArray().Any(x => x.GetString() == roleId))
                throw new MediaValidationException("dubbing.recording.role_not_assigned");
        }

        var memberId = member.MemberId;
        var id = Guid.NewGuid();
        var storageKey = $"dubbing/{room.Id}/{id:N}";
        var fileName = Path.GetFileName(file.FileName);
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 180) fileName = $"take-{id:N}.audio";

        await using var input = file.OpenReadStream();
        var header = new byte[16];
        var read = await input.ReadAsync(header.AsMemory(), ct);
        if (!LooksLikeAudio(header.AsSpan(0, read), contentType))
            throw new MediaValidationException("dubbing.recording.signature_invalid");
        input.Position = 0;
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(input, ct)).ToLowerInvariant();
        input.Position = 0;

        await ReserveUploadAsync(room.Id, memberId, id, sceneIndex, lineId, storageKey,
            fileName, contentType, file.Length, hash, durationMs, ct);
        try
        {
            await storage.SaveAsync(storageKey, input, ct);
        }
        catch
        {
            await ReleaseUploadReservationAsync(id, storageKey);
            throw;
        }

        return new DubbingTakeResponse(id, lineId, sceneIndex, fileName, contentType, file.Length, durationMs, DateTimeOffset.UtcNow);
    }

    public async Task<bool> IsOwnedByMemberAsync(string roomId, string memberId, Guid takeId, string lineId, int sceneIndex, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT EXISTS (
                SELECT 1 FROM dubbing_takes
                WHERE id = @id AND room_id = @room AND member_id = @member
                  AND line_id = @line AND scene_index = @scene
            )
            """);
        command.Parameters.AddWithValue("id", takeId);
        command.Parameters.AddWithValue("room", roomId);
        command.Parameters.AddWithValue("member", memberId);
        command.Parameters.AddWithValue("line", lineId);
        command.Parameters.AddWithValue("scene", sceneIndex);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    public async Task<MediaFileResult?> OpenAsync(
        string roomCode, Guid takeId, GuestIdentity identity, CancellationToken ct)
    {
        var room = await rooms.GetByCodeAsync(roomCode, ct);
        if (room is null) return null;
        var member = room.Members.SingleOrDefault(x => x.IdentityId == identity.Id);
        if (member is null) return null;

        string? key = null;
        string? type = null;
        string? name = null;
        long size = 0;
        await using (var command = dataSource.CreateCommand("""
            SELECT storage_key, content_type, original_file_name, size_bytes
            FROM dubbing_takes
            WHERE id = @id AND room_id = @room AND submitted = true
            """))
        {
            command.Parameters.AddWithValue("id", takeId);
            command.Parameters.AddWithValue("room", room.Id);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            key = reader.GetString(0);
            type = reader.GetString(1);
            name = reader.GetString(2);
            size = reader.GetInt64(3);
        }

        var stream = await storage.OpenReadAsync(key!, ct);
        return stream is null ? null : new MediaFileResult(stream, type!, name!, size);
    }

    public async Task ConfirmTakeAsync(string roomId, string memberId, Guid takeId, string lineId, int sceneIndex, CancellationToken ct)
    {
        await using (var confirm = dataSource.CreateCommand("""
            UPDATE dubbing_takes SET submitted = true
            WHERE id = @id AND room_id = @room AND member_id = @member
              AND line_id = @line AND scene_index = @scene AND submitted = false
            """))
        {
            confirm.Parameters.AddWithValue("id", takeId);
            confirm.Parameters.AddWithValue("room", roomId);
            confirm.Parameters.AddWithValue("member", memberId);
            confirm.Parameters.AddWithValue("line", lineId);
            confirm.Parameters.AddWithValue("scene", sceneIndex);
            if (await confirm.ExecuteNonQueryAsync(ct) != 1)
                throw new MediaValidationException("dubbing.recording.take_not_owned");
        }
        var obsolete = new List<string>();
        await using (var find = dataSource.CreateCommand("""
            SELECT storage_key FROM dubbing_takes
            WHERE room_id = @room AND member_id = @member AND line_id = @line
              AND scene_index = @scene AND id <> @keep
            """))
        {
            find.Parameters.AddWithValue("room", roomId);
            find.Parameters.AddWithValue("member", memberId);
            find.Parameters.AddWithValue("line", lineId);
            find.Parameters.AddWithValue("scene", sceneIndex);
            find.Parameters.AddWithValue("keep", takeId);
            await using var reader = await find.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) obsolete.Add(reader.GetString(0));
        }
        await using (var delete = dataSource.CreateCommand("""
            DELETE FROM dubbing_takes
            WHERE room_id = @room AND member_id = @member AND line_id = @line
              AND scene_index = @scene AND id <> @keep
            """))
        {
            delete.Parameters.AddWithValue("room", roomId);
            delete.Parameters.AddWithValue("member", memberId);
            delete.Parameters.AddWithValue("line", lineId);
            delete.Parameters.AddWithValue("scene", sceneIndex);
            delete.Parameters.AddWithValue("keep", takeId);
            await delete.ExecuteNonQueryAsync(ct);
        }
        foreach (var key in obsolete) await storage.DeleteAsync(key, ct);
    }

    public async Task DeletePendingTakeAsync(string roomId, string memberId, Guid takeId, CancellationToken ct)
    {
        string? key;
        await using (var find = dataSource.CreateCommand("""
            SELECT storage_key FROM dubbing_takes
            WHERE id = @id AND room_id = @room AND member_id = @member AND submitted = false
            """))
        {
            find.Parameters.AddWithValue("id", takeId);
            find.Parameters.AddWithValue("room", roomId);
            find.Parameters.AddWithValue("member", memberId);
            key = await find.ExecuteScalarAsync(ct) as string;
        }
        if (key is null) return;
        await using (var delete = dataSource.CreateCommand("""
            DELETE FROM dubbing_takes
            WHERE id = @id AND room_id = @room AND member_id = @member AND submitted = false
            """))
        {
            delete.Parameters.AddWithValue("id", takeId);
            delete.Parameters.AddWithValue("room", roomId);
            delete.Parameters.AddWithValue("member", memberId);
            await delete.ExecuteNonQueryAsync(ct);
        }
        await storage.DeleteAsync(key, ct);
    }

    private async Task ReserveUploadAsync(
        string roomId, string memberId, Guid id, int sceneIndex, string lineId, string storageKey,
        string fileName, string contentType, long size, string hash, int durationMs, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var roomLock = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext(@room))", connection, transaction))
        {
            roomLock.Parameters.AddWithValue("room", roomId);
            await roomLock.ExecuteNonQueryAsync(ct);
        }

        long roomBytes;
        await using (var usage = new NpgsqlCommand(
            "SELECT COALESCE(SUM(size_bytes), 0) FROM dubbing_takes WHERE room_id = @room", connection, transaction))
        {
            usage.Parameters.AddWithValue("room", roomId);
            roomBytes = (long)(await usage.ExecuteScalarAsync(ct))!;
        }

        long participantBytes;
        long participantAttempts;
        await using (var usage = new NpgsqlCommand("""
            SELECT COUNT(*), COALESCE(SUM(size_bytes), 0)
            FROM dubbing_recording_attempts WHERE room_id = @room AND member_id = @member
            """, connection, transaction))
        {
            usage.Parameters.AddWithValue("room", roomId);
            usage.Parameters.AddWithValue("member", memberId);
            await using var reader = await usage.ExecuteReaderAsync(ct);
            await reader.ReadAsync(ct);
            participantAttempts = reader.GetInt64(0);
            participantBytes = reader.GetInt64(1);
        }

        if (roomBytes + size > MaxRoomRecordingBytes)
            throw new MediaValidationException("dubbing.recording.room_quota_exceeded");
        if (participantAttempts >= MaxParticipantAttempts)
            throw new MediaValidationException("dubbing.recording.attempts_exceeded");
        if (participantBytes + size > MaxParticipantRecordingBytes)
            throw new MediaValidationException("dubbing.recording.participant_quota_exceeded");

        await using (var attempt = new NpgsqlCommand("""
            INSERT INTO dubbing_recording_attempts (id, room_id, member_id, size_bytes, created_at)
            VALUES (@id, @room, @member, @size, now())
            """, connection, transaction))
        {
            attempt.Parameters.AddWithValue("id", id);
            attempt.Parameters.AddWithValue("room", roomId);
            attempt.Parameters.AddWithValue("member", memberId);
            attempt.Parameters.AddWithValue("size", size);
            await attempt.ExecuteNonQueryAsync(ct);
        }

        await using (var take = new NpgsqlCommand("""
            INSERT INTO dubbing_takes
                (id, room_id, member_id, scene_index, line_id, storage_key, original_file_name, content_type,
                 size_bytes, sha256, duration_ms, submitted, created_at)
            VALUES (@id, @room, @member, @scene, @line, @key, @name, @type, @size, @hash, @duration, false, now())
            """, connection, transaction))
        {
            take.Parameters.AddWithValue("id", id);
            take.Parameters.AddWithValue("room", roomId);
            take.Parameters.AddWithValue("member", memberId);
            take.Parameters.AddWithValue("scene", sceneIndex);
            take.Parameters.AddWithValue("line", lineId);
            take.Parameters.AddWithValue("key", storageKey);
            take.Parameters.AddWithValue("name", fileName);
            take.Parameters.AddWithValue("type", contentType);
            take.Parameters.AddWithValue("size", size);
            take.Parameters.AddWithValue("hash", hash);
            take.Parameters.AddWithValue("duration", durationMs);
            await take.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
    }

    private async Task ReleaseUploadReservationAsync(Guid id, string storageKey)
    {
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(CancellationToken.None);
            await using var transaction = await connection.BeginTransactionAsync(CancellationToken.None);
            await using (var take = new NpgsqlCommand("DELETE FROM dubbing_takes WHERE id = @id", connection, transaction))
            {
                take.Parameters.AddWithValue("id", id);
                await take.ExecuteNonQueryAsync(CancellationToken.None);
            }
            await using (var attempt = new NpgsqlCommand("DELETE FROM dubbing_recording_attempts WHERE id = @id", connection, transaction))
            {
                attempt.Parameters.AddWithValue("id", id);
                await attempt.ExecuteNonQueryAsync(CancellationToken.None);
            }
            await transaction.CommitAsync(CancellationToken.None);
        }
        finally
        {
            await storage.DeleteAsync(storageKey, CancellationToken.None);
        }
    }

    private static string NormalizeAudioType(string? value) =>
        (value ?? "").Split(';', 2)[0].Trim().ToLowerInvariant();

    private static bool LooksLikeAudio(ReadOnlySpan<byte> bytes, string type)
    {
        if (type == "audio/webm") return bytes.Length >= 4 && bytes[0] == 0x1A && bytes[1] == 0x45 && bytes[2] == 0xDF && bytes[3] == 0xA3;
        if (type == "audio/ogg") return bytes.Length >= 4 && bytes[..4].SequenceEqual("OggS"u8);
        if (type == "audio/mp4") return bytes.Length >= 8 && bytes.Slice(4, 4).SequenceEqual("ftyp"u8);
        if (type == "audio/mpeg") return bytes.Length >= 3 && bytes[..3].SequenceEqual("ID3"u8) ||
            bytes.Length >= 2 && bytes[0] == 0xFF && (bytes[1] & 0xE0) == 0xE0;
        if (type == "audio/wav") return bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WAVE"u8);
        return false;
    }
}
