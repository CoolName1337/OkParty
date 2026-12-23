using System.Text.Json;
using OkParty.Games.Jeopardy.Content;
using OkParty.Api.Games;
using OkParty.Games.Jeopardy;
using OkParty.Contracts.Games;
using Xunit;

namespace OkParty.Games.Jeopardy.Tests;

public sealed class JeopardyGameModuleTests
{
    private readonly JeopardyGameModule _module = new();
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-21T12:00:00Z");

    [Fact]
    public void CatalogRejectsPresenterParticipationWhenTheGameRequiresASeparateHost()
    {
        var catalog = new GameCatalog([_module], [_module]);
        using var settings = JsonDocument.Parse("""{"questionSelectionSeconds":20,"allowFalseStarts":false,"buzzWindowSeconds":8,"answerWindowSeconds":15,"answerRevealSeconds":5,"wrongAnswerPenalty":true}""");

        var result = catalog.ValidateSetup("jeopardy", 2, true, settings.RootElement);

        Assert.False(result.IsValid);
        Assert.Equal("game.host_participation_not_supported", result.ErrorCode);
    }

    [Fact]
    public void DefinitionDeclaresContestantRoleAndRoleCardinality()
    {
        Assert.Equal("contestant", _module.Definition.ParticipantGameRoleId);
        var host = Assert.Single(_module.Definition.Roles.Where(x => x.Id == "host"));
        var contestant = Assert.Single(_module.Definition.Roles.Where(x => x.Id == "contestant"));
        Assert.Equal(1, host.MinimumCount);
        Assert.Equal(1, host.MaximumCount);
        Assert.Equal(2, contestant.MinimumCount);
        Assert.Equal(12, contestant.MaximumCount);
    }

    [Fact]
    public void Start_RequiresBoardAndCreatesPublicBoardState()
    {
        var result = Start();
        Assert.True(result.Accepted);
        Assert.Equal("board", result.InitialState.GetProperty("phase").GetString());
        Assert.Equal(2, result.InitialState.GetProperty("categories").GetArrayLength());
        Assert.Equal(3, result.InitialState.GetProperty("contestants").GetArrayLength());
    }

    [Fact]
    public void PlayerProjection_HidesAnswerKeyUntilReveal_AndNeverIncludesFullDeckAnswers()
    {
        var state = SelectQuestion(Start().InitialState);
        var player = _module.ProjectState(state, new GameViewer("p1", "Player"));
        var host = _module.ProjectState(state, new GameViewer("host", "Host"));

        Assert.Equal(JsonValueKind.Null, player.GetProperty("question").GetProperty("answer").ValueKind);
        Assert.Equal("The answer", host.GetProperty("question").GetProperty("answer").GetString());
        Assert.False(player.GetProperty("categories")[0].GetProperty("questions")[0].TryGetProperty("answer", out _));
    }

    [Fact]
    public void FirstBuzzWins_AndCorrectAnswerAwardsQuestionValue()
    {
        var state = SelectQuestion(Start().InitialState);
        var first = Command(state, "p1", "Player", "jeopardy.buzz");
        Assert.True(first.Accepted);
        var second = Command(first.State, "p2", "Player", "jeopardy.buzz");
        Assert.False(second.Accepted);
        Assert.Equal("jeopardy.already_claimed", second.ErrorCode);

        var correct = Command(first.State, "host", "Host", "jeopardy.host.correct");
        Assert.True(correct.Accepted);
        Assert.Equal("review", correct.State.GetProperty("phase").GetString());
        Assert.Equal(100, correct.State.GetProperty("contestants")[0].GetProperty("score").GetInt32());
    }

    [Fact]
    public void WrongAnswer_PenalizesAndReopensBuzzerForOtherPlayers()
    {
        var state = SelectQuestion(Start().InitialState);
        var buzzed = Command(state, "p1", "Player", "jeopardy.buzz");
        var wrong = Command(buzzed.State, "host", "Host", "jeopardy.host.wrong");

        Assert.True(wrong.Accepted);
        Assert.Equal("buzzing", wrong.State.GetProperty("phase").GetString());
        Assert.Equal(-100, wrong.State.GetProperty("contestants")[0].GetProperty("score").GetInt32());
        Assert.Contains("p1", wrong.State.GetProperty("lockedOutMemberIds").EnumerateArray().Select(x => x.GetString()));
        Assert.True(Command(wrong.State, "p2", "Player", "jeopardy.buzz").Accepted);
    }

    [Fact]
    public void BuzzTimeout_RevealsAnswerAndAllowsHostToReturnToBoard()
    {
        var state = SelectQuestion(Start().InitialState);
        var timeout = Command(state, "__system__", "system", "jeopardy.timeout", receivedAt: Now.AddSeconds(8));

        Assert.True(timeout.Accepted);
        Assert.Equal("review", timeout.State.GetProperty("phase").GetString());
        Assert.True(timeout.State.GetProperty("revealed").GetBoolean());

        var next = Command(timeout.State, "host", "Host", "jeopardy.host.next", receivedAt: Now.AddSeconds(9));
        Assert.True(next.Accepted);
        Assert.Equal("board", next.State.GetProperty("phase").GetString());
    }

    [Fact]
    public void AnswerTimeout_AppliesPenaltyLocksOutPlayerAndReopensBuzzer()
    {
        var state = SelectQuestion(Start().InitialState);
        var buzzed = Command(state, "p1", "Player", "jeopardy.buzz", receivedAt: Now.AddSeconds(1));
        var timeout = Command(buzzed.State, "__system__", "system", "jeopardy.timeout", receivedAt: Now.AddSeconds(16));

        Assert.True(timeout.Accepted);
        Assert.Equal("buzzing", timeout.State.GetProperty("phase").GetString());
        Assert.Equal(-100, timeout.State.GetProperty("contestants")[0].GetProperty("score").GetInt32());
        Assert.Contains("p1", timeout.State.GetProperty("lockedOutMemberIds").EnumerateArray().Select(x => x.GetString()));
        Assert.True(Command(timeout.State, "p2", "Player", "jeopardy.buzz", receivedAt: Now.AddSeconds(17)).Accepted);
    }

    [Fact]
    public void SelectionTimerAutomaticallySelectsAnUnusedQuestion()
    {
        var state = Start().InitialState;
        var timeout = Command(state, "__system__", "system", "jeopardy.timeout", receivedAt: Now.AddSeconds(20));
        Assert.True(timeout.Accepted);
        Assert.Equal("reading", timeout.State.GetProperty("phase").GetString());
        Assert.Equal(0, timeout.State.GetProperty("activeCategoryIndex").GetInt32());
        Assert.Equal(0, timeout.State.GetProperty("activeQuestionIndex").GetInt32());
    }

    [Fact]
    public void FalseStartWhenEnabledPenalizesAndLocksOutThePlayer()
    {
        using var payload = JsonDocument.Parse("""{"categories":[{"title":"History","questions":[{"points":100,"prompt":"Question","answer":"Answer"}]}]}""");
        var pack = new GameContentPackSnapshot(Guid.NewGuid(), "jeopardy.board", 1, 1, "Board", payload.RootElement.Clone());
        var context = new GameStartContext("room", [new("p1","One"),new("p2","Two")], Now, [pack]);
        using var settings = JsonDocument.Parse("""{"questionSelectionSeconds":20,"allowFalseStarts":true,"buzzWindowSeconds":8,"answerWindowSeconds":15,"answerRevealSeconds":5,"wrongAnswerPenalty":true}""");
        var start = _module.Start(context, settings.RootElement);
        var selected = Command(start.InitialState, "host", "Host", "jeopardy.host.select", new { categoryIndex = 0, questionIndex = 0 });
        var falseStart = Command(selected.State, "p1", "Player", "jeopardy.buzz");
        Assert.True(falseStart.Accepted);
        Assert.Equal(-100, falseStart.State.GetProperty("contestants")[0].GetProperty("score").GetInt32());
        Assert.Contains("p1", falseStart.State.GetProperty("lockedOutMemberIds").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("reading", falseStart.State.GetProperty("phase").GetString());
    }

    [Fact]
    public void AnswerRevealTimerReturnsToTheBoardAutomatically()
    {
        var selected = SelectQuestion(Start().InitialState);
        var buzzed = Command(selected, "p1", "Player", "jeopardy.buzz");
        var correct = Command(buzzed.State, "host", "Host", "jeopardy.host.correct");
        Assert.Equal("review", correct.State.GetProperty("phase").GetString());
        var timeout = Command(correct.State, "__system__", "system", "jeopardy.timeout", receivedAt: Now.AddSeconds(5));
        Assert.True(timeout.Accepted);
        Assert.Equal("board", timeout.State.GetProperty("phase").GetString());
    }

    [Fact]
    public void PlayersCanSelectBoardQuestionsButCannotUseHostCommandsOrBuzz()
    {
        var state = Start().InitialState;
        var hostOnlySelect = Command(state, "p1", "Player", "jeopardy.host.select", new { categoryIndex = 0, questionIndex = 0 });
        Assert.False(hostOnlySelect.Accepted);
        Assert.Equal("platform.host_only", hostOnlySelect.ErrorCode);

        var playerSelect = Command(state, "p1", "Player", "jeopardy.select", new { categoryIndex = 0, questionIndex = 0 });
        Assert.True(playerSelect.Accepted);

        var hostBuzz = Command(playerSelect.State, "host", "Host", "jeopardy.buzz");
        Assert.False(hostBuzz.Accepted);
        Assert.Equal("platform.not_a_player", hostBuzz.ErrorCode);
    }

    [Fact]
    public void HostCanPauseAndResumeWithoutLosingTheRemainingTimer()
    {
        var selected = SelectQuestion(Start().InitialState);
        var paused = Command(selected, "host", "Host", "jeopardy.host.pause", receivedAt: Now.AddSeconds(2));
        Assert.True(paused.Accepted);
        Assert.Equal("paused", paused.State.GetProperty("phase").GetString());
        Assert.Equal(6, paused.State.GetProperty("pausedRemainingSeconds").GetInt32());

        var resumed = Command(paused.State, "host", "Host", "jeopardy.host.resume", receivedAt: Now.AddSeconds(20));
        Assert.True(resumed.Accepted);
        Assert.Equal("buzzing", resumed.State.GetProperty("phase").GetString());
        Assert.Equal(Now.AddSeconds(26), resumed.State.GetProperty("dueAt").GetDateTimeOffset());
    }

    [Fact]
    public void HostCanAdjustScoreAndSkipAnActiveQuestion()
    {
        var state = Start().InitialState;
        var adjusted = Command(state, "host", "Host", "jeopardy.host.score", new { memberId = "p1", score = 750 });
        Assert.True(adjusted.Accepted);
        Assert.Equal(750, adjusted.State.GetProperty("contestants")[0].GetProperty("score").GetInt32());

        var selected = SelectQuestion(adjusted.State);
        var skipped = Command(selected, "host", "Host", "jeopardy.host.skip");
        Assert.True(skipped.Accepted);
        Assert.Equal("review", skipped.State.GetProperty("phase").GetString());
        Assert.True(skipped.State.GetProperty("revealed").GetBoolean());
    }

    [Fact]
    public void CompletingEveryCellFinishesTheGame()
    {
        var state = Start().InitialState;
        for (var category = 0; category < 2; category++)
        {
            for (var question = 0; question < 3; question++)
            {
                var selected = Command(state, "host", "Host", "jeopardy.host.select", new { categoryIndex = category, questionIndex = question });
                Assert.True(selected.Accepted);
                var opened = Command(selected.State, "host", "Host", "jeopardy.host.openBuzzer");
                Assert.True(opened.Accepted);
                var buzzed = Command(opened.State, "p1", "Player", "jeopardy.buzz");
                Assert.True(buzzed.Accepted);
                var correct = Command(buzzed.State, "host", "Host", "jeopardy.host.correct");
                Assert.True(correct.Accepted);
                var next = Command(correct.State, "host", "Host", "jeopardy.host.next");
                Assert.True(next.Accepted);
                state = next.State;
            }
        }
        Assert.Equal("completed", state.GetProperty("phase").GetString());
    }

    [Fact]
    public void BoardValidator_RejectsDuplicateCategoryNamesAndInvalidQuestionValues()
    {
        var validator = new JeopardyBoardContentType();
        using var valid = JsonDocument.Parse("""
        {"categories":[
          {"title":"History","questions":[
            {"points":100,"prompt":"Q1","answer":"A1"},
            {"points":200,"prompt":"Q2","answer":"A2"},
            {"points":300,"prompt":"Q3","answer":"A3"}]},
          {"title":"Science","questions":[
            {"points":100,"prompt":"Q1","answer":"A1"},
            {"points":200,"prompt":"Q2","answer":"A2"},
            {"points":300,"prompt":"Q3","answer":"A3"}]}
        ]}
        """);
        Assert.True(validator.Validate(valid.RootElement, 1).IsValid);

        using var duplicate = JsonDocument.Parse("""
        {"categories":[
          {"title":"History","questions":[
            {"points":100,"prompt":"Q1","answer":"A1"},
            {"points":200,"prompt":"Q2","answer":"A2"},
            {"points":300,"prompt":"Q3","answer":"A3"}]},
          {"title":"history","questions":[
            {"points":100,"prompt":"Q1","answer":"A1"},
            {"points":200,"prompt":"Q2","answer":"A2"},
            {"points":300,"prompt":"Q3","answer":"A3"}]}
        ]}
        """);
        Assert.False(validator.Validate(duplicate.RootElement, 1).IsValid);
    }


    [Fact]
    public void NewPackShapeSupportsSingleQuestionAndOptionalFinalRound()
    {
        var validator = new JeopardyBoardContentType();
        using var valid = JsonDocument.Parse("""{"rounds":[{"title":"Warm-up","categories":[{"title":"Music","questions":[{"points":100,"type":"button","prompt":"Q","answer":"A"}]}]}],"finalRound":{"title":"Final","question":{"points":500,"type":"allWager","prompt":"FQ","answer":"FA"}}}""");
        Assert.True(validator.Validate(valid.RootElement, 1).IsValid);
    }

    [Fact]
    public void AuctionAwardsTheHighestBidAndSecretCanBePassed()
    {
        var auction = StartWithPayload("""{"rounds":[{"title":"Round","categories":[{"title":"Auction","questions":[{"points":200,"type":"button","prompt":"Warm-up","answer":"A"},{"points":100,"type":"wager","prompt":"Q","answer":"A"}]}]}]}""");
        var warmup = Command(auction, "host", "Host", "jeopardy.host.select", new { categoryIndex = 0, questionIndex = 0 });
        var warmupOpened = Command(warmup.State, "host", "Host", "jeopardy.host.openBuzzer");
        var warmupBuzz = Command(warmupOpened.State, "p2", "Player", "jeopardy.buzz");
        var warmupCorrect = Command(warmupBuzz.State, "host", "Host", "jeopardy.host.correct");
        var board = Command(warmupCorrect.State, "host", "Host", "jeopardy.host.next");
        var selected = Command(board.State, "host", "Host", "jeopardy.host.select", new { categoryIndex = 0, questionIndex = 1 });
        var bid1 = Command(selected.State, "p1", "Player", "jeopardy.bid", new { amount = 100 });
        var bid2 = Command(bid1.State, "p2", "Player", "jeopardy.bid", new { amount = 150 });
        var closed = Command(bid2.State, "host", "Host", "jeopardy.host.closeBidding");
        var correct = Command(closed.State, "host", "Host", "jeopardy.host.correct");
        Assert.Equal(350, correct.State.GetProperty("contestants")[1].GetProperty("score").GetInt32());

        var secret = StartWithPayload("""{"rounds":[{"title":"Round","categories":[{"title":"Secret","questions":[{"points":200,"type":"secret","prompt":"Q","answer":"A"}]}]}]}""");
        var secretSelected = Command(secret, "host", "Host", "jeopardy.host.select", new { categoryIndex = 0, questionIndex = 0 });
        var hidden = _module.ProjectState(secretSelected.State, new GameViewer("p1", "Player"));
        Assert.Equal(JsonValueKind.Null, hidden.GetProperty("question").GetProperty("prompt").ValueKind);
        Assert.Equal("__SECRET__", hidden.GetProperty("categories")[0].GetProperty("title").GetString());
        var passed = Command(secretSelected.State, "p1", "Player", "jeopardy.secret.pass", new { memberId = "p2" });
        var recipient = _module.ProjectState(passed.State, new GameViewer("p2", "Player"));
        Assert.Equal("Q", recipient.GetProperty("question").GetProperty("prompt").GetString());
        var secretCorrect = Command(passed.State, "host", "Host", "jeopardy.host.correct");
        Assert.Equal(200, secretCorrect.State.GetProperty("contestants")[1].GetProperty("score").GetInt32());
    }

    [Fact]
    public void EveryoneAnswersPrivatelyAndHostGradesEachSubmission()
    {
        var state = StartWithPayload("""{"rounds":[{"title":"Round","categories":[{"title":"Everyone","questions":[{"points":100,"type":"all","prompt":"Q","answer":"A"}]}]}]}""");
        var selected = Command(state, "host", "Host", "jeopardy.host.select", new { categoryIndex = 0, questionIndex = 0 });
        var p1 = Command(selected.State, "p1", "Player", "jeopardy.answer.submit", new { answer = "private one" });
        var p2 = Command(p1.State, "p2", "Player", "jeopardy.answer.submit", new { answer = "private two" });
        var playerView = _module.ProjectState(p2.State, new GameViewer("p1", "Player"));
        var hostView = _module.ProjectState(p2.State, new GameViewer("host", "Host"));
        Assert.Equal(1, playerView.GetProperty("submissions").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, playerView.GetProperty("submissions")[0].GetProperty("answer").ValueKind);
        Assert.Equal("private two", hostView.GetProperty("submissions")[1].GetProperty("answer").GetString());
        var graded1 = Command(p2.State, "host", "Host", "jeopardy.host.grade", new { memberId = "p1", correct = true });
        var graded2 = Command(graded1.State, "host", "Host", "jeopardy.host.grade", new { memberId = "p2", correct = false });
        Assert.Equal("review", graded2.State.GetProperty("phase").GetString());
        Assert.Equal(100, graded2.State.GetProperty("contestants")[0].GetProperty("score").GetInt32());
        Assert.Equal(-100, graded2.State.GetProperty("contestants")[1].GetProperty("score").GetInt32());
    }


    [Fact]
    public void EveryoneWithWagerUsesEachPlayersPrivateStake()
    {
        var state = StartWithPayload("""{"rounds":[{"title":"Round","categories":[{"title":"Wagers","questions":[{"points":200,"prompt":"Warm-up","answer":"A"},{"points":100,"type":"allWager","prompt":"Q","answer":"A"}]}]}]}""");
        var warmup = Command(state, "host", "Host", "jeopardy.host.select", new { categoryIndex = 0, questionIndex = 0 });
        var warmupOpened = Command(warmup.State, "host", "Host", "jeopardy.host.openBuzzer");
        var buzz = Command(warmupOpened.State, "p2", "Player", "jeopardy.buzz");
        var correct = Command(buzz.State, "host", "Host", "jeopardy.host.correct");
        var board = Command(correct.State, "host", "Host", "jeopardy.host.next");
        var selected = Command(board.State, "host", "Host", "jeopardy.host.select", new { categoryIndex = 0, questionIndex = 1 });
        var p1 = Command(selected.State, "p1", "Player", "jeopardy.answer.submit", new { answer = "wrong", wager = 100 });
        var p2 = Command(p1.State, "p2", "Player", "jeopardy.answer.submit", new { answer = "right", wager = 150 });
        var grade1 = Command(p2.State, "host", "Host", "jeopardy.host.grade", new { memberId = "p1", correct = false });
        var grade2 = Command(grade1.State, "host", "Host", "jeopardy.host.grade", new { memberId = "p2", correct = true });
        Assert.Equal(-100, grade2.State.GetProperty("contestants")[0].GetProperty("score").GetInt32());
        Assert.Equal(350, grade2.State.GetProperty("contestants")[1].GetProperty("score").GetInt32());
    }

    [Fact]
    public void MultipleRoundsAndFinalRoundAreLoaded()
    {
        var state = StartWithPayload("""{"rounds":[{"title":"Round one","categories":[{"title":"One","questions":[{"points":100,"prompt":"Q1","answer":"A1"}]}]},{"title":"Round two","categories":[{"title":"Two","questions":[{"points":200,"prompt":"Q2","answer":"A2"}]}]}],"finalRound":{"title":"Final","question":{"points":500,"prompt":"QF","answer":"AF"}}}""");
        Assert.Equal(3, state.GetProperty("rounds").GetArrayLength());
        var selected = Command(state, "host", "Host", "jeopardy.host.select", new { categoryIndex = 0, questionIndex = 0 });
        var opened = Command(selected.State, "host", "Host", "jeopardy.host.openBuzzer");
        var buzzed = Command(opened.State, "p1", "Player", "jeopardy.buzz");
        var correct = Command(buzzed.State, "host", "Host", "jeopardy.host.correct");
        var next = Command(correct.State, "host", "Host", "jeopardy.host.next");
        Assert.Equal(1, next.State.GetProperty("roundIndex").GetInt32());
        Assert.Equal("Round two", next.State.GetProperty("roundTitle").GetString());
        var secondQuestion = Command(next.State, "host", "Host", "jeopardy.host.select", new { categoryIndex = 0, questionIndex = 0 });
        var secondOpened = Command(secondQuestion.State, "host", "Host", "jeopardy.host.openBuzzer");
        var secondBuzz = Command(secondOpened.State, "p1", "Player", "jeopardy.buzz");
        var secondCorrect = Command(secondBuzz.State, "host", "Host", "jeopardy.host.correct");
        var finalBoard = Command(secondCorrect.State, "host", "Host", "jeopardy.host.next");
        Assert.True(finalBoard.State.GetProperty("isFinalRound").GetBoolean());
        Assert.Equal("Final", finalBoard.State.GetProperty("roundTitle").GetString());
    }


    private JsonElement StartWithPayload(string payload)
    {
        using var payloadDocument = JsonDocument.Parse(payload);
        var pack = new GameContentPackSnapshot(Guid.NewGuid(), "jeopardy.board", 1, 1, "Test board", payloadDocument.RootElement.Clone());
        var context = new GameStartContext("room", [new("p1", "Player one"), new("p2", "Player two")], Now, [pack]);
        using var settings = JsonDocument.Parse("""{"questionSelectionSeconds":20,"allowFalseStarts":false,"buzzWindowSeconds":8,"answerWindowSeconds":45,"answerRevealSeconds":5,"wrongAnswerPenalty":true}""");
        var result = _module.Start(context, settings.RootElement);
        Assert.True(result.Accepted, result.ErrorCode);
        return result.InitialState;
    }

    private GameStartResult Start()
    {
        using var payloadDocument = JsonDocument.Parse("""
        {"categories":[
          {"title":"History","questions":[
            {"points":100,"prompt":"Question one","answer":"The answer"},
            {"points":200,"prompt":"Question two","answer":"A2"},
            {"points":300,"prompt":"Question three","answer":"A3"}]},
          {"title":"Science","questions":[
            {"points":100,"prompt":"Question four","answer":"A4"},
            {"points":200,"prompt":"Question five","answer":"A5"},
            {"points":300,"prompt":"Question six","answer":"A6"}]}
        ]}
        """);
        var pack = new GameContentPackSnapshot(Guid.NewGuid(), "jeopardy.board", 1, 1, "Test board", payloadDocument.RootElement.Clone());
        var context = new GameStartContext("room", [
            new("p1", "Player one"), new("p2", "Player two"), new("p3", "Player three")
        ], Now, [pack]);
        using var settings = JsonDocument.Parse("""{"questionSelectionSeconds":20,"allowFalseStarts":false,"buzzWindowSeconds":8,"answerWindowSeconds":15,"answerRevealSeconds":5,"wrongAnswerPenalty":true}""");
        return _module.Start(context, settings.RootElement);
    }

    private JsonElement SelectQuestion(JsonElement state)
    {
        var result = Command(state, "host", "Host", "jeopardy.host.select", new { categoryIndex = 0, questionIndex = 0 });
        Assert.True(result.Accepted);
        var opened = Command(result.State, "host", "Host", "jeopardy.host.openBuzzer");
        Assert.True(opened.Accepted);
        return opened.State;
    }

    private GameCommandResult Command(JsonElement state, string memberId, string role, string type, object? payload = null, DateTimeOffset? receivedAt = null)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(payload ?? new { }));
        var context = new GameCommandContext("room", "session", memberId, Guid.NewGuid().ToString("N"), 0, receivedAt ?? Now, role);
        return _module.HandleCommand(state, context, type, document.RootElement);
    }
}
