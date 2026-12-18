using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using OkParty.Api.Games;
using OkParty.Contracts.Games;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Rooms;

/// <summary>
/// Coordinates the platform launch protocol. Game modules decide game rules; this service
/// owns host authorization, participant selection, lifecycle transition and session storage.
/// </summary>
public sealed class RoomLaunchService(
    IRoomRepository rooms,
    GameCatalog games,
    IGameSessionRepository sessions,
    IHubContext<RoomHub> hub)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> RoomGates = new(StringComparer.Ordinal);

    public async Task<LaunchRoomResult> StartAsync(string roomCode, string requesterMemberId, CancellationToken ct)
    {
        var room = await rooms.GetByCodeAsync(roomCode, ct);
        if (room is null) return LaunchRoomResult.NotFound();
        var gate = RoomGates.GetOrAdd(room.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (room.Status != RoomStatus.Waiting)
                return LaunchRoomResult.Conflict("room.not_waiting");
            if (requesterMemberId != room.HostMemberId)
                return LaunchRoomResult.Forbidden("room.host_only");

            var module = games.GetModule(room.GameSetup.GameId);
            if (module is null) return LaunchRoomResult.Conflict("game.module_not_registered");

            var participants = room.Members
                .Where(member => member.Role == RoomRole.Player)
                .Select(member => new GameParticipant(member.MemberId, member.DisplayName))
                .ToList();
            if (room.GameSetup.HostParticipatesAsPlayer)
            {
                var host = room.Members.Single(member => member.MemberId == room.HostMemberId);
                participants.Insert(0, new GameParticipant(host.MemberId, host.DisplayName));
            }

            var validation = games.ValidateSetup(
                room.GameSetup.GameId,
                room.GameSetup.PresetId ?? string.Empty,
                participants.Count,
                room.GameSetup.HostParticipatesAsPlayer,
                room.GameSetup.AllowSpectators,
                room.GameSetup.Settings);
            if (!validation.IsValid)
                return LaunchRoomResult.Conflict(validation.ErrorCode ?? "game.setup_invalid");

            var startedAt = DateTimeOffset.UtcNow;
            var gameResult = module.Start(
                new GameStartContext(room.Id, participants, startedAt),
                validation.NormalizedSettings);
            if (!gameResult.Accepted)
                return LaunchRoomResult.Conflict(gameResult.ErrorCode ?? "game.start_rejected");

            // Room.Start repeats host and player-bound checks and is the authoritative lifecycle transition.
            try { room.Start(requesterMemberId); }
            catch (InvalidOperationException ex) { return LaunchRoomResult.Conflict(ex.Message); }

            var session = new GameSession(
                room.Id, module.GameId, module.ContractVersion, 1,
                startedAt, gameResult.InitialState.Clone(), gameResult.Events);
            await sessions.SaveAsync(session, ct);

            await hub.Clients.Group($"room:{room.Id}").SendAsync(
                "RoomGameStarted",
                new { roomId = room.Id, gameId = module.GameId, version = session.Version, startedAt },
                ct);

            foreach (var gameEvent in gameResult.Events.Where(item => !item.IsPrivate))
            {
                await hub.Clients.Group($"room:{room.Id}").SendAsync(
                    "GameEvent",
                    new { roomId = room.Id, version = session.Version, type = gameEvent.EventType, payload = gameEvent.Payload },
                    ct);
            }

            // Private start events are deliberately not broadcast to the room group.
            // A recipient-scoped delivery channel will be added with authenticated member connections.
            return LaunchRoomResult.Started(session);
        }
        finally { gate.Release(); }
    }

    public async Task<GameSessionResponse?> GetSessionAsync(string roomCode, string memberId, CancellationToken ct)
    {
        var room = await rooms.GetByCodeAsync(roomCode, ct);
        if (room is null || room.Status != RoomStatus.InGame ||
            room.Members.All(member => member.MemberId != memberId))
            return null;
        var session = await sessions.GetByRoomIdAsync(room.Id, ct);
        if (session is null) return null;
        var module = games.GetModule(session.GameId);
        if (module is null) return null;
        var member = room.Members.Single(x => x.MemberId == memberId);
        var viewer = new GameViewer(memberId, member.Role.ToString());
        var projected = module.ProjectState(session.State, viewer);
        return new GameSessionResponse(session.RoomId, session.GameId, session.ContractVersion,
            session.Version, session.StartedAt, projected);
    }
}

public sealed record LaunchRoomResult(bool Success, int StatusCode, string? ErrorCode, GameSession? Session)
{
    public static LaunchRoomResult Started(GameSession session) => new(true, 200, null, session);
    public static LaunchRoomResult NotFound() => new(false, 404, "room.not_found", null);
    public static LaunchRoomResult Forbidden(string code) => new(false, 403, code, null);
    public static LaunchRoomResult Conflict(string code) => new(false, 409, code, null);
}
