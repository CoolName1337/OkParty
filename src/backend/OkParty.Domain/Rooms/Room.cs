using System.Text.Json;

namespace OkParty.Domain.Rooms;

public sealed record RoomMember(string MemberId, string DisplayName, RoomRole Role, DateTimeOffset JoinedAt, bool IsConnected, string? IdentityId = null, bool IsBigScreen = false, string? TeamId = null, string? GameRole = null, IReadOnlyList<string>? ConnectionIds = null);
public sealed record RoomContentCardSnapshot(string Text, IReadOnlyList<string> ForbiddenWords);
// Payload is opaque to the platform. Words/Cards remain optional for snapshots written by older Alias builds.
public sealed record RoomContentPackSnapshot(
    Guid ContentId, int Version, string Title,
    string? ContentTypeId = null, int SchemaVersion = 1, JsonElement? Payload = null,
    IReadOnlyList<string>? Words = null, IReadOnlyList<RoomContentCardSnapshot>? Cards = null);
public sealed record RoomGameSetup(string GameId, int MinimumPlayers, int MaximumPlayers, bool HostParticipatesAsPlayer, JsonElement Settings, IReadOnlyList<RoomContentPackSnapshot>? ContentPacks = null);
public sealed record RoomSnapshot(string Id, string Code, string HostMemberId, RoomGameSetup GameSetup, RoomStatus Status, DateTimeOffset CreatedAt, IReadOnlyList<RoomMember> Members, long Version = 0);

/// <summary>Platform-owned room aggregate. Game-specific rules live in the selected game module.</summary>
public sealed class Room
{
    private readonly List<RoomMember> _members = [];
    public string Id { get; }
    public string Code { get; }
    public string HostMemberId { get; }
    public RoomGameSetup GameSetup { get; private set; }
    public RoomStatus Status { get; private set; } = RoomStatus.Waiting;
    public DateTimeOffset CreatedAt { get; }
    public long Version { get; private set; }
    public IReadOnlyList<RoomMember> Members => _members.AsReadOnly();

    public Room(string id, string code, string hostMemberId, string hostDisplayName, RoomGameSetup gameSetup, DateTimeOffset createdAt, string? hostIdentityId = null, bool hostIsBigScreen = false, long version = 0)
    {
        if (gameSetup.MinimumPlayers < 1 || gameSetup.MaximumPlayers < gameSetup.MinimumPlayers)
            throw new ArgumentOutOfRangeException(nameof(gameSetup));
        Id = id; Code = code; HostMemberId = hostMemberId; GameSetup = gameSetup; CreatedAt = createdAt; Version = version;
        _members.Add(new RoomMember(hostMemberId, hostDisplayName, RoomRole.Host, createdAt, true, hostIdentityId, hostIsBigScreen));
    }

    public RoomSnapshot ToSnapshot() => new(Id, Code, HostMemberId, GameSetup, Status, CreatedAt, _members.ToArray(), Version);

    public void SetVersion(long version)
    {
        if (version < 0) throw new ArgumentOutOfRangeException(nameof(version));
        Version = version;
    }

    public static Room FromSnapshot(RoomSnapshot snapshot)
    {
        var host = snapshot.Members.Single(x => x.MemberId == snapshot.HostMemberId);
        var room = new Room(snapshot.Id, snapshot.Code, snapshot.HostMemberId, host.DisplayName, snapshot.GameSetup, snapshot.CreatedAt, version: snapshot.Version);
        room._members.Clear();
        room._members.AddRange(snapshot.Members.Where(member => member.MemberId == snapshot.HostMemberId || !member.IsBigScreen).Select(member => member with
        {
            // Older persisted snapshots may contain the retired numeric role value 3.
            // Every non-host room member is now a regular participant.
            Role = member.MemberId == snapshot.HostMemberId ? RoomRole.Host : RoomRole.Player,
            IsBigScreen = member.MemberId == snapshot.HostMemberId && member.IsBigScreen
        }));
        room.Status = snapshot.Status;
        return room;
    }

    public RoomMember AddMember(string memberId, string displayName, RoomRole requestedRole, DateTimeOffset now, string? identityId = null, bool isBigScreen = false, int? platformMaximumPlayers = null)
    {
        EnsureWaiting();
        if (_members.Any(x => x.IdentityId == identityId && identityId is not null)) return _members.Single(x => x.IdentityId == identityId);
        if (_members.Any(x => x.MemberId == memberId)) return _members.Single(x => x.MemberId == memberId);
        if (requestedRole != RoomRole.Player) throw new InvalidOperationException("New room members must join as players.");
        if (isBigScreen) throw new InvalidOperationException("Only the host can use BigScreen display mode.");
        if (PlayerCount >= EffectiveMaximumPlayers(platformMaximumPlayers))
            throw new InvalidOperationException("The room has reached its player limit.");
        var member = new RoomMember(memberId, displayName, requestedRole, now, true, identityId, false);
        _members.Add(member);
        return member;
    }

    public void SetBigScreen(string memberId, bool isBigScreen, int? platformMaximumPlayers = null)
    {
        EnsureWaiting();
        var index = _members.FindIndex(x => x.MemberId == memberId);
        if (index < 0) throw new InvalidOperationException("Room member was not found.");
        var member = _members[index];
        if (memberId != HostMemberId) throw new InvalidOperationException("Only the host can change display mode.");
        if (!isBigScreen && GameSetup.HostParticipatesAsPlayer && PlayerCount >= EffectiveMaximumPlayers(platformMaximumPlayers))
            throw new InvalidOperationException("The room has reached its player limit.");
        _members[index] = member with { IsBigScreen = isBigScreen, GameRole = isBigScreen ? null : member.GameRole };
    }

    public void AddConnection(string memberId, string connectionId)
    {
        if (string.IsNullOrWhiteSpace(connectionId)) throw new ArgumentException("Connection id is required.", nameof(connectionId));
        var index = _members.FindIndex(x => x.MemberId == memberId);
        if (index < 0) throw new InvalidOperationException("Room member was not found.");
        var member = _members[index];
        var connections = (member.ConnectionIds ?? Array.Empty<string>())
            .Append(connectionId).Distinct(StringComparer.Ordinal).ToArray();
        _members[index] = member with { ConnectionIds = connections, IsConnected = true };
    }

    public void RemoveConnection(string memberId, string connectionId)
    {
        var index = _members.FindIndex(x => x.MemberId == memberId);
        if (index < 0) return;
        var member = _members[index];
        var connections = (member.ConnectionIds ?? Array.Empty<string>())
            .Where(x => !string.Equals(x, connectionId, StringComparison.Ordinal)).ToArray();
        _members[index] = member with { ConnectionIds = connections, IsConnected = connections.Length > 0 };
    }

    public void SetConnection(string memberId, bool connected)
    {
        var index = _members.FindIndex(x => x.MemberId == memberId);
        if (index < 0) throw new InvalidOperationException("Room member was not found.");
        _members[index] = _members[index] with { IsConnected = connected };
    }

    public void RemoveMember(string requesterMemberId, string memberId)
    {
        EnsureWaiting();
        EnsureHost(requesterMemberId);
        if (memberId == HostMemberId) throw new InvalidOperationException("The host cannot be removed.");
        _members.RemoveAll(x => x.MemberId == memberId);
    }

    public void Leave(string memberId)
    {
        EnsureWaiting();
        if (memberId == HostMemberId)
            throw new InvalidOperationException("The host must close the room instead of leaving it.");
        if (_members.RemoveAll(member => member.MemberId == memberId) == 0)
            throw new InvalidOperationException("Room member was not found.");
    }

    /// <summary>Assigns a game-specific role without changing the member's platform room role.</summary>
    public void SetGameRole(string requesterMemberId, string memberId, string? gameRole)
    {
        EnsureWaiting();
        EnsureHost(requesterMemberId);
        SetGameRoleCore(memberId, gameRole);
    }

    /// <summary>Allows a connected member to choose their own game role in the lobby.</summary>
    public void SetOwnGameRole(string memberId, string? gameRole)
    {
        EnsureWaiting();
        SetGameRoleCore(memberId, gameRole);
    }

    private void SetGameRoleCore(string memberId, string? gameRole)
    {
        if (gameRole is not null && (string.IsNullOrWhiteSpace(gameRole) || gameRole.Length > 32 ||
            gameRole.Any(char.IsControl) || gameRole != gameRole.Trim()))
            throw new InvalidOperationException("Game role must be a valid identifier.");
        var index = _members.FindIndex(x => x.MemberId == memberId);
        if (index < 0) throw new InvalidOperationException("Room member was not found.");
        if (_members[index].IsBigScreen && gameRole is not null)
            throw new InvalidOperationException("A BigScreen display cannot take a game role.");
        var normalizedRole = gameRole?.ToLowerInvariant();
        if (normalizedRole == "host")
        {
            for (var i = 0; i < _members.Count; i++)
                if (i != index && string.Equals(_members[i].GameRole, "host", StringComparison.OrdinalIgnoreCase))
                    _members[i] = _members[i] with { GameRole = null };
        }
        _members[index] = _members[index] with { GameRole = normalizedRole };
    }

    public void SetTeam(string requesterMemberId, string memberId, string? teamId)
    {
        EnsureWaiting();
        EnsureHost(requesterMemberId);
        if (teamId is not null && (string.IsNullOrWhiteSpace(teamId) || teamId.Length > 64 || teamId.Any(char.IsControl)))
            throw new InvalidOperationException("Team identifier must be a non-empty value of at most 64 characters.");
        var index = _members.FindIndex(x => x.MemberId == memberId);
        if (index < 0) throw new InvalidOperationException("Room member was not found.");
        var member = _members[index];
        var isPlayingHost = member.Role == RoomRole.Host && GameSetup.HostParticipatesAsPlayer && !member.IsBigScreen;
        if ((member.Role != RoomRole.Player && !isPlayingHost) || member.IsBigScreen)
            throw new InvalidOperationException("Only participating players can be assigned to a team.");
        _members[index] = member with { TeamId = teamId };
    }

    public void SetOwnTeam(string memberId, string? teamId)
    {
        EnsureWaiting();
        if (teamId is not null && (string.IsNullOrWhiteSpace(teamId) || teamId.Length > 64 || teamId.Any(char.IsControl)))
            throw new InvalidOperationException("Team identifier must be a non-empty value of at most 64 characters.");
        var index = _members.FindIndex(x => x.MemberId == memberId);
        if (index < 0) throw new InvalidOperationException("Room member was not found.");
        var member = _members[index];
        var isPlayingHost = member.Role == RoomRole.Host && GameSetup.HostParticipatesAsPlayer && !member.IsBigScreen;
        if ((member.Role != RoomRole.Player && !isPlayingHost) || member.IsBigScreen)
            throw new InvalidOperationException("Only participating players can choose a team.");
        _members[index] = member with { TeamId = teamId };
    }

    public void UpdateGameSetup(string requesterMemberId, RoomGameSetup setup, int? platformMaximumPlayers = null)
    {
        EnsureWaiting();
        EnsureHost(requesterMemberId);
        var players = CountPlayers(setup.HostParticipatesAsPlayer);
        if (players > Math.Min(setup.MaximumPlayers, platformMaximumPlayers ?? setup.MaximumPlayers))
            throw new InvalidOperationException("The new settings would exceed the player limit.");
        var activityChanged = !string.Equals(GameSetup.GameId, setup.GameId, StringComparison.OrdinalIgnoreCase);
        GameSetup = setup;
        if (activityChanged)
        {
            for (var i = 0; i < _members.Count; i++)
                _members[i] = _members[i] with { TeamId = null, GameRole = null };
        }
        if (_members.Single(x => x.MemberId == HostMemberId).IsBigScreen || !setup.HostParticipatesAsPlayer)
        {
            var hostIndex = _members.FindIndex(x => x.MemberId == HostMemberId);
            _members[hostIndex] = _members[hostIndex] with { TeamId = null };
        }
    }

    public void Start(string requesterMemberId, int? platformMaximumPlayers = null)
    {
        EnsureWaiting();
        if (requesterMemberId != HostMemberId) throw new InvalidOperationException("Only the host can start the game.");
        if (PlayerCount > EffectiveMaximumPlayers(platformMaximumPlayers))
            throw new InvalidOperationException("The room has reached its player limit.");
        Status = RoomStatus.InGame;
    }

    public void ReturnToWaiting(string requesterMemberId)
    {
        if (requesterMemberId != HostMemberId) throw new InvalidOperationException("Only the host can return the room to the lobby.");
        if (Status != RoomStatus.InGame) throw new InvalidOperationException("The room is not in a game.");
        Status = RoomStatus.Waiting;
    }

    public void Close(string requesterMemberId)
    {
        if (requesterMemberId != HostMemberId) throw new InvalidOperationException("Only the host can close the room.");
        Status = RoomStatus.Closed;
    }

    private int CountPlayers(bool hostParticipatesAsPlayer) =>
        _members.Count(x => x.MemberId != HostMemberId && x.Role == RoomRole.Player)
        + (hostParticipatesAsPlayer && !_members.Single(x => x.MemberId == HostMemberId).IsBigScreen ? 1 : 0);

    public int PlayerCount => CountPlayers(GameSetup.HostParticipatesAsPlayer);

    private int EffectiveMaximumPlayers(int? platformMaximumPlayers) =>
        Math.Min(GameSetup.MaximumPlayers, platformMaximumPlayers ?? GameSetup.MaximumPlayers);

    private void EnsureHost(string requesterMemberId)
    {
        if (requesterMemberId != HostMemberId) throw new InvalidOperationException("Only the host can manage room members and settings.");
    }

    private void EnsureWaiting()
    {
        if (Status != RoomStatus.Waiting) throw new InvalidOperationException("This action is available only while the room is waiting.");
    }
}
