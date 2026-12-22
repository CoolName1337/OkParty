using OkParty.Api.Games;
using OkParty.Api.Billing;
using OkParty.Api.Media;
using OkParty.Contracts.Games;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Rooms;

public sealed class RoomLaunchService(
    IRoomRepository rooms, IRoomLock roomLock, GameCatalog games,
    IGameSessionRepository sessions, IRoomLaunchCommitter launchCommitter, MediaStateProjector mediaProjector,
    EntitlementService entitlements)
{
    public async Task<LaunchRoomResult> StartAsync(string roomCode, string requesterMemberId, CancellationToken ct)
    {
        var initial = await rooms.GetByCodeAsync(roomCode, ct);
        if (initial is null) return LaunchRoomResult.NotFound();
        await using var lease = await roomLock.AcquireAsync(initial.Id, ct);
        var room = await rooms.GetByIdAsync(initial.Id, ct);
        if (room is null) return LaunchRoomResult.NotFound();
        if (room.Status != RoomStatus.Waiting) return LaunchRoomResult.Conflict("room.not_waiting");
        if (requesterMemberId != room.HostMemberId) return LaunchRoomResult.Forbidden("room.host_only");

        var module = games.GetModule(room.GameSetup.GameId);
        if (module is null) return LaunchRoomResult.Conflict("game.module_not_registered");
        var isJeopardy = string.Equals(room.GameSetup.GameId, "jeopardy", StringComparison.OrdinalIgnoreCase);
        var hostIsBigScreen = room.Members.Single(x => x.MemberId == room.HostMemberId).IsBigScreen;
        var hostParticipatesAsPlayer = !isJeopardy && room.GameSetup.HostParticipatesAsPlayer && !hostIsBigScreen;
        List<GameParticipant> participants;
        if (isJeopardy)
        {
            var gameHosts = room.Members.Where(x => string.Equals(x.GameRole, "host", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (gameHosts.Length != 1)
                return LaunchRoomResult.Conflict("jeopardy.exactly_one_host_required");
            participants = room.Members.Where(x => string.Equals(x.GameRole, "player", StringComparison.OrdinalIgnoreCase) && !x.IsBigScreen)
                .Select(x => new GameParticipant(x.MemberId, x.DisplayName, x.TeamId)).ToList();
            if (participants.Count < 1)
                return LaunchRoomResult.Conflict("jeopardy.at_least_one_player_required");
        }
        else
        {
            participants = room.Members.Where(x => x.Role == RoomRole.Player && !x.IsBigScreen)
                .Select(x => new GameParticipant(x.MemberId, x.DisplayName, x.TeamId)).ToList();
            if (hostParticipatesAsPlayer)
            {
                var host = room.Members.Single(x => x.MemberId == room.HostMemberId);
                participants.Insert(0, new GameParticipant(host.MemberId, host.DisplayName, host.TeamId));
            }
        }

        var validation = games.ValidateSetup(room.GameSetup.GameId, room.GameSetup.PresetId ?? string.Empty,
            participants.Count, hostParticipatesAsPlayer, room.GameSetup.AllowSpectators, room.GameSetup.Settings);
        if (!validation.IsValid) return LaunchRoomResult.Conflict(validation.ErrorCode ?? "game.setup_invalid");

        var hostIdentityId = room.Members.Single(x => x.MemberId == room.HostMemberId).IdentityId;
        var entitlementSnapshot = hostIdentityId is null
            ? null
            : await entitlements.ResolveForIdentityAsync(hostIdentityId, ct);
        var platformMaximumPlayers = entitlementSnapshot is not null
            && entitlementSnapshot.Entitlements.TryGetValue("room.max_players", out var playerLimit)
            && playerLimit.TryGetInt32(out var parsedLimit)
                ? Math.Clamp(parsedLimit, 1, 99)
                : 6;
        try { room.Start(requesterMemberId, platformMaximumPlayers); }
        catch (InvalidOperationException ex) { return LaunchRoomResult.Conflict(ex.Message); }

        var startedAt = DateTimeOffset.UtcNow;
        var gameResult = module.Start(new GameStartContext(room.Id, participants, startedAt,
            room.GameSetup.ContentPacks?.Select(x => new GameContentPackSnapshot(
                x.ContentId, x.ContentTypeId ?? "alias.words", x.Version, x.SchemaVersion, x.Title,
                x.Payload.HasValue && x.Payload.Value.ValueKind != System.Text.Json.JsonValueKind.Undefined
                    ? x.Payload.Value.Clone()
                    : System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(),
                x.Words,
                x.Cards?.Select(card => new AliasCardSnapshot(card.Text, card.ForbiddenWords)).ToArray())).ToArray()),
            validation.NormalizedSettings);
        if (!gameResult.Accepted) return LaunchRoomResult.Conflict(gameResult.ErrorCode ?? "game.start_rejected");

        var session = new GameSession(room.Id, module.GameId, module.ContractVersion, 1,
            startedAt, gameResult.InitialState.Clone(), gameResult.Events);
        await launchCommitter.CommitAsync(room, session, startedAt, gameResult.Events,
            module.GetNextScheduledAction(session.State)?.DueAt, ct);
        return LaunchRoomResult.Started(session);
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
        var viewerRole = session.GameId == "dubbing" && member.Role == RoomRole.Host
            ? member.IsBigScreen ? "HostBigScreen" : "Host"
            : session.GameId == "jeopardy" ? member.GameRole ?? "none"
            : member.IsBigScreen ? "BigScreen" : member.Role.ToString();
        var projected = module.ProjectState(session.State, new GameViewer(memberId, viewerRole));
        projected = mediaProjector.Project(projected, room.Id, memberId);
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
