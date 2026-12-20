using System.Text.Json;
using OkParty.Contracts.Games;
using OkParty.Games.Alias;
using Xunit;

namespace OkParty.Games.Alias.Tests;

public sealed class AliasGameModuleTests
{
    private readonly AliasGameModule _module = new();

    private static JsonElement Settings(int targetScore = 2, bool skipPenalty = false, bool completeLastWordAfterTimeout = true) =>
        JsonDocument.Parse(JsonSerializer.Serialize(new { roundDurationSeconds = 60, targetScore, teamCount = 2, skipPenalty, completeLastWordAfterTimeout })).RootElement.Clone();

    private static (GameStartResult Start, DateTimeOffset StartedAt) StartGame(int targetScore = 2, bool skipPenalty = false)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var start = new AliasGameModule().Start(
            new GameStartContext("room-1",
            [
                new GameParticipant("p1", "Player One", "0"),
                new GameParticipant("p2", "Player Two", "1"),
                new GameParticipant("p3", "Player Three", "0")
            ], startedAt), Settings(targetScore, skipPenalty));
        return (start, startedAt);
    }

    [Fact]
    public void Start_UsesPlayerTeamChoicesAndCustomTeamNames()
    {
        using var settings = JsonDocument.Parse("""{"roundDurationSeconds":75,"targetScore":40,"teamOneName":"Cats","teamTwoName":"Dogs"}""");
        var startedAt = DateTimeOffset.UtcNow;
        var result = _module.Start(new GameStartContext("room-1",
        [
            new GameParticipant("p1", "Player One", "1"),
            new GameParticipant("p2", "Player Two", "0"),
            new GameParticipant("p3", "Player Three", "1"),
            new GameParticipant("p4", "Player Four", "0")
        ], startedAt), settings.RootElement);

        Assert.True(result.Accepted);
        Assert.Equal("Cats", result.InitialState.GetProperty("teamNames")[0].GetString());
        Assert.Equal("Dogs", result.InitialState.GetProperty("teamNames")[1].GetString());
        var teams = result.InitialState.GetProperty("members").EnumerateArray()
            .ToDictionary(x => x.GetProperty("memberId").GetString()!, x => x.GetProperty("team").GetInt32());
        Assert.Equal(1, teams["p1"]);
        Assert.Equal(0, teams["p2"]);
        Assert.Equal(1, teams["p3"]);
        Assert.Equal(0, teams["p4"]);
    }

    [Fact]
    public void Start_RejectsPlayersWithoutTeamChoices()
    {
        using var settings = JsonDocument.Parse("""{"roundDurationSeconds":60,"targetScore":30,"teamCount":2}""");
        var startedAt = DateTimeOffset.UtcNow;
        var result = _module.Start(new GameStartContext("room-1",
        [
            new GameParticipant("p1", "Player One", "0"),
            new GameParticipant("p2", "Player Two", "1"),
            new GameParticipant("p3", "Player Three", "0"),
            new GameParticipant("p4", "Player Four")
        ], startedAt), settings.RootElement);

        Assert.False(result.Accepted);
        Assert.Equal("alias.all_players_must_choose_team", result.ErrorCode);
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
    public void CorrectAnswer_IncrementsScoreWithoutEndingTeamTurn()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var result = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "cmd-1", 1, startedAt.AddSeconds(1)),
            "alias.correct", payload.RootElement);

        Assert.True(result.Accepted);
        Assert.Equal(1, result.State.GetProperty("scores").GetProperty("0").GetInt32());
        Assert.Equal(0, result.State.GetProperty("currentTeam").GetInt32());
        Assert.Equal("p1", result.State.GetProperty("currentTurnMemberId").GetString());
        Assert.Equal(1, result.State.GetProperty("currentTurnCorrect").GetInt32());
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
    public void ReachingTargetScore_CompletesGameAfterTimedTurnEnds()
    {
        var (start, startedAt) = StartGame(targetScore: 1);
        using var payload = JsonDocument.Parse("{}");
        var score = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "cmd-1", 1, startedAt.AddSeconds(1)),
            "alias.correct", payload.RootElement);
        var timeout = _module.HandleCommand(score.State,
            new GameCommandContext("room-1", "room-1", "__system__", "timer-1", 2, startedAt.AddSeconds(61)),
            "alias.timeout", payload.RootElement);
        var finalWord = _module.HandleCommand(timeout.State,
            new GameCommandContext("room-1", "room-1", "p1", "cmd-final", 3, startedAt.AddSeconds(62)),
            "alias.correct", payload.RootElement);
        var completed = _module.HandleCommand(finalWord.State,
            new GameCommandContext("room-1", "room-1", "host", "finish-review", 4, startedAt.AddSeconds(63), "Host"),
            "alias.host.finish-review", payload.RootElement);

        Assert.True(score.Accepted);
        Assert.Equal("resolving", timeout.State.GetProperty("phase").GetString());
        Assert.Equal("review", finalWord.State.GetProperty("phase").GetString());
        Assert.True(completed.Accepted);
        Assert.Equal("completed", completed.State.GetProperty("phase").GetString());
    }

    [Fact]
    public void ExhaustingThirtyCardDeck_DoesNotDeclareWinnerBelowTargetAndTurnStillEndsByTimer()
    {
        var (start, startedAt) = StartGame(targetScore: 30, skipPenalty: true);
        using var payload = JsonDocument.Parse("{}");
        var state = start.InitialState;
        for (var index = 0; index < 29; index++)
        {
            var result = _module.HandleCommand(state,
                new GameCommandContext("room-1", "room-1", "p1", $"correct-{index}", index + 1, startedAt.AddSeconds(index + 1)),
                "alias.correct", payload.RootElement);
            Assert.True(result.Accepted);
            Assert.Equal("playing", result.State.GetProperty("phase").GetString());
            state = result.State;
        }

        var skipped = _module.HandleCommand(state,
            new GameCommandContext("room-1", "room-1", "p1", "skip-30", 30, startedAt.AddSeconds(30)),
            "alias.skip", payload.RootElement);
        Assert.True(skipped.Accepted);
        Assert.Equal(28, skipped.State.GetProperty("scores").GetProperty("0").GetInt32());
        Assert.Equal("playing", skipped.State.GetProperty("phase").GetString());
        Assert.Equal(0, skipped.State.GetProperty("currentCardIndex").GetInt32());

        var timeout = _module.HandleCommand(skipped.State,
            new GameCommandContext("room-1", "room-1", "__system__", "timer-30", 31, startedAt.AddSeconds(61)),
            "alias.timeout", payload.RootElement);
        Assert.True(timeout.Accepted);
        Assert.Equal("resolving", timeout.State.GetProperty("phase").GetString());

        var finalWord = _module.HandleCommand(timeout.State,
            new GameCommandContext("room-1", "room-1", "p1", "last-word", 32, startedAt.AddSeconds(62)),
            "alias.correct", payload.RootElement);
        Assert.True(finalWord.Accepted);
        Assert.Equal("review", finalWord.State.GetProperty("phase").GetString());

        var reviewed = _module.HandleCommand(finalWord.State,
            new GameCommandContext("room-1", "room-1", "host", "finish-review-30", 33, startedAt.AddSeconds(63), "Host"),
            "alias.host.finish-review", payload.RootElement);
        Assert.True(reviewed.Accepted);
        Assert.Equal("ready", reviewed.State.GetProperty("phase").GetString());
        Assert.Equal(29, reviewed.State.GetProperty("scores").GetProperty("0").GetInt32());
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
        Assert.Equal("resolving", result.State.GetProperty("phase").GetString());
        Assert.Equal(0, result.State.GetProperty("currentTeam").GetInt32());
        Assert.Equal("p1", result.State.GetProperty("currentTurnMemberId").GetString());
        Assert.Equal(JsonValueKind.Null, result.State.GetProperty("turnEndsAt").ValueKind);
    }

    [Fact]
    public void ServerTimeout_SkipsFinalWordWhenRuleIsDisabled()
    {
        var startedAt = DateTimeOffset.UtcNow;
        var start = new AliasGameModule().Start(
            new GameStartContext("room-1",
            [
                new GameParticipant("p1", "Player One", "0"),
                new GameParticipant("p2", "Player Two", "1")
            ], startedAt), Settings(completeLastWordAfterTimeout: false));
        using var payload = JsonDocument.Parse("{}");

        var timeout = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "__system__", "timer-1", 1, startedAt.AddSeconds(61)),
            "alias.timeout", payload.RootElement);

        Assert.True(timeout.Accepted);
        Assert.Equal("review", timeout.State.GetProperty("phase").GetString());
    }

    [Fact]
    public void NextTeamMustAuthorizeStartingItsTurn()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var timeout = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "__system__", "timer-1", 1, startedAt.AddSeconds(61)),
            "alias.timeout", payload.RootElement);
        var resolved = _module.HandleCommand(timeout.State,
            new GameCommandContext("room-1", "room-1", "p1", "resolve-1", 2, startedAt.AddSeconds(62)),
            "alias.correct", payload.RootElement);
        var review = _module.HandleCommand(resolved.State,
            new GameCommandContext("room-1", "room-1", "host", "review-1", 3, startedAt.AddSeconds(63), "Host"),
            "alias.host.finish-review", payload.RootElement);

        Assert.Equal("ready", review.State.GetProperty("phase").GetString());
        Assert.Equal("p2", review.State.GetProperty("currentTurnMemberId").GetString());
        var denied = _module.HandleCommand(review.State,
            new GameCommandContext("room-1", "room-1", "p1", "start-wrong", 4, startedAt.AddSeconds(64)),
            "alias.start_turn", payload.RootElement);
        Assert.False(denied.Accepted);

        var started = _module.HandleCommand(review.State,
            new GameCommandContext("room-1", "room-1", "p2", "start-right", 5, startedAt.AddSeconds(65)),
            "alias.start_turn", payload.RootElement);
        Assert.True(started.Accepted);
        Assert.Equal("playing", started.State.GetProperty("phase").GetString());
        Assert.Equal(startedAt.AddSeconds(125), started.State.GetProperty("turnEndsAt").GetDateTimeOffset());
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
        Assert.Equal(0, result.State.GetProperty("currentTeam").GetInt32());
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
    public void TeamMembers_KeepTheirTeamUntilTimerExpires()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var first = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "cmd-1", 1, startedAt.AddSeconds(1)),
            "alias.skip", payload.RootElement);
        var second = _module.HandleCommand(first.State,
            new GameCommandContext("room-1", "room-1", "p1", "cmd-2", 2, startedAt.AddSeconds(2)),
            "alias.skip", payload.RootElement);

        Assert.True(first.Accepted);
        Assert.True(second.Accepted);
        Assert.Equal(0, second.State.GetProperty("currentTeam").GetInt32());
        Assert.Equal(2, second.State.GetProperty("currentTurnSkipped").GetInt32());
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
        using var packPayload = JsonDocument.Parse("""{"words":[{"text":"one","forbiddenWords":["first","single"]},{"text":"two","forbiddenWords":["second"]},{"text":"three"}]}""");
        var pack = new GameContentPackSnapshot(Guid.NewGuid(), "alias.words", 7, 1,
            "My private pack", packPayload.RootElement.Clone());
        var result = _module.Start(new GameStartContext("room-1",
        [
            new GameParticipant("p1", "Player One", "0"),
            new GameParticipant("p2", "Player Two", "1")
        ], startedAt, [pack]), Settings());

        Assert.True(result.Accepted);
        var cards = result.InitialState.GetProperty("cards").EnumerateArray().Select(x => x.GetProperty("text").GetString()).ToArray();
        Assert.Equal(3, cards.Length);
        Assert.Equal(3, cards.Distinct().Count());
        Assert.All(new[] { "one", "two", "three" }, word => Assert.Contains(word, cards));
        Assert.Equal(7, result.InitialState.GetProperty("contentPacks")[0].GetProperty("version").GetInt32());
    }

    [Fact]
    public void ProjectState_OnlyShowsCurrentWordToExplainingPlayer()
    {
        var startedAt = DateTimeOffset.UtcNow;
        using var packPayload = JsonDocument.Parse("""{"words":[{"text":"secret","forbiddenWords":["hidden","forbidden"]}]}""");
        var pack = new GameContentPackSnapshot(Guid.NewGuid(), "alias.words", 1, 1,
            "Private cards", packPayload.RootElement.Clone());
        var start = _module.Start(new GameStartContext("room-1",
        [
            new GameParticipant("p1", "Player One", "0"),
            new GameParticipant("p2", "Player Two", "1")
        ], startedAt, [pack]), Settings());
        var explainer = _module.ProjectState(start.InitialState, new GameViewer("p1", "Player"));
        var teammate = _module.ProjectState(start.InitialState, new GameViewer("p2", "Player"));
        var bigScreen = _module.ProjectState(start.InitialState, new GameViewer("__big_screen__", "BigScreen"));

        Assert.True(explainer.TryGetProperty("currentWord", out _));
        Assert.False(explainer.TryGetProperty("forbiddenWords", out _));
        Assert.False(teammate.TryGetProperty("currentWord", out _));
        Assert.False(teammate.TryGetProperty("forbiddenWords", out _));
        Assert.False(bigScreen.TryGetProperty("currentWord", out _));
        Assert.False(bigScreen.TryGetProperty("forbiddenWords", out _));
        Assert.False(explainer.TryGetProperty("cards", out _));
        Assert.False(teammate.TryGetProperty("cards", out _));
        Assert.False(teammate.TryGetProperty("contentPacks", out _));
        Assert.False(bigScreen.TryGetProperty("cards", out _));
        Assert.False(bigScreen.TryGetProperty("contentPacks", out _));
    }

    [Fact]
    public void ExhaustingSelectedDeck_RecyclesCardsAndKeepsTimedTurnActive()
    {
        var startedAt = DateTimeOffset.UtcNow;
        using var packPayload = JsonDocument.Parse("""{"words":[{"text":"only"}]}""");
        var pack = new GameContentPackSnapshot(Guid.NewGuid(), "alias.words", 1, 1,
            "One word", packPayload.RootElement.Clone());
        var start = _module.Start(new GameStartContext("room-1",
        [
            new GameParticipant("p1", "Player One", "0"),
            new GameParticipant("p2", "Player Two", "1")
        ], startedAt, [pack]), Settings(targetScore: 200));
        using var payload = JsonDocument.Parse("{}");

        var skipped = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "skip-1", 1, startedAt.AddSeconds(1)),
            "alias.skip", payload.RootElement);

        Assert.True(skipped.Accepted);
        Assert.Equal("playing", skipped.State.GetProperty("phase").GetString());
        Assert.Equal(0, skipped.State.GetProperty("currentCardIndex").GetInt32());

        var timeout = _module.HandleCommand(skipped.State,
            new GameCommandContext("room-1", "room-1", "__system__", "timer-1", 2, startedAt.AddSeconds(61)),
            "alias.timeout", payload.RootElement);
        Assert.True(timeout.Accepted);
        Assert.Equal("resolving", timeout.State.GetProperty("phase").GetString());

        var finalWord = _module.HandleCommand(timeout.State,
            new GameCommandContext("room-1", "room-1", "p1", "last-word", 3, startedAt.AddSeconds(62)),
            "alias.correct", payload.RootElement);
        Assert.True(finalWord.Accepted);
        Assert.Equal("review", finalWord.State.GetProperty("phase").GetString());

        var nextTurn = _module.HandleCommand(finalWord.State,
            new GameCommandContext("room-1", "room-1", "host", "finish-review", 4, startedAt.AddSeconds(63), "Host"),
            "alias.host.finish-review", payload.RootElement);
        Assert.True(nextTurn.Accepted);
        Assert.Equal("ready", nextTurn.State.GetProperty("phase").GetString());
    }



    [Fact]
    public void HostCanPauseAndResume_KeepingRemainingTurnTime()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var paused = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "host", "pause-1", 1, startedAt.AddSeconds(10), "Host"),
            "alias.host.pause", payload.RootElement);

        Assert.True(paused.Accepted);
        Assert.Equal("paused", paused.State.GetProperty("phase").GetString());
        Assert.Equal(50, paused.State.GetProperty("pausedRemainingSeconds").GetInt32());
        Assert.Null(_module.GetNextScheduledAction(paused.State));

        var resumedAt = startedAt.AddSeconds(100);
        var resumed = _module.HandleCommand(paused.State,
            new GameCommandContext("room-1", "room-1", "host", "resume-1", 2, resumedAt, "Host"),
            "alias.host.resume", payload.RootElement);

        Assert.True(resumed.Accepted);
        Assert.Equal("playing", resumed.State.GetProperty("phase").GetString());
        Assert.Equal(resumedAt.AddSeconds(50), resumed.State.GetProperty("turnEndsAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, resumed.State.GetProperty("pausedRemainingSeconds").ValueKind);
    }

    [Fact]
    public void NonHostCannotPauseOrResumeGame()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var result = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "pause-1", 1, startedAt.AddSeconds(1), "Player"),
            "alias.host.pause", payload.RootElement);

        Assert.False(result.Accepted);
        Assert.Equal("platform.host_only", result.ErrorCode);
    }

    [Fact]
    public void SkipPenalty_DecrementsCurrentTeamScoreAndAdvancesCard()
    {
        var (start, startedAt) = StartGame(skipPenalty: true);
        using var payload = JsonDocument.Parse("{}");
        var first = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "correct-1", 1, startedAt.AddSeconds(1)),
            "alias.correct", payload.RootElement);
        var second = _module.HandleCommand(first.State,
            new GameCommandContext("room-1", "room-1", "p1", "skip-1", 2, startedAt.AddSeconds(2)),
            "alias.skip", payload.RootElement);
        Assert.True(second.Accepted);
        Assert.Equal(0, second.State.GetProperty("scores").GetProperty("0").GetInt32());
        Assert.Equal(2, second.State.GetProperty("currentCardIndex").GetInt32());
        Assert.Equal("alias.card_skipped", Assert.Single(second.Events).EventType);
    }

    [Fact]
    public void SkipPenalty_CanReduceTeamScoreBelowZero()
    {
        var (start, startedAt) = StartGame(skipPenalty: true);
        using var payload = JsonDocument.Parse("{}");
        var skipped = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "skip-negative", 1, startedAt.AddSeconds(1)),
            "alias.skip", payload.RootElement);

        Assert.True(skipped.Accepted);
        Assert.Equal(-1, skipped.State.GetProperty("scores").GetProperty("0").GetInt32());
        Assert.Equal(-1, skipped.Events.Single().Payload.GetProperty("score").GetInt32());
    }

    [Fact]
    public void HostCanCorrectWordResultDuringRoundReviewAndScoreIsReconciled()
    {
        var (start, startedAt) = StartGame(skipPenalty: true);
        using var payload = JsonDocument.Parse("{}");
        var skipped = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "skip-1", 1, startedAt.AddSeconds(1)),
            "alias.skip", payload.RootElement);
        var timeout = _module.HandleCommand(skipped.State,
            new GameCommandContext("room-1", "room-1", "__system__", "timer-1", 2, startedAt.AddSeconds(61)),
            "alias.timeout", payload.RootElement);
        var resolved = _module.HandleCommand(timeout.State,
            new GameCommandContext("room-1", "room-1", "p1", "resolve-1", 3, startedAt.AddSeconds(62)),
            "alias.skip", payload.RootElement);
        var reviewPayload = JsonDocument.Parse("{\"wordIndex\":0,\"correct\":true}");
        var corrected = _module.HandleCommand(resolved.State,
            new GameCommandContext("room-1", "room-1", "host", "review-1", 4, startedAt.AddSeconds(63), "Host"),
            "alias.host.review-word", reviewPayload.RootElement);

        Assert.True(corrected.Accepted);
        Assert.True(corrected.State.GetProperty("turnWords")[0].GetProperty("correct").GetBoolean());
        Assert.Equal(0, corrected.State.GetProperty("scores").GetProperty("0").GetInt32());
        Assert.Equal(1, corrected.State.GetProperty("currentTurnCorrect").GetInt32());
        Assert.Equal(1, corrected.State.GetProperty("currentTurnSkipped").GetInt32());
    }

    [Fact]
    public void SkipPenalty_CannotReduceScoreBelowZero()
    {
        var (start, startedAt) = StartGame(skipPenalty: true);
        using var payload = JsonDocument.Parse("{}");
        var result = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "penalty-1", 1, startedAt.AddSeconds(1)),
            "alias.skip", payload.RootElement);

        Assert.True(result.Accepted);
        Assert.Equal(0, result.State.GetProperty("scores").GetProperty("0").GetInt32());
    }



    [Fact]
    public void Timeout_KeepsTheCurrentWordUntilTheExplainerResolvesIt()
    {
        var (start, startedAt) = StartGame();
        using var payload = JsonDocument.Parse("{}");
        var timeout = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "__system__", "timer-1", 1, startedAt.AddSeconds(61)),
            "alias.timeout", payload.RootElement);

        Assert.True(timeout.Accepted);
        Assert.Equal("resolving", timeout.State.GetProperty("phase").GetString());
        Assert.Equal(0, timeout.State.GetProperty("currentCardIndex").GetInt32());
        Assert.True(_module.ProjectState(timeout.State, new GameViewer("p1", "Player")).TryGetProperty("currentWord", out _));

        var resolved = _module.HandleCommand(timeout.State,
            new GameCommandContext("room-1", "room-1", "p1", "final-word", 2, startedAt.AddSeconds(62)),
            "alias.correct", payload.RootElement);
        Assert.True(resolved.Accepted);
        Assert.Equal("review", resolved.State.GetProperty("phase").GetString());
        Assert.Equal(1, resolved.State.GetProperty("currentCardIndex").GetInt32());
        Assert.Equal(1, resolved.State.GetProperty("turnWords").GetArrayLength());
    }

    [Fact]
    public void ManualTeamMode_SupportsThreeTeamsAndCustomNames()
    {
        using var settings = JsonDocument.Parse("""{"roundDurationSeconds":60,"targetScore":30,"teamCount":3,"teamOneName":"Red","teamTwoName":"Blue","teamThreeName":"Gold"}""");
        var result = _module.Start(new GameStartContext("room-1",
        [
            new GameParticipant("p1", "Player One", "0"),
            new GameParticipant("p2", "Player Two", "1"),
            new GameParticipant("p3", "Player Three", "2"),
            new GameParticipant("p4", "Player Four", "0"),
            new GameParticipant("p5", "Player Five", "1"),
            new GameParticipant("p6", "Player Six", "2")
        ], DateTimeOffset.UtcNow), settings.RootElement);

        Assert.True(result.Accepted);
        Assert.Equal(3, result.InitialState.GetProperty("teamNames").GetArrayLength());
        Assert.Equal(3, result.InitialState.GetProperty("scores").EnumerateObject().Count());
        Assert.Equal("Gold", result.InitialState.GetProperty("teamNames")[2].GetString());
    }
}
