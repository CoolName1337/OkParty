using System.Text.Json;
using OkParty.Domain.Rooms;
using Xunit;

namespace OkParty.Domain.Tests;

public sealed class RoomTests
{
    private static Room CreateRoom(int minimumPlayers = 2, int maximumPlayers = 4, bool hostParticipates = false)
    {
        using var settings = JsonDocument.Parse("{}");
        var setup = new RoomGameSetup("test-game", minimumPlayers, maximumPlayers,
            hostParticipates, settings.RootElement.Clone());
        return new Room("room-id", "ABC234", "host-id", "Host", setup, DateTimeOffset.UtcNow);
    }

    [Fact]
    public void NewRoom_HasExactlyOneHostAndNoPresetConcept()
    {
        var room = CreateRoom();
        var host = Assert.Single(room.Members);
        Assert.Equal("host-id", room.HostMemberId);
        Assert.Equal(RoomRole.Host, host.Role);
        Assert.False(host.IsConnected);
        Assert.Equal(0, room.PlayerCount);
        Assert.Equal(RoomStatus.Waiting, room.Status);
    }

    [Fact]
    public void PlayerCount_IsTheSingleSourceOfTruthAndIncludesParticipatingHostOnce()
    {
        var room = CreateRoom(hostParticipates: true);
        Assert.Equal(1, room.PlayerCount);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow);
        Assert.Equal(3, room.PlayerCount);
    }

    [Fact]
    public void NonParticipatingHostDoesNotConsumePlayerCapacity()
    {
        var room = CreateRoom(minimumPlayers: 1, maximumPlayers: 2);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow, platformMaximumPlayers: 2);
        room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow, platformMaximumPlayers: 2);
        Assert.Equal(2, room.PlayerCount);
        Assert.Throws<InvalidOperationException>(() =>
            room.AddMember("player-3", "Player 3", RoomRole.Player, DateTimeOffset.UtcNow, platformMaximumPlayers: 2));
    }

    [Fact]
    public void PlatformEntitlementAndGameMaximumAreAppliedByTheAggregate()
    {
        var room = CreateRoom(minimumPlayers: 1, maximumPlayers: 20, hostParticipates: true);
        for (var i = 1; i <= 5; i++)
            room.AddMember($"player-{i}", $"Player {i}", RoomRole.Player, DateTimeOffset.UtcNow, platformMaximumPlayers: 6);
        Assert.Equal(6, room.PlayerCount);
        Assert.Throws<InvalidOperationException>(() =>
            room.AddMember("player-6", "Player 6", RoomRole.Player, DateTimeOffset.UtcNow, platformMaximumPlayers: 6));
    }

    [Fact]
    public void LegacySpectatorAndNonHostBigScreenMembersAreDroppedFromSnapshots()
    {
        var room = CreateRoom();
        var legacySpectator = new RoomMember("legacy-spectator", "Legacy spectator", (RoomRole)3,
            DateTimeOffset.UtcNow, true);
        var legacyScreen = new RoomMember("legacy-screen", "Old TV", RoomRole.Player,
            DateTimeOffset.UtcNow, true, IsBigScreen: true);
        var snapshot = room.ToSnapshot() with
        {
            Members = room.Members.Append(legacySpectator).Append(legacyScreen).ToArray()
        };

        var restored = Room.FromSnapshot(snapshot);

        Assert.DoesNotContain(restored.Members, x => x.MemberId == "legacy-spectator");
        Assert.DoesNotContain(restored.Members, x => x.MemberId == "legacy-screen");
        Assert.Equal(0, restored.PlayerCount);
    }

    [Fact]
    public void BigScreenIsAHostDisplayModeAndNeverAnAdditionalRoomMember()
    {
        var room = CreateRoom(minimumPlayers: 1, maximumPlayers: 1, hostParticipates: true);
        room.SetBigScreen("host-id", true);
        Assert.Equal(0, room.PlayerCount);
        Assert.Single(room.Members);
        Assert.Throws<InvalidOperationException>(() =>
            room.AddMember("screen", "Living room TV", RoomRole.Player, DateTimeOffset.UtcNow, isBigScreen: true));
        Assert.Throws<InvalidOperationException>(() =>
            room.SetBigScreen("not-host", true));
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        Assert.Equal(1, room.PlayerCount);
        room.Start("host-id");
        Assert.Equal(RoomStatus.InGame, room.Status);
    }

    [Fact]
    public void OnlyHostCanChangeDisplayModeAndCannotExceedPlayerLimitWhenSwitchingToPhone()
    {
        var room = CreateRoom(minimumPlayers: 1, maximumPlayers: 1, hostParticipates: true);
        room.SetBigScreen("host-id", true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow, platformMaximumPlayers: 1);
        Assert.Throws<InvalidOperationException>(() => room.SetBigScreen("host-id", false, platformMaximumPlayers: 1));
        Assert.Throws<InvalidOperationException>(() => room.SetBigScreen("player-1", true));
    }

    [Fact]
    public void GameRoleAssignmentsDoNotChangePlatformPlayerCount()
    {
        var room = CreateRoom(minimumPlayers: 1, maximumPlayers: 4);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow);
        room.SetGameRole("host-id", "player-1", "contestant");
        room.SetGameRole("host-id", "player-2", "host");
        Assert.Equal(2, room.PlayerCount);
    }

    [Fact]
    public void MultipleSignalRConnectionsKeepMemberOnlineUntilLastConnectionLeaves()
    {
        var room = CreateRoom();
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        room.AddConnection("player-1", "connection-a");
        room.AddConnection("player-1", "connection-b");
        room.RemoveConnection("player-1", "connection-a");
        Assert.True(room.Members.Single(x => x.MemberId == "player-1").IsConnected);
        room.RemoveConnection("player-1", "connection-b");
        Assert.False(room.Members.Single(x => x.MemberId == "player-1").IsConnected);
    }

    [Fact]
    public void DuplicateConnectionRegistrationIsIdempotent()
    {
        var room = CreateRoom();
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        room.AddConnection("player-1", "connection-a");
        room.AddConnection("player-1", "connection-a");
        Assert.Single(room.Members.Single(x => x.MemberId == "player-1").ConnectionIds!);
    }

    [Fact]
    public void GuestIdentityCanJoinOnlyOnceAndReconnectsUsingExistingMember()
    {
        var room = CreateRoom();
        var first = room.AddMember("member-1", "Player", RoomRole.Player, DateTimeOffset.UtcNow, "guest-identity-1");
        room.RemoveConnection(first.MemberId, "old-connection");
        var repeated = room.AddMember("member-2", "Renamed", RoomRole.Player, DateTimeOffset.UtcNow, "guest-identity-1");
        Assert.Equal(first.MemberId, repeated.MemberId);
        room.AddConnection(repeated.MemberId, "new-connection");
        Assert.True(room.Members.Single(x => x.MemberId == first.MemberId).IsConnected);
    }

    [Fact]
    public void GameSetupCanChangeRulesWithoutReplacingRoomMembers()
    {
        var room = CreateRoom(minimumPlayers: 2, hostParticipates: true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        room.SetTeam("host-id", "host-id", "red");
        using var settings = JsonDocument.Parse("""{"questionCount":10}""");
        room.UpdateGameSetup("host-id", room.GameSetup with
        {
            GameId = "quiz",
            Settings = settings.RootElement.Clone()
        });
        Assert.Equal("quiz", room.GameSetup.GameId);
        Assert.Equal(2, room.PlayerCount);
        Assert.Null(room.Members.Single(x => x.MemberId == "host-id").TeamId);
    }

    [Fact]
    public void OnlyHostCanStartCloseOrChangeRoomMembers()
    {
        var room = CreateRoom(minimumPlayers: 1);
        room.AddMember("player-id", "Player", RoomRole.Player, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() => room.Start("player-id"));
        Assert.Throws<InvalidOperationException>(() => room.Close("player-id"));
        Assert.Throws<InvalidOperationException>(() => room.RemoveMember("player-id", "player-id"));
        room.Start("host-id");
        room.Close("host-id");
        Assert.Equal(RoomStatus.Closed, room.Status);
    }
}
