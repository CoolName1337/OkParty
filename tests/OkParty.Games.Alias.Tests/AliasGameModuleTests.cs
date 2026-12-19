using System.Text.Json;
using OkParty.Contracts.Games;
using OkParty.Games.Alias;
using Xunit;

namespace OkParty.Games.Alias.Tests;

public sealed class AliasGameModuleTests
{
    private readonly AliasGameModule _module = new();

    private static JsonElement Settings(int targetScore = 2) =>
        JsonDocument.Parse($$"""{"roundDurationSeconds":60,"targetScore":{{targetScore}},"teamMode":"balanced"}""").RootElement.Clone();

    private static (GameStartResult Start, DateTimeOffset StartedAt) StartGame(int targetScore = 2)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var start = new AliasGameModule().Start(
            new GameStartContext("room-1",
            [
                new GameParticipant("p1", "Player One"),
                new GameParticipant("p2", "Player Two"),
                new GameParticipant("p3", "Player Three")
            ], startedAt), Settings(targetScore));
        return (start, startedAt);
    }

    [Fact]
    public void Start_CreatesInitialPlayingStateAndTwoTeams()
    {
        var (start, _) = StartGame();

        Assert.True(start.Accepted);
        Assert.Equal("alias.game_started", Assert.Single(start.Events).EventType);
        Assert.Equal("playing", start.InitialState.GetProperty("phase").GetString());
        Assert.Equal(3, start.InitialState.GetProperty("members").GetArrayLength());
    }

    [Fact]
    public void CorrectAnswer_IncrementsScoreAndChangesTeam()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var result = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "cmd-1", 1, startedAt.AddSeconds(1)),
            "alias.correct", payload.RootElement);

        Assert.True(result.Accepted);
        Assert.Equal(1, result.State.GetProperty("scores").GetProperty("0").GetInt32());
        Assert.Equal(1, result.State.GetProperty("currentTeam").GetInt32());
        Assert.Equal("p2", result.State.GetProperty("currentTurnMemberId").GetString());
    }

    [Fact]
    public void NonActivePlayer_CannotSubmitTurnCommand()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var result = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p3", "cmd-1", 1, startedAt.AddSeconds(1)),
            "alias.correct", payload.RootElement);

        Assert.False(result.Accepted);
        Assert.Equal("alias.not_your_turn", result.ErrorCode);
    }

    [Fact]
    public void ReachingTargetScore_CompletesGame()
    {
        var (start, startedAt) = StartGame(targetScore: 1);
        using var payload = JsonDocument.Parse("{}");
        var result = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "cmd-1", 1, startedAt.AddSeconds(1)),
            "alias.correct", payload.RootElement);

        Assert.True(result.Accepted);
        Assert.Equal("completed", result.State.GetProperty("phase").GetString());
    }

    [Fact]
    public void ExpiredTurn_RejectsLateCommand()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var result = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "cmd-1", 1, startedAt.AddSeconds(61)),
            "alias.correct", payload.RootElement);

        Assert.False(result.Accepted);
        Assert.Equal("alias.turn_expired", result.ErrorCode);
    }
    [Fact]
    public void ServerTimeout_AdvancesTurnWithoutClientCommand()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var result = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "__system__", "timer-1", 1, startedAt.AddSeconds(61)),
            "alias.timeout", payload.RootElement);

        Assert.True(result.Accepted);
        Assert.Equal(1, result.State.GetProperty("currentTeam").GetInt32());
        Assert.Equal("p2", result.State.GetProperty("currentTurnMemberId").GetString());
    }

    [Fact]
    public void HostCanAdvanceTurnFromBigScreenWithoutBeingAnAliasPlayer()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var result = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "host", "host-cmd-1", 1, startedAt.AddSeconds(1), "Host"),
            "alias.host.correct", payload.RootElement);

        Assert.True(result.Accepted);
        Assert.Equal(1, result.State.GetProperty("scores").GetProperty("0").GetInt32());
        Assert.Equal(1, result.State.GetProperty("currentTeam").GetInt32());
    }

    [Fact]
    public void NonHostCannotUseBigScreenHostControls()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var result = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "host-cmd-1", 1, startedAt.AddSeconds(1), "Player"),
            "alias.host.correct", payload.RootElement);

        Assert.False(result.Accepted);
        Assert.Equal("platform.host_only", result.ErrorCode);
    }

    [Fact]
    public void ClientCannotInvokeServerTimeout()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var result = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "timer-1", 1, startedAt.AddSeconds(61)),
            "alias.timeout", payload.RootElement);

        Assert.False(result.Accepted);
        Assert.Equal("platform.system_command_only", result.ErrorCode);
    }

    [Fact]
    public void TeamMembers_TakeTurnsInRotation()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var first = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "cmd-1", 1, startedAt.AddSeconds(1)),
            "alias.skip", payload.RootElement);
        var second = _module.HandleCommand(first.State,
            new GameCommandContext("room-1", "room-1", "p2", "cmd-2", 2, startedAt.AddSeconds(2)),
            "alias.skip", payload.RootElement);

        Assert.True(first.Accepted);
        Assert.True(second.Accepted);
        Assert.Equal("p3", second.State.GetProperty("currentTurnMemberId").GetString());
    }

    [Fact]
    public void GetNextDeadline_ExposesCurrentTurnDeadline()
    {
        var (start, startedAt) = StartGame();
        Assert.Equal(startedAt.AddSeconds(60), _module.GetNextScheduledAction(start.InitialState)?.DueAt);
    }


    [Fact]
    public void SelectedPack_IsSnapshottedAndDeckContainsEachWordOnce()
    {
        var startedAt = DateTimeOffset.UtcNow;
        var pack = new ContentPackSnapshot(Guid.NewGuid(), 7, "My private pack", ["one", "two", "three"]);
        var result = _module.Start(new GameStartContext("room-1",
        [
            new GameParticipant("p1", "Player One"),
            new GameParticipant("p2", "Player Two")
        ], startedAt, [pack]), Settings());

        Assert.True(result.Accepted);
        var cards = result.InitialState.GetProperty("cards").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Equal(3, cards.Length);
        Assert.Equal(3, cards.Distinct().Count());
        Assert.All(new[] { "one", "two", "three" }, word => Assert.Contains(word, cards));
        Assert.Equal(7, result.InitialState.GetProperty("contentPacks")[0].GetProperty("version").GetInt32());
    }

    [Fact]
    public void ProjectState_OnlyShowsCurrentWordToExplainingPlayer()
    {
        var (start, _) = StartGame();
        var explainer = _module.ProjectState(start.InitialState, new GameViewer("p1", "Player"));
        var teammate = _module.ProjectState(start.InitialState, new GameViewer("p2", "Player"));
        var bigScreen = _module.ProjectState(start.InitialState, new GameViewer("__big_screen__", "BigScreen"));

        Assert.True(explainer.TryGetProperty("currentWord", out _));
        Assert.False(teammate.TryGetProperty("currentWord", out _));
        Assert.False(bigScreen.TryGetProperty("currentWord", out _));
        Assert.False(explainer.TryGetProperty("cards", out _));
        Assert.False(teammate.TryGetProperty("cards", out _));
        Assert.False(teammate.TryGetProperty("contentPacks", out _));
        Assert.False(bigScreen.TryGetProperty("cards", out _));
        Assert.False(bigScreen.TryGetProperty("contentPacks", out _));
    }

    [Fact]
    public void ExhaustingSelectedDeck_CompletesGameWithoutRepeatingCards()
    {
        var startedAt = DateTimeOffset.UtcNow;
        var pack = new ContentPackSnapshot(Guid.NewGuid(), 1, "One word", ["only"]);
        var start = _module.Start(new GameStartContext("room-1",
        [
            new GameParticipant("p1", "Player One"),
            new GameParticipant("p2", "Player Two")
        ], startedAt, [pack]), Settings(targetScore: 200));
        using var payload = JsonDocument.Parse("{}");

        var result = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "skip-1", 1, startedAt.AddSeconds(1)),
            "alias.skip", payload.RootElement);

        Assert.True(result.Accepted);
        Assert.Equal("completed", result.State.GetProperty("phase").GetString());
        Assert.Equal(1, result.State.GetProperty("currentCardIndex").GetInt32());
    }


}
