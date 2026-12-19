using System.Text.Json;
using OkParty.Domain.Rooms;

namespace OkParty.Domain.Tests;

public sealed class RoomTests
{
    private static Room CreateRoom(
        int minimumPlayers = 2,
        int maximumPlayers = 4,
        bool hostParticipates = false,
        bool allowSpectators = true)
    {
        var setup = new RoomGameSetup(
            "test-game",
            "default",
            minimumPlayers,
            maximumPlayers,
            hostParticipates,
            allowSpectators,
            JsonDocument.Parse("{}").RootElement.Clone());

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
    public void HostDoesNotCountWhenConfiguredAsNonPlayingHost()
    {
        var room = CreateRoom(minimumPlayers: 2, hostParticipates: false);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);

        Assert.Throws<InvalidOperationException>(() => room.Start("host-id"));
    }

    [Fact]
    public void RoomRejectsSpectatorsWhenSelectedGameSetupDisallowsThem()
    {
        var room = CreateRoom(allowSpectators: false);

        Assert.Throws<InvalidOperationException>(() =>
            room.AddMember("spectator", "Spectator", RoomRole.Spectator, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void RoomEnforcesMaximumPlayerCountWithoutCountingHostTwice()
    {
        var room = CreateRoom(minimumPlayers: 1, maximumPlayers: 2, hostParticipates: true);
        room.AddMember("player-1", "Player 1", RoomRole.Player, DateTimeOffset.UtcNow);
        room.AddMember("player-2", "Player 2", RoomRole.Player, DateTimeOffset.UtcNow);

        Assert.Throws<InvalidOperationException>(() =>
            room.AddMember("player-3", "Player 3", RoomRole.Player, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void OnlyHostCanStartAndCloseRoom()
    {
        var room = CreateRoom(minimumPlayers: 1);

        Assert.Throws<InvalidOperationException>(() => room.Start("player-id"));
        Assert.Throws<InvalidOperationException>(() => room.Close("player-id"));

        room.Start("host-id");
        room.Close("host-id");

        Assert.Equal(RoomStatus.Closed, room.Status);
    }
}
