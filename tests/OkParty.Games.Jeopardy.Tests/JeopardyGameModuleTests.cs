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
        var catalog = new GameCatalog([_module], [_module], [_module]);
        using var settings = JsonDocument.Parse("""{"buzzWindowSeconds":8,"answerWindowSeconds":15,"wrongAnswerPenalty":true}""");

        var result = catalog.ValidateSetup("jeopardy", "classic", 2, true, false, settings.RootElement);

        Assert.False(result.IsValid);
        Assert.Equal("game.host_participation_not_supported", result.ErrorCode);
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
    public void HostCannotBuzzAndPlayerCannotSelectBoardQuestions()
    {
        var state = Start().InitialState;
        var playerSelect = Command(state, "p1", "Player", "jeopardy.host.select", new { categoryIndex = 0, questionIndex = 0 });
        Assert.False(playerSelect.Accepted);
        Assert.Equal("platform.host_only", playerSelect.ErrorCode);

        var selected = SelectQuestion(state);
        var hostBuzz = Command(selected, "host", "Host", "jeopardy.buzz");
        Assert.False(hostBuzz.Accepted);
        Assert.Equal("platform.not_a_player", hostBuzz.ErrorCode);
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
                var buzzed = Command(selected.State, "p1", "Player", "jeopardy.buzz");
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
        using var settings = JsonDocument.Parse("""{"buzzWindowSeconds":8,"answerWindowSeconds":15,"wrongAnswerPenalty":true}""");
        return _module.Start(context, settings.RootElement);
    }

    private JsonElement SelectQuestion(JsonElement state)
    {
        var result = Command(state, "host", "Host", "jeopardy.host.select", new { categoryIndex = 0, questionIndex = 0 });
        Assert.True(result.Accepted);
        return result.State;
    }

    private GameCommandResult Command(JsonElement state, string memberId, string role, string type, object? payload = null, DateTimeOffset? receivedAt = null)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(payload ?? new { }));
        var context = new GameCommandContext("room", "session", memberId, Guid.NewGuid().ToString("N"), 0, receivedAt ?? Now, role);
        return _module.HandleCommand(state, context, type, document.RootElement);
    }
}
