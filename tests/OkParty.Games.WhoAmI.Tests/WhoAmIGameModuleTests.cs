using System.Text.Json;
using OkParty.Api.Games;
using OkParty.Contracts.Games;
using Xunit;

namespace OkParty.Games.WhoAmI.Tests;

public sealed class WhoAmIGameModuleTests
{
    private readonly WhoAmIGameModule _module = new();

    private static JsonElement CustomSettings(bool limitAttempts = true, int maxAttempts = 2) =>
        JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            usePack = false,
            customIdentities = new[] { "Cat", "Dog" },
            limitAttempts,
            maxAttempts
        })).RootElement.Clone();

    private static GameStartResult Start(JsonElement settings) =>
        new WhoAmIGameModule().Start(new GameStartContext("room-1",
        [
            new GameParticipant("p1", "Player One"),
            new GameParticipant("p2", "Player Two")
        ], DateTimeOffset.UtcNow), settings);

    [Fact]
    public void Start_AllowsCustomWordsWithoutAContentPack()
    {
        var result = Start(CustomSettings());

        Assert.True(result.Accepted);
        Assert.Equal("playing", result.InitialState.GetProperty("phase").GetString());
        Assert.Equal(2, result.InitialState.GetProperty("players").GetArrayLength());
        Assert.All(result.InitialState.GetProperty("players").EnumerateArray(),
            player => Assert.False(string.IsNullOrWhiteSpace(player.GetProperty("identity").GetString())));
    }

    [Fact]
    public void WrongGuessOnFinalAttempt_EliminatesPlayerAndCompletesWhenEveryoneIsResolved()
    {
        var start = Start(CustomSettings());
        Assert.True(start.Accepted);
        var identities = start.InitialState.GetProperty("players").EnumerateArray()
            .ToDictionary(player => player.GetProperty("memberId").GetString()!,
                player => player.GetProperty("identity").GetString()!);
        var state = start.InitialState;
        var now = DateTimeOffset.UtcNow;

        using var wrong = JsonDocument.Parse("""{"guess":"Definitely not it"}""");
        var first = _module.HandleCommand(state,
            new GameCommandContext("room-1", "room-1", "p1", "guess-1", 1, now),
            "whoami.guess", wrong.RootElement);
        Assert.True(first.Accepted);

        var second = _module.HandleCommand(first.State,
            new GameCommandContext("room-1", "room-1", "p1", "guess-2", 2, now.AddSeconds(1)),
            "whoami.guess", wrong.RootElement);
        Assert.True(second.Accepted);
        var eliminated = second.State.GetProperty("players").EnumerateArray()
            .Single(player => player.GetProperty("memberId").GetString() == "p1");
        Assert.True(eliminated.GetProperty("lost").GetBoolean());
        Assert.Equal("playing", second.State.GetProperty("phase").GetString());

        using var correct = JsonDocument.Parse(JsonSerializer.Serialize(new { guess = identities["p2"] }));
        var finished = _module.HandleCommand(second.State,
            new GameCommandContext("room-1", "room-1", "p2", "guess-3", 3, now.AddSeconds(2)),
            "whoami.guess", correct.RootElement);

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
        var start = Start(CustomSettings(limitAttempts: false));
        using var wrong = JsonDocument.Parse("""{"guess":"Wrong"}""");

        var first = _module.HandleCommand(start.InitialState,
            new GameCommandContext("room-1", "room-1", "p1", "guess-1", 1, DateTimeOffset.UtcNow),
            "whoami.guess", wrong.RootElement);
        var second = _module.HandleCommand(first.State,
            new GameCommandContext("room-1", "room-1", "p1", "guess-2", 2, DateTimeOffset.UtcNow.AddSeconds(1)),
            "whoami.guess", wrong.RootElement);

        Assert.True(second.Accepted);
        var player = second.State.GetProperty("players").EnumerateArray()
            .Single(value => value.GetProperty("memberId").GetString() == "p1");
        Assert.False(player.GetProperty("lost").GetBoolean());
        Assert.Equal(2, player.GetProperty("attempts").GetInt32());
    }
}