using System.Diagnostics;
using System.Text.Json;
using Npgsql;
using OkParty.Api.Identity;
using OkParty.Api.Rooms;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Media;

public sealed record DubbingRenderResponse(Guid Id, int SceneIndex, string FileName, long SizeBytes, DateTimeOffset CreatedAt);
public sealed record DubbingRenderJobResponse(Guid Id, int SceneIndex, string Status, string? ErrorCode = null);

/// <summary>Server-side FFmpeg composition. The pack snapshot supplies authoritative source video and line offsets.</summary>
public sealed class DubbingCompositionService(
    NpgsqlDataSource dataSource,
    IMediaStorage storage,
    IRoomRepository rooms,
    OkParty.Api.Games.IGameSessionRepository sessions,
    IConfiguration configuration)
{
    public async Task<DubbingRenderJobResponse> EnqueueSceneAsync(string roomCode, GuestIdentity identity, int sceneIndex, CancellationToken ct)
    {
        var room = await rooms.GetByCodeAsync(roomCode, ct);
        if (room is null || room.Status != RoomStatus.InGame || room.GameSetup.GameId != "dubbing")
            throw new MediaValidationException("dubbing.room_not_found");
        if (!room.Members.Any(x => x.IdentityId == identity.Id))
            throw new MediaValidationException("dubbing.room_access_denied");
        var session = await sessions.GetByRoomIdAsync(room.Id, ct);
        if (session is null || session.GameId != "dubbing" ||
            !session.State.TryGetProperty("phase", out var phase) || phase.GetString() != "completed")
            throw new MediaValidationException("dubbing.session_not_completed");

        // All connected viewers enter the results phase together. Reuse an already
        // completed render so a late/reconnected controller cannot enqueue it again.
        await using (var completed = dataSource.CreateCommand("""
            SELECT id, status FROM dubbing_render_jobs
            WHERE room_id = @room AND scene_index = @scene AND status = 'completed'
            ORDER BY completed_at DESC LIMIT 1
            """))
        {
            completed.Parameters.AddWithValue("room", room.Id);
            completed.Parameters.AddWithValue("scene", sceneIndex);
            await using var reader = await completed.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
                return new DubbingRenderJobResponse(reader.GetGuid(0), sceneIndex, reader.GetString(1));
        }

        await using var enqueue = dataSource.CreateCommand("""
            INSERT INTO dubbing_render_jobs (id, room_id, room_code, scene_index, status, created_at, updated_at)
            VALUES (@id, @room, @code, @scene, 'queued', now(), now())
            ON CONFLICT (room_id, scene_index) WHERE status IN ('queued', 'processing')
            DO UPDATE SET updated_at = now()
            RETURNING id, status
            """);
        enqueue.Parameters.AddWithValue("id", Guid.NewGuid());
        enqueue.Parameters.AddWithValue("room", room.Id);
        enqueue.Parameters.AddWithValue("code", room.Code);
        enqueue.Parameters.AddWithValue("scene", sceneIndex);
        await using var queued = await enqueue.ExecuteReaderAsync(ct);
        await queued.ReadAsync(ct);
        return new DubbingRenderJobResponse(queued.GetGuid(0), sceneIndex, queued.GetString(1));
    }

    public async Task<DubbingRenderJobResponse?> GetJobAsync(string roomCode, Guid jobId, GuestIdentity identity, CancellationToken ct)
    {
        var room = await rooms.GetByCodeAsync(roomCode, ct);
        if (room is null || !room.Members.Any(x => x.IdentityId == identity.Id)) return null;
        await using var command = dataSource.CreateCommand("""
            SELECT scene_index, status, error_code FROM dubbing_render_jobs WHERE id = @id AND room_id = @room
            """);
        command.Parameters.AddWithValue("id", jobId);
        command.Parameters.AddWithValue("room", room.Id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new DubbingRenderJobResponse(jobId, reader.GetInt32(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2))
            : null;
    }

    public async Task<bool> ProcessNextJobAsync(CancellationToken ct)
    {
        Guid jobId; string roomCode; int sceneIndex; var leaseToken = Guid.NewGuid();
        await using (var connection = await dataSource.OpenConnectionAsync(ct))
        await using (var transaction = await connection.BeginTransactionAsync(ct))
        {
            await using (var expire = new NpgsqlCommand("""
                UPDATE dubbing_render_jobs
                SET status = 'failed', error_code = 'dubbing.render_lease_expired',
                    updated_at = now(), completed_at = now(), lease_token = NULL, lease_expires_at = NULL
                WHERE status = 'processing' AND lease_expires_at < now() AND attempts >= max_attempts
                """, connection, transaction))
                await expire.ExecuteNonQueryAsync(ct);

            await using var claim = new NpgsqlCommand("""
                SELECT id, room_code, scene_index FROM dubbing_render_jobs
                WHERE status = 'queued'
                   OR (status = 'processing' AND lease_expires_at < now() AND attempts < max_attempts)
                ORDER BY created_at LIMIT 1 FOR UPDATE SKIP LOCKED
                """, connection, transaction);
            await using var reader = await claim.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return false;
            jobId = reader.GetGuid(0); roomCode = reader.GetString(1); sceneIndex = reader.GetInt32(2);
            await reader.CloseAsync();
            await using var update = new NpgsqlCommand("""
                UPDATE dubbing_render_jobs
                SET status = 'processing', processing_started_at = now(),
                    lease_expires_at = now() + interval '10 minutes',
                    lease_token = @token, attempts = attempts + 1,
                    updated_at = now(), error_code = NULL
                WHERE id = @id
                """, connection, transaction);
            update.Parameters.AddWithValue("id", jobId);
            update.Parameters.AddWithValue("token", leaseToken);
            await update.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
        }
        try
        {
            await ComposeSceneInternalAsync(roomCode, sceneIndex, ct);
            await using var done = dataSource.CreateCommand("""
                UPDATE dubbing_render_jobs
                SET status = 'completed', error_code = NULL, updated_at = now(), completed_at = now(),
                    lease_token = NULL, lease_expires_at = NULL
                WHERE id = @id AND status = 'processing' AND lease_token = @token
                """);
            done.Parameters.AddWithValue("id", jobId);
            done.Parameters.AddWithValue("token", leaseToken);
            await done.ExecuteNonQueryAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await using var retry = dataSource.CreateCommand("""
                UPDATE dubbing_render_jobs
                SET status = CASE WHEN attempts < max_attempts THEN 'queued' ELSE 'failed' END,
                    error_code = 'dubbing.render_cancelled', updated_at = now(),
                    completed_at = CASE WHEN attempts < max_attempts THEN NULL ELSE now() END,
                    lease_token = NULL, lease_expires_at = NULL
                WHERE id = @id AND lease_token = @token
                """);
            retry.Parameters.AddWithValue("id", jobId);
            retry.Parameters.AddWithValue("token", leaseToken);
            await retry.ExecuteNonQueryAsync(CancellationToken.None);
            throw;
        }
        catch (Exception)
        {
            await using var retry = dataSource.CreateCommand("""
                UPDATE dubbing_render_jobs
                SET status = CASE WHEN attempts < max_attempts THEN 'queued' ELSE 'failed' END,
                    error_code = 'dubbing.render_failed', updated_at = now(),
                    completed_at = CASE WHEN attempts < max_attempts THEN NULL ELSE now() END,
                    lease_token = NULL, lease_expires_at = NULL
                WHERE id = @id AND lease_token = @token
                """);
            retry.Parameters.AddWithValue("id", jobId);
            retry.Parameters.AddWithValue("token", leaseToken);
            await retry.ExecuteNonQueryAsync(CancellationToken.None);
        }
        return true;
    }

    private async Task<DubbingRenderResponse> ComposeSceneInternalAsync(string roomCode, int sceneIndex, CancellationToken ct)
    {
        var room = await rooms.GetByCodeAsync(roomCode, ct);
        if (room is null || room.Status != RoomStatus.InGame || room.GameSetup.GameId != "dubbing")
            throw new MediaValidationException("dubbing.room_not_found");
        var session = await sessions.GetByRoomIdAsync(room.Id, ct);
        if (session is null || session.GameId != "dubbing" ||
            !session.State.TryGetProperty("phase", out var phase) || phase.GetString() != "completed")
            throw new MediaValidationException("dubbing.session_not_completed");

        var pack = room.GameSetup.ContentPacks?.SingleOrDefault(x => x.ContentTypeId == "dubbing.scenes");
        if (pack?.Payload is not { } payload)
            throw new MediaValidationException("dubbing.scene_not_found");
        JsonElement scene;
        if (payload.TryGetProperty("scene", out var singleScene))
        {
            if (sceneIndex != 0) throw new MediaValidationException("dubbing.scene_not_found");
            scene = singleScene;
        }
        else if (payload.TryGetProperty("scenes", out var legacyScenes) &&
                 legacyScenes.ValueKind == JsonValueKind.Array &&
                 sceneIndex >= 0 && sceneIndex < legacyScenes.GetArrayLength())
            scene = legacyScenes[sceneIndex];
        else
            throw new MediaValidationException("dubbing.scene_not_found");
        var videoId = Guid.Parse(scene.GetProperty("video").GetProperty("mediaAssetId").GetString()!);
        Guid? backgroundAudioId = null;
        var backgroundVolume = 0.85;
        if (scene.TryGetProperty("audio", out var audio) && audio.ValueKind == JsonValueKind.Object)
        {
            if (audio.TryGetProperty("background", out var backgroundTrack) &&
                backgroundTrack.ValueKind == JsonValueKind.Object &&
                backgroundTrack.TryGetProperty("mediaAssetId", out var nestedBackgroundId) &&
                Guid.TryParse(nestedBackgroundId.GetString(), out var nestedBackgroundAssetId))
                backgroundAudioId = nestedBackgroundAssetId;
            else if (audio.TryGetProperty("backgroundMediaAssetId", out var legacyBackgroundId) &&
                     Guid.TryParse(legacyBackgroundId.GetString(), out var legacyBackgroundAssetId))
                backgroundAudioId = legacyBackgroundAssetId;
            if (audio.TryGetProperty("backgroundVolume", out var volume) && volume.TryGetDouble(out var parsedVolume))
                backgroundVolume = Math.Clamp(parsedVolume, 0d, 1.5d);
        }
        var offsets = scene.GetProperty("lines").EnumerateArray().ToDictionary(
            x => x.GetProperty("id").GetString()!,
            x => x.GetProperty("startMs").GetInt32(),
            StringComparer.Ordinal);

        var takes = new List<(Guid Id, string StorageKey, string LineId)>();
        await using (var command = dataSource.CreateCommand("""
            SELECT DISTINCT ON (member_id, line_id) id, storage_key, line_id
            FROM dubbing_takes
            WHERE room_id = @room AND scene_index = @scene AND submitted = true
            ORDER BY member_id, line_id, created_at DESC
            """))
        {
            command.Parameters.AddWithValue("room", room.Id);
            command.Parameters.AddWithValue("scene", sceneIndex);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                takes.Add((reader.GetGuid(0), reader.GetString(1), reader.GetString(2)));
        }
        if (takes.Count == 0) throw new MediaValidationException("dubbing.no_recordings");

        string videoKey;
        await using (var command = dataSource.CreateCommand("SELECT storage_key FROM media_assets WHERE id = @id"))
        {
            command.Parameters.AddWithValue("id", videoId);
            videoKey = await command.ExecuteScalarAsync(ct) as string
                ?? throw new MediaValidationException("dubbing.source_video_missing");
        }

        var workDir = Path.Combine(Path.GetTempPath(), "okparty-dubbing", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        var outputPath = Path.Combine(workDir, "dubbed.mp4");
        var inputPaths = new List<string>();
        try
        {
            var videoPath = Path.Combine(workDir, "source-video");
            await CopyToFileAsync(videoKey, videoPath, ct);
            inputPaths.Add(videoPath);
            foreach (var take in takes)
            {
                var path = Path.Combine(workDir, take.Id.ToString("N") + ".audio");
                await CopyToFileAsync(take.StorageKey, path, ct);
                inputPaths.Add(path);
            }
            string? backgroundPath = null;
            if (backgroundAudioId is { } backgroundId)
            {
                string? backgroundKey;
                await using (var command = dataSource.CreateCommand("SELECT storage_key FROM media_assets WHERE id = @id"))
                {
                    command.Parameters.AddWithValue("id", backgroundId);
                    backgroundKey = await command.ExecuteScalarAsync(ct) as string;
                }
                if (backgroundKey is null)
                    throw new MediaValidationException("dubbing.background_audio_missing");
                backgroundPath = Path.Combine(workDir, "background-audio");
                await CopyToFileAsync(backgroundKey, backgroundPath, ct);
                inputPaths.Add(backgroundPath);
            }

            var filters = new List<string>();
            for (var index = 0; index < takes.Count; index++)
            {
                var delay = offsets.TryGetValue(takes[index].LineId, out var ms) ? Math.Max(0, ms) : 0;
                filters.Add($"[{index + 1}:a]adelay={delay}|{delay},volume=1.0[a{index}]");
            }
            var mixInputs = Enumerable.Range(0, takes.Count).Select(i => $"[a{i}]").ToList();
            if (backgroundPath is not null)
            {
                var backgroundInputIndex = takes.Count + 1;
                filters.Add($"[{backgroundInputIndex}:a]volume={backgroundVolume.ToString(System.Globalization.CultureInfo.InvariantCulture)}[background]");
                mixInputs.Add("[background]");
            }
            filters.Add($"{string.Concat(mixInputs)}amix=inputs={mixInputs.Count}:duration=longest:dropout_transition=0[mixed]");
            filters.Add("[mixed]apad[aout]");
            var filter = string.Join(";", filters);

            var ffmpeg = configuration["Dubbing:FFmpegPath"] ?? "ffmpeg";
            var start = new ProcessStartInfo(ffmpeg)
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var path in inputPaths) { start.ArgumentList.Add("-i"); start.ArgumentList.Add(path); }
            start.ArgumentList.Add("-filter_complex"); start.ArgumentList.Add(filter);
            start.ArgumentList.Add("-map"); start.ArgumentList.Add("0:v:0");
            start.ArgumentList.Add("-map"); start.ArgumentList.Add("[aout]");
            start.ArgumentList.Add("-c:v"); start.ArgumentList.Add("libx264");
            start.ArgumentList.Add("-preset"); start.ArgumentList.Add("veryfast");
            start.ArgumentList.Add("-crf"); start.ArgumentList.Add("23");
            start.ArgumentList.Add("-c:a"); start.ArgumentList.Add("aac");
            start.ArgumentList.Add("-b:a"); start.ArgumentList.Add("192k");
            start.ArgumentList.Add("-movflags"); start.ArgumentList.Add("+faststart");
            start.ArgumentList.Add("-shortest");
            const long maxOutputBytes = 500L * 1024 * 1024;
            start.ArgumentList.Add("-fs"); start.ArgumentList.Add(maxOutputBytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
            start.ArgumentList.Add("-y"); start.ArgumentList.Add(outputPath);

            using var process = Process.Start(start) ?? throw new MediaValidationException("dubbing.ffmpeg_unavailable");
            var stderrTask = process.StandardError.ReadToEndAsync();
            using var renderTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            renderTimeout.CancelAfter(TimeSpan.FromMinutes(8));
            try { await process.WaitForExitAsync(renderTimeout.Token); }
            catch
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                throw;
            }
            var stderr = await stderrTask;
            if (process.ExitCode != 0 || !File.Exists(outputPath))
                throw new MediaValidationException("dubbing.composition_failed: " + stderr[..Math.Min(stderr.Length, 600)]);

            var info = new FileInfo(outputPath);
            const long maxFinalVideoBytes = 500L * 1024 * 1024;
            if (info.Length >= maxFinalVideoBytes)
                throw new MediaValidationException("dubbing.render_output_too_large");

            var renderId = Guid.NewGuid();
            var storageKey = $"dubbing/{room.Id}/renders/{renderId:N}.mp4";
            await using (var stream = File.OpenRead(outputPath))
                await storage.SaveAsync(storageKey, stream, ct);
            var fileName = $"okparty-dubbing-scene-{sceneIndex + 1}.mp4";
            string? replacedStorageKey = null;
            try
            {
                await using (var findPrevious = dataSource.CreateCommand("""
                    SELECT storage_key FROM dubbing_renders WHERE room_id = @room AND scene_index = @scene
                    """))
                {
                    findPrevious.Parameters.AddWithValue("room", room.Id);
                    findPrevious.Parameters.AddWithValue("scene", sceneIndex);
                    replacedStorageKey = await findPrevious.ExecuteScalarAsync(ct) as string;
                }
                await using var insert = dataSource.CreateCommand("""
                    INSERT INTO dubbing_renders (id, room_id, scene_index, storage_key, file_name, size_bytes, created_at)
                    VALUES (@id, @room, @scene, @key, @name, @size, now())
                    ON CONFLICT (room_id, scene_index) DO UPDATE SET
                        id = EXCLUDED.id, storage_key = EXCLUDED.storage_key,
                        file_name = EXCLUDED.file_name, size_bytes = EXCLUDED.size_bytes, created_at = now()
                    """);
                insert.Parameters.AddWithValue("id", renderId);
                insert.Parameters.AddWithValue("room", room.Id);
                insert.Parameters.AddWithValue("scene", sceneIndex);
                insert.Parameters.AddWithValue("key", storageKey);
                insert.Parameters.AddWithValue("name", fileName);
                insert.Parameters.AddWithValue("size", info.Length);
                await insert.ExecuteNonQueryAsync(ct);
            }
            catch
            {
                await storage.DeleteAsync(storageKey, CancellationToken.None);
                throw;
            }
            if (!string.IsNullOrWhiteSpace(replacedStorageKey) && replacedStorageKey != storageKey)
                await storage.DeleteAsync(replacedStorageKey, ct);
            return new DubbingRenderResponse(renderId, sceneIndex, fileName, info.Length, DateTimeOffset.UtcNow);
        }
        finally
        {
            try { Directory.Delete(workDir, recursive: true); } catch { }
        }
    }

    public async Task<MediaFileResult?> OpenRenderAsync(string roomCode, int sceneIndex, GuestIdentity identity, CancellationToken ct)
    {
        var room = await rooms.GetByCodeAsync(roomCode, ct);
        if (room is null || !room.Members.Any(x => x.IdentityId == identity.Id)) return null;
        string? key = null;
        string? name = null;
        long size = 0;
        await using (var command = dataSource.CreateCommand("""
            SELECT storage_key, file_name, size_bytes FROM dubbing_renders
            WHERE room_id = @room AND scene_index = @scene
            """))
        {
            command.Parameters.AddWithValue("room", room.Id);
            command.Parameters.AddWithValue("scene", sceneIndex);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            key = reader.GetString(0); name = reader.GetString(1); size = reader.GetInt64(2);
        }
        var stream = await storage.OpenReadAsync(key!, ct);
        return stream is null ? null : new MediaFileResult(stream, "video/mp4", name!, size);
    }

    private async Task CopyToFileAsync(string storageKey, string path, CancellationToken ct)
    {
        var source = await storage.OpenReadAsync(storageKey, ct)
            ?? throw new MediaValidationException("dubbing.media_file_missing");
        await using (source)
        await using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous))
            await source.CopyToAsync(target, ct);
    }
}
