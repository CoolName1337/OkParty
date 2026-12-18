using System.Text.Json;
using System.Text.Json.Nodes;
using OkParty.Contracts.Games;

namespace OkParty.Games.Alias;

/// <summary>
/// Initial Alias rules module. The host owns room authorization, command deduplication,
/// timers, persistence, and realtime delivery.
/// </summary>
public sealed class AliasGameModule : IGameModule, IGameDefinition, IGamePresetProvider
{
    private static readonly JsonElement DefaultSettings = JsonDocument.Parse("""
        { "roundDurationSeconds": 60, "targetScore": 30, "teamMode": "balanced" }
        """).RootElement.Clone();
    private static readonly JsonElement SettingsSchema = JsonDocument.Parse("""
        {
          "type": "object",
          "additionalProperties": false,
          "properties": {
            "roundDurationSeconds": { "type": "integer", "minimum": 30, "maximum": 180 },
            "targetScore": { "type": "integer", "minimum": 5, "maximum": 200 },
            "teamMode": { "type": "string", "enum": ["balanced", "manual"] }
          }
        }
        """).RootElement.Clone();

    public string GameId => "alias";
    string IGamePresetProvider.GameId => GameId;
    public int ContractVersion => 1;

    public GameDefinitionDescriptor Definition { get; } = new(
        "alias", 1, "Alias", "Explain words to your teammates without saying the target word.",
        2, 24,
        GameCapability.Teams | GameCapability.HostMayPlay | GameCapability.CustomSettings | GameCapability.Spectators,
        Array.Empty<GameRoleDefinition>());

    public IReadOnlyList<GamePresetDefinition> GetPresets() =>
    [
        new("quick", "Quick game", "A short session for a small group.", 2, 8, true, false,
            DefaultSettings, SettingsSchema),
        new("classic", "Classic", "The standard team-based Alias session.", 4, 16, true, false,
            DefaultSettings, SettingsSchema),
        new("party", "Big party", "A larger group with room for spectators.", 6, 24, true, true,
            DefaultSettings, SettingsSchema)
    ];

    public GameSetupValidation ValidateSetup(GameSetupRequest request, GamePresetDefinition preset)
    {
        if (request.PlayerCount < preset.MinimumPlayers || request.PlayerCount > preset.MaximumPlayers)
            return GameSetupValidation.Reject("game.player_count_out_of_preset_range");
        if (request.AllowSpectators && !preset.AllowSpectators)
            return GameSetupValidation.Reject("game.spectators_not_supported_by_preset");
        if (request.HostParticipatesAsPlayer && !Definition.Capabilities.HasFlag(GameCapability.HostMayPlay))
            return GameSetupValidation.Reject("game.host_participation_not_supported");

        var overrides = request.Settings.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? JsonDocument.Parse("{}").RootElement.Clone()
            : request.Settings.Clone();
        if (overrides.ValueKind != JsonValueKind.Object)
            return GameSetupValidation.Reject("game.settings_must_be_object");

        var allowed = new HashSet<string>(StringComparer.Ordinal)
            { "roundDurationSeconds", "targetScore", "teamMode" };
        foreach (var property in overrides.EnumerateObject())
            if (!allowed.Contains(property.Name))
                return GameSetupValidation.Reject("game.settings_unknown_property");

        var merged = JsonNode.Parse(preset.DefaultSettings.GetRawText())!.AsObject();
        foreach (var property in overrides.EnumerateObject())
            merged[property.Name] = JsonNode.Parse(property.Value.GetRawText());
        var settings = JsonSerializer.SerializeToElement(merged);

        if (!IsIntegerInRange(settings, "roundDurationSeconds", 30, 180) ||
            !IsIntegerInRange(settings, "targetScore", 5, 200) ||
            !settings.TryGetProperty("teamMode", out var mode) ||
            mode.ValueKind != JsonValueKind.String ||
            mode.GetString() is not ("balanced" or "manual"))
            return GameSetupValidation.Reject("game.settings_out_of_range");

        return GameSetupValidation.Accept(preset, settings);
    }

    public GameStartResult Start(GameStartContext context, JsonElement settings)
    {
        if (context.Participants.Count < 2) return RejectStart("alias.requires_two_participants");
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
        var correct = commandType switch { "alias.correct" => true, "alias.skip" => false, _ => (bool?)null };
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

    private static bool IsIntegerInRange(JsonElement element, string name, int minimum, int maximum) =>
        element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var parsed) &&
        parsed >= minimum && parsed <= maximum;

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
