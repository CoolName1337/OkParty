using System.Text.Json;
using OkParty.Domain.Rooms;
using Xunit;

namespace OkParty.Domain.Tests;

public sealed class RoomTests
{
    private static Room CreateRoom(int minimumPlayers = 2, int maximumPlayers = 4,
        bool hostParticipates = false, bool allowSpectators = true)
    {
        var setup = new RoomGameSetup("test-game", "default", minimumPlayers, maximumPlayers,
            hostParticipates, allowSpectators, JsonDocument.Parse("{}").RootElement.Clone());
        return new Room("room-id", "ABC234", "host-id", "Host", setup, DateTimeOffset.UtcNow);
    }

    [Fact]
    public void NewRoom_HasOnePlatformHostMember()
    {
        var room = CreateRoom();
        var host = Assert.Single(room.Members);
        Assert.Equal("host-id", room.HostMemberId);
        Assert.Equal(RoomRole.Host, host.Role);
        Assert.Equal(RoomStatus.Waiting, room.Status);
    }

    [Fact]
    public void Spectators_DoNotCountTowardPlayerLimitOrLaunchMinimum()
    {
        var room = CreateRoom(minimumPlayers: 2, maximumPlayers: 2);
        room.SetBigScreen("host-id", true);
        room.AddMember("spectator", "Spectator", RoomRole.Spectator, DateTimeOffset.UtcNow);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        var exception = Assert.Throws<InvalidOperationException>(() => room.Start("host-id"));
        Assert.Contains("requires 2", exception.Message);
        Assert.Equal(RoomStatus.Waiting, room.Status);
    }

    [Fact]
    public void HostCountsOnlyWhenPresetAllowsHostParticipation()
    {
        var room = CreateRoom(minimumPlayers: 2, hostParticipates: true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        room.Start("host-id");
        Assert.Equal(RoomStatus.InGame, room.Status);
    }

    [Fact]
    public void HostDoesNotCountAsPlayerWhenPresetDoesNotOptIn()
    {
        var room = CreateRoom(minimumPlayers: 2, hostParticipates: false);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() => room.Start("host-id"));
        room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow);
        room.Start("host-id");
        Assert.Equal(RoomStatus.InGame, room.Status);
    }

    [Fact]
    public void RoomRejectsSpectatorsWhenSelectedGameSetupDisallowsThem()
    {
        var room = CreateRoom(allowSpectators: false);
        Assert.Throws<InvalidOperationException>(() =>
            room.AddMember("spectator", "Spectator", RoomRole.Spectator, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void RoomEnforcesMaximumPlayerCountIncludingPlayingHostExactlyOnce()
    {
        var room = CreateRoom(minimumPlayers: 1, maximumPlayers: 2, hostParticipates: true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() =>
            room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void PlatformEntitlementCapsRoomBelowTheSelectedGamesMaximum()
    {
        var room = CreateRoom(minimumPlayers: 1, maximumPlayers: 20, hostParticipates: true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow, platformMaximumPlayers: 6);
        room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow, platformMaximumPlayers: 6);
        room.AddMember("player-3", "Player 3", RoomRole.Player, DateTimeOffset.UtcNow, platformMaximumPlayers: 6);
        room.AddMember("player-4", "Player 4", RoomRole.Player, DateTimeOffset.UtcNow, platformMaximumPlayers: 6);
        room.AddMember("player-5", "Player 5", RoomRole.Player, DateTimeOffset.UtcNow, platformMaximumPlayers: 6);
        Assert.Throws<InvalidOperationException>(() =>
            room.AddMember("player-6", "Player 6", RoomRole.Player, DateTimeOffset.UtcNow, platformMaximumPlayers: 6));
    }

    [Fact]
    public void PlatformEntitlementIsAlsoEnforcedWhenPromotingSpectatorOrStarting()
    {
        var room = CreateRoom(minimumPlayers: 1, maximumPlayers: 20, hostParticipates: true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow);
        room.AddMember("player-3", "Player 3", RoomRole.Player, DateTimeOffset.UtcNow);
        room.AddMember("player-4", "Player 4", RoomRole.Player, DateTimeOffset.UtcNow);
        room.AddMember("spectator", "Spectator", RoomRole.Spectator, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() =>
            room.SetMemberRole("host-id", "spectator", RoomRole.Player, platformMaximumPlayers: 5));
        Assert.Throws<InvalidOperationException>(() => room.Start("host-id", platformMaximumPlayers: 4));
    }

    [Fact]
    public void GuestIdentityCanJoinOnlyOnceAndSurvivesRoomSnapshotRoundTrip()
    {
        var room = CreateRoom();
        var first = room.AddMember("member-1", "Player", RoomRole.Player, DateTimeOffset.UtcNow, "guest-identity-1");
        var repeated = room.AddMember("member-2", "Renamed", RoomRole.Spectator, DateTimeOffset.UtcNow, "guest-identity-1");

        Assert.Equal(first.MemberId, repeated.MemberId);
        Assert.Equal(RoomRole.Player, repeated.Role);
        var restored = Room.FromSnapshot(room.ToSnapshot());
        Assert.Contains(restored.Members, member => member.IdentityId == "guest-identity-1");
    }

    [Fact]
    public void BigScreenMember_DoesNotCountTowardPlayerMinimumOrMaximum()
    {
        var room = CreateRoom(minimumPlayers: 2, maximumPlayers: 2);
        room.SetBigScreen("host-id", true);
        room.AddMember("screen", "Living room TV", RoomRole.Player, DateTimeOffset.UtcNow, isBigScreen: true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() => room.Start("host-id"));
        room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow);
        room.Start("host-id");
        Assert.Equal(RoomStatus.InGame, room.Status);
    }

    [Fact]
    public void NonParticipatingHostDoesNotConsumePlayerSlotWhenSwitchingDevices()
    {
        var room = CreateRoom(minimumPlayers: 1, maximumPlayers: 1, hostParticipates: false);
        room.SetBigScreen("host-id", true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() =>
            room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow));
        room.SetBigScreen("host-id", false);
        Assert.Throws<InvalidOperationException>(() =>
            room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow));
        room.Start("host-id");
        Assert.Equal(RoomStatus.InGame, room.Status);
    }

    [Fact]
    public void ParticipatingHostConsumesPlayerSlotWhenSwitchingFromBigScreenToPhone()
    {
        var room = CreateRoom(minimumPlayers: 1, maximumPlayers: 1, hostParticipates: true);
        room.SetBigScreen("host-id", true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() => room.SetBigScreen("host-id", false));
    }

[Fact]
    public void BigScreenMode_CanOnlyChangeBeforeGameStarts()
    {
        var room = CreateRoom(minimumPlayers: 1, hostParticipates: true);
        room.SetBigScreen("host-id", true);
        room.SetBigScreen("host-id", false);
        room.Start("host-id");
        Assert.Throws<InvalidOperationException>(() => room.SetBigScreen("host-id", true));
    }

    [Fact]
    public void HostCanAssignTeamsAndAssignmentsSurviveSnapshotRoundTrip()
    {
        var room = CreateRoom(minimumPlayers: 2, hostParticipates: true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow);
        room.SetTeam("host-id", "host-id", "0");
        room.SetTeam("host-id", "player-1", "1");
        room.SetTeam("host-id", "player-2", "0");

        var restored = Room.FromSnapshot(room.ToSnapshot());
        Assert.Equal("0", restored.Members.Single(x => x.MemberId == "host-id").TeamId);
        Assert.Equal("1", restored.Members.Single(x => x.MemberId == "player-1").TeamId);
        Assert.Equal("0", restored.Members.Single(x => x.MemberId == "player-2").TeamId);
    }

    [Fact]
    public void TeamAssignments_AreOpaqueToThePlatformAndSupportGameDefinedIdentifiers()
    {
        var room = CreateRoom(minimumPlayers: 2, hostParticipates: true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow);

        room.SetTeam("host-id", "host-id", "red");
        room.SetTeam("host-id", "player-1", "blue");
        room.SetTeam("host-id", "player-2", "blue");

        var restored = Room.FromSnapshot(room.ToSnapshot());
        Assert.Equal("red", restored.Members.Single(x => x.MemberId == "host-id").TeamId);
        Assert.Equal("blue", restored.Members.Single(x => x.MemberId == "player-1").TeamId);
        Assert.Throws<InvalidOperationException>(() => room.SetTeam("host-id", "player-1", " "));
        Assert.Throws<InvalidOperationException>(() => room.SetTeam("host-id", "player-1", new string('x', 65)));
    }

    [Fact]
    public void HostCanSwitchActivityBeforeLaunch_WithoutReplacingRoomMembers()
    {
        var room = CreateRoom(minimumPlayers: 2, hostParticipates: true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow);
        room.SetTeam("host-id", "host-id", "red");
        room.SetTeam("host-id", "player-1", "blue");

        var nextSetup = room.GameSetup with
        {
            GameId = "quiz",
            PresetId = "team-quiz",
            Settings = JsonDocument.Parse("""{"questionCount":10}""").RootElement.Clone()
        };
        room.UpdateGameSetup("host-id", nextSetup);

        Assert.Equal("quiz", room.GameSetup.GameId);
        Assert.Equal("team-quiz", room.GameSetup.PresetId);
        Assert.Equal(3, room.Members.Count);
        Assert.All(room.Members, member => Assert.Null(member.TeamId));
        Assert.Equal(RoomStatus.Waiting, room.Status);
    }

    [Fact]
    public void NonHostCannotManageTeamsRolesOrRemovePlayers()
    {
        var room = CreateRoom();
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() => room.SetTeam("player-1", "player-1", "0"));
        Assert.Throws<InvalidOperationException>(() => room.SetMemberRole("player-1", "player-1", RoomRole.Spectator));
        Assert.Throws<InvalidOperationException>(() => room.RemoveMember("player-1", "player-1"));
    }

    [Fact]
    public void HostCanPromoteDemoteAndRemoveMembersBeforeLaunch()
    {
        var room = CreateRoom();
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        room.SetMemberRole("host-id", "player-1", RoomRole.Spectator);
        Assert.Equal(RoomRole.Spectator, room.Members.Single(x => x.MemberId == "player-1").Role);
        room.SetMemberRole("host-id", "player-1", RoomRole.Player);
        Assert.Equal(RoomRole.Player, room.Members.Single(x => x.MemberId == "player-1").Role);
        room.RemoveMember("host-id", "player-1");
        Assert.DoesNotContain(room.Members, x => x.MemberId == "player-1");
    }

    [Fact]
    public void HostCanUpdateMatchSettingsOnlyBeforeLaunchAndCannotDisableSpectatorsWithSpectatorsPresent()
    {
        var room = CreateRoom(minimumPlayers: 1, hostParticipates: false, allowSpectators: true);
        room.AddMember("spectator", "Spectator", RoomRole.Spectator, DateTimeOffset.UtcNow);
        var nextSetup = room.GameSetup with
        {
            HostParticipatesAsPlayer = true,
            Settings = JsonDocument.Parse("""{"roundDurationSeconds":90,"targetScore":50,"teamMode":"manual"}""").RootElement.Clone()
        };
        Assert.Throws<InvalidOperationException>(() => room.UpdateGameSetup("host-id", nextSetup with { AllowSpectators = false }));
        room.UpdateGameSetup("host-id", nextSetup);
        Assert.True(room.GameSetup.HostParticipatesAsPlayer);
        Assert.Equal(90, room.GameSetup.Settings.GetProperty("roundDurationSeconds").GetInt32());
        room.Start("host-id");
        Assert.Throws<InvalidOperationException>(() => room.UpdateGameSetup("host-id", nextSetup));
    }


    [Fact]
    public void MemberCanLeaveWaitingRoom_ButHostMustCloseIt()
    {
        var room = CreateRoom();
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);

        room.Leave("player-1");

        Assert.DoesNotContain(room.Members, member => member.MemberId == "player-1");
        Assert.Throws<InvalidOperationException>(() => room.Leave("host-id"));
    }

    [Fact]
    public void MemberCannotLeaveRoomWhileGameIsRunning()
    {
        var room = CreateRoom(minimumPlayers: 2, hostParticipates: true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        room.Start("host-id");

        Assert.Throws<InvalidOperationException>(() => room.Leave("player-1"));
        Assert.Contains(room.Members, member => member.MemberId == "player-1");
    }

    [Fact]
    public void OnlyHostCanStartAndCloseRoom()
    {
        var room = CreateRoom(minimumPlayers: 1);
        room.AddMember("player-id", "Player", RoomRole.Player, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() => room.Start("player-id"));
        Assert.Throws<InvalidOperationException>(() => room.Close("player-id"));
        room.Start("host-id");
        room.Close("host-id");
        Assert.Equal(RoomStatus.Closed, room.Status);
    }
}
