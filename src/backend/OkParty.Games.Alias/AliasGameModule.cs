using System.Text.Json;
using OkParty.Contracts.Games;

namespace OkParty.Games.Alias;

/// <summary>
/// Initial Alias rules module. The host owns room authorization, command deduplication,
/// timers, persistence, and realtime delivery.
/// </summary>
public sealed class AliasGameModule : IGameModule
{
    public string GameId => "alias";
    public int ContractVersion => 1;

    public GameStartResult Start(GameStartContext context, JsonElement settings)
    {
        if (context.Participants.Count < 2)
            return RejectStart("alias.requires_two_participants");

        var members = context.Participants.Select((p, i) =>
            new AliasMember(p.MemberId, p.DisplayName, i % 2)).ToArray();

        var state = JsonSerializer.SerializeToElement(new AliasState(
            "playing", 1, 0, members[0].MemberId,
            new Dictionary<string, int> { ["0"] = 0, ["1"] = 0 },
            members, 0, Array.Empty<string>(), null));

        return new GameStartResult(true, null, state, new[]
        {
            new GameEvent("alias.game_started", JsonSerializer.SerializeToElement(new { participantCount = members.Length }))
        });
    }

    public GameCommandResult HandleCommand(JsonElement state, GameCommandContext context, string commandType, JsonElement payload)
    {
        var current = state.Deserialize<AliasState>();
        if (current is null) return Reject(state, "alias.invalid_state");
        if (current.Phase != "playing") return Reject(state, "alias.game_not_playing");
        if (!current.Members.Any(x => x.MemberId == context.MemberId)) return Reject(state, "platform.not_a_participant");

        var correct = commandType switch
        {
            "alias.correct" => true,
            "alias.skip" => false,
            _ => (bool?)null
        };
        if (correct is null) return Reject(state, "platform.unknown_command");

        var scores = new Dictionary<string, int>(current.Scores);
        var teamKey = current.CurrentTeam.ToString();
        if (correct.Value) scores[teamKey] = scores.GetValueOrDefault(teamKey) + 1;

        var next = current with { Scores = scores, CurrentCardIndex = current.CurrentCardIndex + 1 };
        var nextState = JsonSerializer.SerializeToElement(next);
        var eventPayload = JsonSerializer.SerializeToElement(new { team = current.CurrentTeam, correct = correct.Value, score = scores[teamKey] });

        return new GameCommandResult(true, null, nextState, new[]
        {
            new GameEvent(correct.Value ? "alias.answer_correct" : "alias.card_skipped", eventPayload)
        });
    }

    public JsonElement ProjectState(JsonElement state, GameViewer viewer)
    {
        if (state.ValueKind != JsonValueKind.Object) return state;
        var safe = new Dictionary<string, JsonElement>();
        foreach (var property in state.EnumerateObject())
            if (!property.NameEquals("Cards")) safe[property.Name] = property.Value;
        return JsonSerializer.SerializeToElement(safe);
    }

    private static GameStartResult RejectStart(string code) =>
        new(false, code, JsonSerializer.SerializeToElement(new { }), Array.Empty<GameEvent>());

    private static GameCommandResult Reject(JsonElement state, string code) =>
        new(false, code, state, Array.Empty<GameEvent>());

    private sealed record AliasState(
        string Phase, int Round, int CurrentTeam, string CurrentTurnMemberId,
        Dictionary<string, int> Scores, AliasMember[] Members,
        int CurrentCardIndex, string[] Cards, DateTimeOffset? TurnEndsAt);

    private sealed record AliasMember(string MemberId, string DisplayName, int Team);
}
