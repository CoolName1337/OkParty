using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using OkParty.Api.Rooms;
using OkParty.Contracts.Games;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Games;

public sealed record SubmitGameCommandRequest(string MemberId, string CommandId, long ExpectedVersion, string CommandType, JsonElement Payload);
public sealed record GameCommandResponse(bool Accepted, string? ErrorCode, long? Version, JsonElement? State, bool Replayed = false);

public sealed class GameCommandService(
    IRoomRepository rooms, GameCatalog games, IGameSessionRepository sessions,
    IHubContext<RoomHub> hub)
{
    public async Task<GameCommandResponse> SubmitAsync(string roomCode, SubmitGameCommandRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.MemberId) || string.IsNullOrWhiteSpace(request.CommandId) ||
            request.CommandId.Length > 128 || string.IsNullOrWhiteSpace(request.CommandType))
            return new(false, "command.invalid_request", null, null);

        var room = await rooms.GetByCodeAsync(roomCode, ct);
        if (room is null) return new(false, "room.not_found", null, null);
        if (room.Status != RoomStatus.InGame) return new(false, "room.not_in_game", null, null);
        var member = room.Members.SingleOrDefault(x => x.MemberId == request.MemberId);
        if (member is null || member.Role != RoomRole.Player && !(member.Role == RoomRole.Host && room.GameSetup.HostParticipatesAsPlayer))
            return new(false, "room.not_a_player", null, null);

        var replay = await sessions.GetCommandResultAsync(room.Id, request.CommandId, ct);
        if (replay is not null)
        {
            var prior = JsonSerializer.Deserialize<GameCommandResponse>(replay);
            return prior is null ? new(false, "command.replay_unavailable", null, null) : prior with { Replayed = true };
        }

        var session = await sessions.GetByRoomIdAsync(room.Id, ct);
        if (session is null) return new(false, "game.session_not_found", null, null);
        if (request.ExpectedVersion != session.Version)
            return new(false, "game.version_conflict", session.Version, null);

        var module = games.GetModule(session.GameId);
        if (module is null) return new(false, "game.module_not_registered", null, null);
        var context = new GameCommandContext(room.Id, room.Id, request.MemberId, request.CommandId,
            request.ExpectedVersion, DateTimeOffset.UtcNow);
        var result = module.HandleCommand(session.State, context, request.CommandType, request.Payload);
        if (!result.Accepted) return new(false, result.ErrorCode ?? "game.command_rejected", session.Version, null);

        var next = session with { Version = session.Version + 1, State = result.State.Clone() };
        var response = new GameCommandResponse(true, null, next.Version,
            module.ProjectState(next.State, new GameViewer(request.MemberId, member.Role.ToString())));
        var committed = await sessions.TryCommitCommandAsync(next, session.Version, request.CommandId,
            JsonSerializer.Serialize(response), ct);
        if (!committed)
        {
            var duplicate = await sessions.GetCommandResultAsync(room.Id, request.CommandId, ct);
            if (duplicate is not null)
            {
                var prior = JsonSerializer.Deserialize<GameCommandResponse>(duplicate);
                return prior is null ? new(false, "command.replay_unavailable", null, null) : prior with { Replayed = true };
            }
            var latest = await sessions.GetByRoomIdAsync(room.Id, ct);
            return new(false, "game.version_conflict", latest?.Version, null);
        }

        // Persistence is authoritative. A transient SignalR failure must not report the committed command as failed.
        try
        {
            foreach (var gameEvent in result.Events)
            {
                if (gameEvent.IsPrivate && gameEvent.RecipientMemberId is not null)
                    await hub.Clients.Group($"member:{gameEvent.RecipientMemberId}").SendAsync("GameEvent",
                        new { roomId = room.Id, version = next.Version, type = gameEvent.EventType, payload = gameEvent.Payload }, ct);
                else if (!gameEvent.IsPrivate)
                    await hub.Clients.Group($"room:{room.Id}").SendAsync("GameEvent",
                        new { roomId = room.Id, version = next.Version, type = gameEvent.EventType, payload = gameEvent.Payload }, ct);
            }
            await hub.Clients.Group($"room:{room.Id}").SendAsync("GameVersionAdvanced",
                new { roomId = room.Id, version = next.Version }, ct);
        }
        catch (Exception ex) { Console.Error.WriteLine($"Realtime command notification failed for room {room.Id}, version {next.Version}: {ex}"); }
        return response;
    }
}
