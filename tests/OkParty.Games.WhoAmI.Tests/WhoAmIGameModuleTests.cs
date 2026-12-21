using System.Text.Json;
using OkParty.Api.Games;
using OkParty.Contracts.Games;
using Xunit;

namespace OkParty.Games.WhoAmI.Tests;

public sealed class WhoAmIGameModuleTests
{
    private readonly WhoAmIGameModule _module = new();

    private static JsonElement Settings(bool limitAttempts = true, int maxAttempts = 2) =>
        JsonDocument.Parse(JsonSerializer.Serialize(new { limitAttempts, maxAttempts, showHints = true })).RootElement.Clone();

    private static GameStartResult Start(JsonElement? settings = null, IReadOnlyList<GameContentPackSnapshot>? packs = null) =>
        new WhoAmIGameModule().Start(new GameStartContext("room-1",
        [
            new GameParticipant("p1", "Player One"),
            new GameParticipant("p2", "Player Two"),
            new GameParticipant("p3", "Player Three")
        ], DateTimeOffset.UtcNow, packs), settings ?? Settings());

    private GameCommandResult Submit(JsonElement state, string memberId, string word, int version)
    {
        using var payload = JsonDocument.Parse(JsonSerializer.Serialize(new { word }));
        return _module.HandleCommand(state,
            new GameCommandContext("room-1", "room-1", memberId, "submit-" + version, version, DateTimeOffset.UtcNow),
            "whoami.submit-word", payload.RootElement);
    }

    private static Dictionary<string, string> Identities(JsonElement state) =>
        state.GetProperty("players").EnumerateArray().ToDictionary(
            player => player.GetProperty("memberId").GetString()!,
            player => player.GetProperty("identity").GetString()!);

    [Fact]
    public void Start_EntersPreparationWithoutRequiringAContentPack()
    {
        var result = Start();

        Assert.True(result.Accepted);
        Assert.Equal("preparing", result.InitialState.GetProperty("phase").GetString());
        Assert.Equal(3, result.InitialState.GetProperty("players").GetArrayLength());
        Assert.All(result.InitialState.GetProperty("players").EnumerateArray(), player =>
            Assert.Null(player.GetProperty("identity").GetString()));
    }

    [Fact]
    public void SubmittedWords_AreHiddenUntilEveryoneIsReady_ThenAssignedToDifferentPlayers()
    {
        var start = Start();
        var p1ViewBefore = _module.ProjectState(start.InitialState, new GameViewer("p1", "Player"));
        Assert.False(p1ViewBefore.GetProperty("players")[0].TryGetProperty("submittedWord", out _)
            && p1ViewBefore.GetProperty("players")[0].GetProperty("submittedWord").ValueKind != JsonValueKind.Null);

        var first = Submit(start.InitialState, "p1", "Cat", 1);
        var second = Submit(first.State, "p2", "Dog", 2);
        Assert.Equal("preparing", second.State.GetProperty("phase").GetString());

        var p1View = _module.ProjectState(second.State, new GameViewer("p1", "Player"));
        Assert.Equal(2, p1View.GetProperty("players").EnumerateArray().Count(p => p.GetProperty("hasSubmitted").GetBoolean()));
        Assert.All(p1View.GetProperty("players").EnumerateArray(), player =>
            Assert.True(player.GetProperty("submittedWord").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined));

        var finished = Submit(second.State, "p3", "Fox", 3);
        Assert.True(finished.Accepted);
        Assert.Equal("playing", finished.State.GetProperty("phase").GetString());
        var identities = Identities(finished.State);
        Assert.Equal(3, identities.Count);
        Assert.DoesNotContain(identities, pair => pair.Key == "p1" && pair.Value == "Cat");
        Assert.DoesNotContain(identities, pair => pair.Key == "p2" && pair.Value == "Dog");
        Assert.DoesNotContain(identities, pair => pair.Key == "p3" && pair.Value == "Fox");
        Assert.Equal(3, identities.Values.Distinct().Count());
    }

    [Fact]
    public void PlayerView_HidesOwnIdentityButShowsOtherPlayers()
    {
        var state = Start().InitialState;
        state = Submit(state, "p1", "Cat", 1).State;
        state = Submit(state, "p2", "Dog", 2).State;
        state = Submit(state, "p3", "Fox", 3).State;
        var identities = Identities(state);

        var p1View = _module.ProjectState(state, new GameViewer("p1", "Player"));
        var players = p1View.GetProperty("players").EnumerateArray()
            .ToDictionary(player => player.GetProperty("memberId").GetString()!, player => player.GetProperty("identity"));

        Assert.Equal(JsonValueKind.Null, players["p1"].ValueKind);
        Assert.Equal(identities["p2"], players["p2"].GetString());
        Assert.Equal(identities["p3"], players["p3"].GetString());
    }

    [Fact]
    public void PackButton_SubmitsARandomPackWordThroughTheSamePreparationFlow()
    {
        var packPayload = JsonDocument.Parse("""{"identities":["Cat","Dog","Fox"]}""").RootElement.Clone();
        var pack = new GameContentPackSnapshot(Guid.NewGuid(), "whoami.identities", 1, 1, "Animals", packPayload);
        var start = Start(packs: [pack]);

        Assert.True(start.InitialState.GetProperty("hasPackWords").GetBoolean());
        using var fromPack = JsonDocument.Parse("""{"fromPack":true}""");
        var submitted = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "pack-1", 1, DateTimeOffset.UtcNow),
            "whoami.submit-word", fromPack.RootElement);

        Assert.True(submitted.Accepted);
        Assert.Equal("preparing", submitted.State.GetProperty("phase").GetString());
        Assert.True(submitted.State.GetProperty("players")[0].GetProperty("hasSubmitted").GetBoolean());
    }

    [Fact]
    public void WrongGuessOnFinalAttempt_EliminatesPlayerAndCompletesWhenEveryoneIsResolved()
    {
        var state = Start().InitialState;
        state = Submit(state, "p1", "Cat", 1).State;
        state = Submit(state, "p2", "Dog", 2).State;
        state = Submit(state, "p3", "Fox", 3).State;
        var identities = Identities(state);
        var now = DateTimeOffset.UtcNow;

        using var wrong = JsonDocument.Parse("""{"guess":"Definitely not it"}""");
        var first = _module.HandleCommand(state,
            new GameCommandContext("room-1", "room-1", "p1", "guess-1", 4, now),
            "whoami.guess", wrong.RootElement);
        var second = _module.HandleCommand(first.State,
            new GameCommandContext("room-1", "room-1", "p1", "guess-2", 5, now.AddSeconds(1)),
            "whoami.guess", wrong.RootElement);

        Assert.True(second.Accepted);
        var eliminated = second.State.GetProperty("players").EnumerateArray()
            .Single(player => player.GetProperty("memberId").GetString() == "p1");
        Assert.True(eliminated.GetProperty("lost").GetBoolean());

        using var correct = JsonDocument.Parse(JsonSerializer.Serialize(new { guess = identities["p2"] }));
        var p2 = _module.HandleCommand(second.State,
            new GameCommandContext("room-1", "room-1", "p2", "guess-3", 6, now.AddSeconds(2)),
            "whoami.guess", correct.RootElement);
        using var correctP3 = JsonDocument.Parse(JsonSerializer.Serialize(new { guess = identities["p3"] }));
        var finished = _module.HandleCommand(p2.State,
            new GameCommandContext("room-1", "room-1", "p3", "guess-4", 7, now.AddSeconds(3)),
            "whoami.guess", correctP3.RootElement);

        Assert.True(finished.Accepted);
        Assert.Equal("completed", finished.State.GetProperty("phase").GetString());
        var p1View = _module.ProjectState(finished.State, new GameViewer("p1", "Player"));
        Assert.Equal(identities["p1"], p1View.GetProperty("players").EnumerateArray()
            .Single(player => player.GetProperty("memberId").GetString() == "p1")
            .GetProperty("identity").GetString());
    }

    [Fact]
    public void WithoutAttemptLimit_WrongGuessesDoNotEliminatePlayer()
    {
        var state = Start(Settings(limitAttempts: false)).InitialState;
        state = Submit(state, "p1", "Cat", 1).State;
        state = Submit(state, "p2", "Dog", 2).State;
        state = Submit(state, "p3", "Fox", 3).State;
        using var wrong = JsonDocument.Parse("""{"guess":"Wrong"}""");

        var first = _module.HandleCommand(state,
            new GameCommandContext("room-1", "room-1", "p1", "guess-1", 4, DateTimeOffset.UtcNow),
            "whoami.guess", wrong.RootElement);
        var second = _module.HandleCommand(first.State,
            new GameCommandContext("room-1", "room-1", "p1", "guess-2", 5, DateTimeOffset.UtcNow.AddSeconds(1)),
            "whoami.guess", wrong.RootElement);

        Assert.True(second.Accepted);
        var player = second.State.GetProperty("players").EnumerateArray()
            .Single(value => value.GetProperty("memberId").GetString() == "p1");
        Assert.False(player.GetProperty("lost").GetBoolean());
        Assert.Equal(2, player.GetProperty("attempts").GetInt32());
    }
}
