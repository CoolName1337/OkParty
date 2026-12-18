using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using OkParty.Api.Games;
using OkParty.Contracts.Games;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Rooms;

public sealed class RoomLaunchService(
    IRoomRepository rooms, GameCatalog games, IGameSessionRepository sessions,
    IHubContext<RoomHub> hub)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> RoomGates = new(StringComparer.Ordinal);

    public async Task<LaunchRoomResult> StartAsync(string roomCode, string requesterMemberId, CancellationToken ct)
    {
        var initial = await rooms.GetByCodeAsync(roomCode, ct);
        if (initial is null) return LaunchRoomResult.NotFound();
        var gate = RoomGates.GetOrAdd(initial.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            // Reload after acquiring the process-local gate to avoid using an old aggregate snapshot.
            var room = await rooms.GetByIdAsync(initial.Id, ct);
            if (room is null) return LaunchRoomResult.NotFound();
            if (room.Status != RoomStatus.Waiting) return LaunchRoomResult.Conflict("room.not_waiting");
            if (requesterMemberId != room.HostMemberId) return LaunchRoomResult.Forbidden("room.host_only");

            var module = games.GetModule(room.GameSetup.GameId);
            if (module is null) return LaunchRoomResult.Conflict("game.module_not_registered");
            var participants = room.Members.Where(x => x.Role == RoomRole.Player)
                .Select(x => new GameParticipant(x.MemberId, x.DisplayName)).ToList();
            if (room.GameSetup.HostParticipatesAsPlayer)
            {
                var host = room.Members.Single(x => x.MemberId == room.HostMemberId);
                participants.Insert(0, new GameParticipant(host.MemberId, host.DisplayName));
            }

            var validation = games.ValidateSetup(room.GameSetup.GameId, room.GameSetup.PresetId ?? string.Empty,
                participants.Count, room.GameSetup.HostParticipatesAsPlayer, room.GameSetup.AllowSpectators, room.GameSetup.Settings);
            if (!validation.IsValid) return LaunchRoomResult.Conflict(validation.ErrorCode ?? "game.setup_invalid");

            var startedAt = DateTimeOffset.UtcNow;
            var gameResult = module.Start(new GameStartContext(room.Id, participants, startedAt), validation.NormalizedSettings);
            if (!gameResult.Accepted) return LaunchRoomResult.Conflict(gameResult.ErrorCode ?? "game.start_rejected");

            try { room.Start(requesterMemberId); }
            catch (InvalidOperationException ex) { return LaunchRoomResult.Conflict(ex.Message); }

            var session = new GameSession(room.Id, module.GameId, module.ContractVersion, 1,
                startedAt, gameResult.InitialState.Clone(), gameResult.Events);
            await sessions.SaveAsync(session, ct);
            await rooms.SaveAsync(room, ct);

            // Realtime failures must not turn a committed start into an apparent HTTP failure.
            try
            {
                await hub.Clients.Group($"room:{room.Id}").SendAsync("RoomGameStarted",
                    new { roomId = room.Id, gameId = module.GameId, version = session.Version, startedAt }, ct);
                foreach (var gameEvent in gameResult.Events.Where(x => !x.IsPrivate))
                    await hub.Clients.Group($"room:{room.Id}").SendAsync("GameEvent",
                        new { roomId = room.Id, version = session.Version, type = gameEvent.EventType, payload = gameEvent.Payload }, ct);
            }
            catch (Exception ex) { Console.Error.WriteLine($"Realtime launch notification failed for room {room.Id}: {ex}"); }

            foreach (var privateEvent in gameResult.Events.Where(x => x.IsPrivate && x.RecipientMemberId is not null))
            {
                try
                {
                    await hub.Clients.Group($"member:{privateEvent.RecipientMemberId}").SendAsync("GameEvent",
                        new { roomId = room.Id, version = session.Version, type = privateEvent.EventType, payload = privateEvent.Payload }, ct);
                }
                catch (Exception ex) { Console.Error.WriteLine($"Private launch event delivery failed for room {room.Id}: {ex}"); }
            }
            return LaunchRoomResult.Started(session);
        }
        finally { gate.Release(); }
    }

    public async Task<GameSessionResponse?> GetSessionAsync(string roomCode, string memberId, CancellationToken ct)
    {
        var room = await rooms.GetByCodeAsync(roomCode, ct);
        if (room is null || room.Status != RoomStatus.InGame || room.Members.All(x => x.MemberId != memberId)) return null;
        var session = await sessions.GetByRoomIdAsync(room.Id, ct);
        if (session is null) return null;
        var module = games.GetModule(session.GameId);
        if (module is null) return null;
        var member = room.Members.Single(x => x.MemberId == memberId);
        var projected = module.ProjectState(session.State, new GameViewer(memberId, member.Role.ToString()));
        return new GameSessionResponse(session.RoomId, session.GameId, session.ContractVersion, session.Version, session.StartedAt, projected);
    }
}

public sealed record LaunchRoomResult(bool Success, int StatusCode, string? ErrorCode, GameSession? Session)
{
    public static LaunchRoomResult Started(GameSession session) => new(true, 200, null, session);
    public static LaunchRoomResult NotFound() => new(false, 404, "room.not_found", null);
    public static LaunchRoomResult Forbidden(string code) => new(false, 403, code, null);
    public static LaunchRoomResult Conflict(string code) => new(false, 409, code, null);
}
