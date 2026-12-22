using System.Text.Json;
using System.Diagnostics;
using OkParty.Api.Rooms;
using OkParty.Api.Media;
using OkParty.Contracts.Games;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Games;

public sealed record SubmitGameCommandRequest(string CommandId, long ExpectedVersion, string CommandType, JsonElement Payload);
public sealed record GameCommandResponse(bool Accepted, string? ErrorCode, long? Version, JsonElement? State, bool Replayed = false);

public sealed class GameCommandService(
    IRoomRepository rooms, IRoomLock roomLock, GameCatalog games, IGameSessionRepository sessions, IGameTimerQueue timers, MediaStateProjector mediaProjector, DubbingRecordingService dubbingRecordings)
{
    public async Task<GameCommandResponse> SubmitAsync(string roomCode, string memberId, SubmitGameCommandRequest request, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var outcome = "exception";
        try
        {
            var response = await SubmitCoreAsync(roomCode, memberId, request, ct);
            outcome = response.Accepted ? "accepted" : "rejected";
            return response;
        }
        finally
        {
            GameCommandMetrics.GameCommandProcessingSeconds.WithLabels(outcome).Observe(stopwatch.Elapsed.TotalSeconds);
        }
    }

    private async Task<GameCommandResponse> SubmitCoreAsync(string roomCode, string memberId, SubmitGameCommandRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(memberId) || string.IsNullOrWhiteSpace(request.CommandId) ||
            request.CommandId.Length > 128 || string.IsNullOrWhiteSpace(request.CommandType))
            return new(false, "command.invalid_request", null, null);

        var initial = await rooms.GetByCodeAsync(roomCode, ct);
        if (initial is null) return new(false, "room.not_found", null, null);
        await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
        var room = await rooms.GetByIdAsync(initial.Id, ct);
        if (room is null) return new(false, "room.not_found", null, null);
        if (room.Status != RoomStatus.InGame) return new(false, "room.not_in_game", null, null);
        var member = room.Members.SingleOrDefault(x => x.MemberId == memberId);
        var isHostControl = request.CommandType.StartsWith("alias.host.", StringComparison.Ordinal)
            || request.CommandType.StartsWith("quiz.host.", StringComparison.Ordinal)
            || request.CommandType.StartsWith("whoami.host.", StringComparison.Ordinal)
            || request.CommandType.StartsWith("jeopardy.host.", StringComparison.Ordinal)
            || request.CommandType.StartsWith("dubbing.host.", StringComparison.Ordinal);
        var isJeopardy = string.Equals(room.GameSetup.GameId, "jeopardy", StringComparison.OrdinalIgnoreCase);
        var isJeopardySelect = isJeopardy && request.CommandType == "jeopardy.select";
        var isPlayingMember = member is not null && !member.IsBigScreen &&
            (member.Role == RoomRole.Player || member.Role == RoomRole.Host && room.GameSetup.HostParticipatesAsPlayer);
        if (member is null)
            return new(false, "room.not_a_player", null, null);
        if (isJeopardy)
        {
            var gameRole = member.GameRole?.ToLowerInvariant();
            if (member.IsBigScreen || gameRole is not ("host" or "player") ||
                isHostControl && gameRole != "host" ||
                !isHostControl && !isJeopardySelect && gameRole != "player" ||
                isJeopardySelect && gameRole is not ("host" or "player"))
                return new(false, "room.game_role_required", null, null);
        }
        else if (isHostControl && member.Role != RoomRole.Host || !isHostControl && !isPlayingMember)
            return new(false, "room.not_a_player", null, null);

        var idempotencyKey = $"{memberId}:{request.CommandId}";
        var replay = await sessions.GetCommandResultAsync(room.Id, idempotencyKey, ct);
        if (replay is not null) return Replay(replay);

        var session = await sessions.GetByRoomIdAsync(room.Id, ct);
        if (session is null) return new(false, "game.session_not_found", null, null);
        if (request.ExpectedVersion != session.Version)
            return new(false, "game.version_conflict", session.Version, null);

        var module = games.GetModule(session.GameId);
        if (module is null) return new(false, "game.module_not_registered", null, null);
        return await ExecuteAsync(room, session, module, memberId, idempotencyKey,
            request.ExpectedVersion, request.CommandType, request.Payload, ct);
    }

    /// <summary>Called by the server timer worker; timeout commands are not accepted from clients.</summary>
    public async Task ProcessDueTimerAsync(string roomId, CancellationToken ct)
    {
        var initial = await rooms.GetByIdAsync(roomId, ct);
        if (initial is null)
        {
            await timers.RemoveAsync(roomId, ct);
            return;
        }
        await using var lease = await roomLock.AcquireAsync(roomId, ct);
        var room = await rooms.GetByIdAsync(roomId, ct);
        if (room is null || room.Status != RoomStatus.InGame)
        {
            await timers.RemoveAsync(roomId, ct);
            return;
        }

        var session = await sessions.GetByRoomIdAsync(roomId, ct);
        if (session is null)
        {
            await timers.RemoveAsync(roomId, ct);
            return;
        }

        var module = games.GetModule(session.GameId);
        if (module is null)
        {
            await timers.RemoveAsync(roomId, ct);
            return;
        }

        var scheduledAction = module.GetNextScheduledAction(session.State);
        if (scheduledAction is null)
        {
            await timers.RemoveAsync(roomId, ct);
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (scheduledAction.DueAt > now)
        {
            await timers.ScheduleAsync(roomId, scheduledAction.DueAt, ct);
            return;
        }

        var commandId = $"timer:{session.Version}:{scheduledAction.ActionId}";
        var result = await ExecuteAsync(room, session, module, "__system__", commandId,
            session.Version, scheduledAction.CommandType, scheduledAction.Payload, ct, isSystem: true);

        if (!result.Accepted)
        {
            var latest = await sessions.GetByRoomIdAsync(roomId, ct);
            var latestAction = latest is null ? null : module.GetNextScheduledAction(latest.State);
            if (latestAction is null) await timers.RemoveAsync(roomId, ct);
            else await timers.ScheduleAsync(roomId, latestAction.DueAt > now ? latestAction.DueAt : now.AddSeconds(1), ct);
        }
    }

    private async Task<GameCommandResponse> ExecuteAsync(
        Room room, GameSession session, IGameModule module,
        string actorMemberId, string commandId, long expectedVersion,
        string commandType, JsonElement payload, CancellationToken ct, bool isSystem = false)
    {
        Guid? pendingTakeId = null;
        string? pendingLineId = null;
        var pendingSceneIndex = session.State.TryGetProperty("sceneIndex", out var sceneValue) && sceneValue.TryGetInt32(out var parsedScene) ? parsedScene : 0;
        if (commandType == "dubbing.recording.submit")
        {
            if (payload.TryGetProperty("mediaAssetId", out var takeValue) && takeValue.ValueKind == JsonValueKind.String && Guid.TryParse(takeValue.GetString(), out var takeId))
                pendingTakeId = takeId;
            if (payload.TryGetProperty("lineId", out var lineValue) && lineValue.ValueKind == JsonValueKind.String) pendingLineId = lineValue.GetString();
            if (pendingTakeId is null || string.IsNullOrWhiteSpace(pendingLineId) ||
                !await dubbingRecordings.IsOwnedByMemberAsync(room.Id, actorMemberId, pendingTakeId.Value, pendingLineId, pendingSceneIndex, ct))
            {
                if (pendingTakeId is { } invalidTake) await dubbingRecordings.DeletePendingTakeAsync(room.Id, actorMemberId, invalidTake, ct);
                return new(false, "dubbing.recording.take_not_owned", session.Version, null);
            }
        }

        var actorMember = isSystem ? null : room.Members.Single(x => x.MemberId == actorMemberId);
        var actorRole = isSystem ? "system" : session.GameId == "jeopardy"
            ? actorMember!.GameRole ?? "none" : actorMember!.Role.ToString();
        var context = new GameCommandContext(room.Id, room.Id, actorMemberId, commandId,
            expectedVersion, DateTimeOffset.UtcNow, actorRole);
        var result = module.HandleCommand(session.State, context, commandType, payload);
        if (!result.Accepted)
        {
            if (pendingTakeId is { } rejectedTake) await dubbingRecordings.DeletePendingTakeAsync(room.Id, actorMemberId, rejectedTake, ct);
            return new(false, result.ErrorCode ?? "game.command_rejected", session.Version, null);
        }

        var next = session with { Version = session.Version + 1, State = result.State.Clone() };
        var viewerMember = isSystem ? null : room.Members.Single(x => x.MemberId == actorMemberId);
        var viewerRole = isSystem ? "system" : session.GameId == "dubbing" && viewerMember!.Role == RoomRole.Host
            ? viewerMember.IsBigScreen ? "HostBigScreen" : "Host"
            : session.GameId == "jeopardy" ? viewerMember!.GameRole ?? "none"
            : viewerMember!.IsBigScreen ? "BigScreen" : viewerMember.Role.ToString();
        var viewer = new GameViewer(actorMemberId, viewerRole);
        var projected = module.ProjectState(next.State, viewer);
        if (!isSystem) projected = mediaProjector.Project(projected, room.Id, actorMemberId);
        var response = new GameCommandResponse(true, null, next.Version, projected);
        var nextAction = module.GetNextScheduledAction(next.State);
        var outboxEvents = result.Events
            .Append(nextAction is null
                ? new GameEvent("platform.timer_cancelled", JsonSerializer.SerializeToElement(new { }))
                : new GameEvent("platform.timer_scheduled", JsonSerializer.SerializeToElement(new { dueAtUnixMs = nextAction.DueAt.ToUnixTimeMilliseconds() })))
            .Append(new GameEvent("platform.version_advanced", JsonSerializer.SerializeToElement(new { })))
            .Select(gameEvent => new
            {
                roomId = room.Id,
                version = next.Version,
                eventType = gameEvent.EventType,
                payload = gameEvent.Payload.GetRawText(),
                isPrivate = gameEvent.IsPrivate,
                recipientMemberId = gameEvent.RecipientMemberId
            }).ToArray();

        var committed = await sessions.TryCommitCommandAsync(next, session.Version, commandId,
            JsonSerializer.Serialize(response), JsonSerializer.Serialize(outboxEvents), ct);
        if (!committed)
        {
            var duplicate = await sessions.GetCommandResultAsync(room.Id, commandId, ct);
            if (duplicate is not null) return Replay(duplicate);
            var latest = await sessions.GetByRoomIdAsync(room.Id, ct);
            if (pendingTakeId is { } conflictedTake) await dubbingRecordings.DeletePendingTakeAsync(room.Id, actorMemberId, conflictedTake, ct);
            return new(false, "game.version_conflict", latest?.Version, null);
        }
        if (pendingTakeId is { } acceptedTake && pendingLineId is { } acceptedLine)
            await dubbingRecordings.ConfirmTakeAsync(room.Id, actorMemberId, acceptedTake, acceptedLine, pendingSceneIndex, ct);
        return response;
    }

    private static GameCommandResponse Replay(string json)
    {
        var prior = JsonSerializer.Deserialize<GameCommandResponse>(json);
        return prior is null
            ? new(false, "command.replay_unavailable", null, null)
            : prior with { Replayed = true };
    }
}
