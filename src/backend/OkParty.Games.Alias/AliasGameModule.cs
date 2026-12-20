using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OkParty.Contracts.Games;

namespace OkParty.Games.Alias;

public sealed class AliasGameModule : IGameModule, IGameDefinition, IGamePresetProvider
{
    private static readonly JsonSerializerOptions StateJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly JsonElement DefaultSettings = JsonDocument.Parse("""
        { "roundDurationSeconds": 60, "targetScore": 30, "teamCount": 2, "skipPenalty": false, "completeLastWordAfterTimeout": true }
        """).RootElement.Clone();
    private static readonly JsonElement SettingsSchema = JsonDocument.Parse("""
        {
          "type": "object", "additionalProperties": false,
          "properties": {
            "roundDurationSeconds": { "type": "integer", "minimum": 30, "maximum": 180 },
            "targetScore": { "type": "integer", "minimum": 5, "maximum": 200 },
            "teamCount": { "type": "integer", "minimum": 2, "maximum": 8 },
            "teamOneName": { "type": "string", "minLength": 2, "maxLength": 24 },
            "teamTwoName": { "type": "string", "minLength": 2, "maxLength": 24 },
            "teamThreeName": { "type": "string", "minLength": 2, "maxLength": 24 },
            "teamFourName": { "type": "string", "minLength": 2, "maxLength": 24 },
            "teamFiveName": { "type": "string", "minLength": 2, "maxLength": 24 },
            "teamSixName": { "type": "string", "minLength": 2, "maxLength": 24 },
            "teamSevenName": { "type": "string", "minLength": 2, "maxLength": 24 },
            "teamEightName": { "type": "string", "minLength": 2, "maxLength": 24 },
            "skipPenalty": { "type": "boolean" },
            "completeLastWordAfterTimeout": { "type": "boolean" }
          }
        }
        """).RootElement.Clone();
    private static readonly string[] BuiltInWords =
    [
        "Космос", "Банан", "Самолёт", "Шахматы", "Пингвин", "Мороженое", "Вулкан", "Телефон",
        "Пират", "Радуга", "Библиотека", "Робот", "Кенгуру", "Пианино", "Палатка", "Светофор",
        "Подводная лодка", "Фотография", "Велосипед", "Арбуз", "Дракон", "Чемодан", "Маяк",
        "Карусель", "Снеговик", "Кофемашина", "Молния", "Остров", "Театр", "Компас"
    ];

    public string GameId => "alias";
    string IGamePresetProvider.GameId => GameId;
    public int ContractVersion => 1;
    public GameDefinitionDescriptor Definition { get; } = new(
        "alias", 1, "Alias", "Explain words to your teammates without saying the target word.",
        2, 24, GameCapability.Teams | GameCapability.HostMayPlay | GameCapability.CustomSettings | GameCapability.ContentPacks,
        Array.Empty<GameRoleDefinition>(),
        new[] { "alias.words" });

    public IReadOnlyList<GamePresetDefinition> GetPresets() =>
    [
        new("quick", "Alias", "Командная игра с ходами по таймеру.", 2, 24, true, false, DefaultSettings, SettingsSchema),
        new("classic", "Alias", "Командная игра с ходами по таймеру.", 2, 24, true, false, DefaultSettings, SettingsSchema),
        new("party", "Alias", "Командная игра с ходами по таймеру.", 2, 24, true, false, DefaultSettings, SettingsSchema)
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
            ? JsonDocument.Parse("{}").RootElement.Clone() : request.Settings.Clone();
        if (overrides.ValueKind != JsonValueKind.Object) return GameSetupValidation.Reject("game.settings_must_be_object");
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "roundDurationSeconds", "targetScore", "teamMode", "teamCount", "teamOneName", "teamTwoName", "teamThreeName", "teamFourName", "teamFiveName", "teamSixName", "teamSevenName", "teamEightName", "skipPenalty", "completeLastWordAfterTimeout", "repeatLastWordUntilTurnEnds" };
        foreach (var property in overrides.EnumerateObject())
            if (!allowed.Contains(property.Name)) return GameSetupValidation.Reject("game.settings_unknown_property");
        var merged = JsonNode.Parse(preset.DefaultSettings.GetRawText())!.AsObject();
        foreach (var property in overrides.EnumerateObject())
            if (!string.Equals(property.Name, "teamMode", StringComparison.Ordinal) && !string.Equals(property.Name, "repeatLastWordUntilTurnEnds", StringComparison.Ordinal))
                merged[property.Name] = JsonNode.Parse(property.Value.GetRawText());
        var settings = JsonSerializer.SerializeToElement(merged);
        if (!IsIntegerInRange(settings, "roundDurationSeconds", 30, 180) ||
            !IsIntegerInRange(settings, "targetScore", 5, 200) ||
            !IsIntegerInRange(settings, "teamCount", 2, 8) ||
            !IsTeamNameValid(settings, "teamOneName") || !IsTeamNameValid(settings, "teamTwoName") ||
            !IsTeamNameValid(settings, "teamThreeName") || !IsTeamNameValid(settings, "teamFourName") ||
            !IsTeamNameValid(settings, "teamFiveName") || !IsTeamNameValid(settings, "teamSixName") ||
            !IsTeamNameValid(settings, "teamSevenName") || !IsTeamNameValid(settings, "teamEightName") || !IsBoolean(settings, "skipPenalty") || !IsBoolean(settings, "completeLastWordAfterTimeout"))
            return GameSetupValidation.Reject("game.settings_out_of_range");
        return GameSetupValidation.Accept(preset, settings);
    }

    public GameStartResult Start(GameStartContext context, JsonElement settings)
    {
        if (context.Participants.Count < 2) return RejectStart("alias.requires_two_participants");
        var teamCount = settings.TryGetProperty("teamCount", out var countValue) && countValue.TryGetInt32(out var configuredCount) ? configuredCount : 2;
        var members = context.Participants.Select(p => new AliasMember(
            p.MemberId, p.DisplayName,
            int.TryParse(p.TeamId, out var assignedTeam) && assignedTeam >= 0 && assignedTeam < teamCount ? assignedTeam : -1)).ToArray();
        if (members.Any(member => member.Team < 0)) return RejectStart("alias.all_players_must_choose_team");
        if (Enumerable.Range(0, teamCount).Any(team => members.All(x => x.Team != team)))
            return RejectStart(teamCount == 2 ? "alias.both_teams_required" : "alias.all_teams_required");
        var teamNames = Enumerable.Range(0, teamCount).Select(team => ReadTeamName(settings, team switch { 0 => "teamOneName", 1 => "teamTwoName", 2 => "teamThreeName", 3 => "teamFourName", 4 => "teamFiveName", 5 => "teamSixName", 6 => "teamSevenName", _ => "teamEightName" }, $"Команда {team + 1}")).ToArray();
        var targetScore = settings.TryGetProperty("targetScore", out var target) && target.TryGetInt32(out var parsed) ? parsed : 30;
        var duration = settings.TryGetProperty("roundDurationSeconds", out var seconds) && seconds.TryGetInt32(out var durationValue) ? durationValue : 60;
        var packs = context.ContentPacks?.ToArray() ?? Array.Empty<GameContentPackSnapshot>();
        if (packs.Any(pack => !string.Equals(pack.ContentTypeId, "alias.words", StringComparison.OrdinalIgnoreCase)))
            return RejectStart("alias.content_type_not_supported");
        var cards = packs.Length == 0
            ? BuiltInWords.Select(word => new AliasCard(word)).ToArray()
            : packs.SelectMany(ReadAliasCards)
                .GroupBy(card => card.Text, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First()).ToArray();
        if (cards.Length == 0) return RejectStart("alias.deck_empty");
        cards = AliasTurnRules.ShuffleDeck(cards);
        var state = JsonSerializer.SerializeToElement(new AliasState(
            "playing", 1, 0, members.First(x => x.Team == 0).MemberId,
            Enumerable.Range(0, teamNames.Length).ToDictionary(index => index.ToString(), _ => 0),
            Enumerable.Range(0, teamNames.Length).ToDictionary(index => index.ToString(), _ => 0), members,
            0, cards, packs, context.StartedAt.AddSeconds(duration), targetScore, duration, teamNames, 0, 0, null, (settings.TryGetProperty("skipPenalty", out var skipPenalty) && skipPenalty.ValueKind == JsonValueKind.True), Array.Empty<AliasTurnWord>(), 0,
            !settings.TryGetProperty("completeLastWordAfterTimeout", out var completeLastWord) || completeLastWord.ValueKind == JsonValueKind.True), StateJsonOptions);
        return new GameStartResult(true, null, state, new[]
        {
            new GameEvent("alias.game_started", JsonSerializer.SerializeToElement(new
            {
                participantCount = members.Length, targetScore, cardCount = cards.Length,
                selectedPacks = packs.Select(x => new { x.ContentId, x.Version, x.Title })
            }))
        });
    }

    public GameCommandResult HandleCommand(JsonElement state, GameCommandContext context, string commandType, JsonElement payload)
    {
        var current = state.Deserialize<AliasState>(StateJsonOptions);
        if (current is null) return Reject(state, "alias.invalid_state");
        if (current.Phase is not ("playing" or "paused" or "resolving" or "review" or "ready")) return Reject(state, "alias.game_not_playing");
        var isPauseCommand = commandType is "alias.host.pause" or "alias.host.resume";
        var isTimeout = commandType == "alias.timeout";
        var isHostCommand = commandType.StartsWith("alias.host.", StringComparison.Ordinal);
        if (isPauseCommand)
        {
            if (!string.Equals(context.Role, "Host", StringComparison.Ordinal))
                return Reject(state, "platform.host_only");
            if (commandType == "alias.host.pause")
            {
                if (current.Phase != "playing") return Reject(state, "alias.game_not_playing");
                if (current.TurnEndsAt is not null && context.ReceivedAt >= current.TurnEndsAt)
                    return Reject(state, "alias.turn_expired");
                var remaining = current.TurnEndsAt is null ? current.RoundDurationSeconds :
                    Math.Max(1, (int)Math.Ceiling((current.TurnEndsAt.Value - context.ReceivedAt).TotalSeconds));
                var paused = current with { Phase = "paused", PausedRemainingSeconds = remaining, TurnEndsAt = null };
                return new GameCommandResult(true, null, JsonSerializer.SerializeToElement(paused, StateJsonOptions),
                    new[] { new GameEvent("alias.game_paused", JsonSerializer.SerializeToElement(new { remainingSeconds = remaining })) });
            }
            if (current.Phase != "paused") return Reject(state, "alias.game_not_paused");
            var resumed = current with
            {
                Phase = "playing",
                TurnEndsAt = context.ReceivedAt.AddSeconds(Math.Max(1, current.PausedRemainingSeconds ?? current.RoundDurationSeconds)),
                PausedRemainingSeconds = null
            };
            return new GameCommandResult(true, null, JsonSerializer.SerializeToElement(resumed, StateJsonOptions),
                new[] { new GameEvent("alias.game_resumed", JsonSerializer.SerializeToElement(new { })) });
        }
        if (current.Phase == "paused") return Reject(state, "alias.game_paused");
        if (commandType == "alias.start_turn")
        {
            if (current.Phase != "ready") return Reject(state, "alias.turn_not_ready");
            var starter = current.Members.SingleOrDefault(x => x.MemberId == context.MemberId);
            if (starter is null || starter.Team != current.CurrentTeam || starter.MemberId != current.CurrentTurnMemberId) return Reject(state, "alias.not_your_turn");
            var started = current with { Phase = "playing", TurnEndsAt = context.ReceivedAt.AddSeconds(current.RoundDurationSeconds), CurrentTurnCorrect = 0, CurrentTurnSkipped = 0, TurnWords = Array.Empty<AliasTurnWord>(), TurnStartingScore = current.Scores.GetValueOrDefault(current.CurrentTeam.ToString()) };
            return new GameCommandResult(true, null, JsonSerializer.SerializeToElement(started, StateJsonOptions), new[] { new GameEvent("alias.turn_started", JsonSerializer.SerializeToElement(new { team = started.CurrentTeam, round = started.Round })) });
        }
        if (commandType == "alias.host.finish-review")
        {
            if (!string.Equals(context.Role, "Host", StringComparison.Ordinal)) return Reject(state, "platform.host_only");
            if (current.Phase != "review") return Reject(state, "alias.review_not_active");
            // A finite pack is a source of cards, not a match-length limit.
            // Recycle it only after every card has been seen once; the match itself
            // ends exclusively after a timed turn has been reviewed and the target is met.
            if (current.CurrentCardIndex >= current.Cards.Length)
                current = current with { Cards = AliasTurnRules.ShuffleDeck(current.Cards), CurrentCardIndex = 0 };
            return AdvanceTurn(current, context.ReceivedAt);
        }
        if (commandType == "alias.host.review-word")
        {
            if (!string.Equals(context.Role, "Host", StringComparison.Ordinal)) return Reject(state, "platform.host_only");
            if (current.Phase != "review") return Reject(state, "alias.review_not_active");
            if (!payload.TryGetProperty("wordIndex", out var indexValue) || !indexValue.TryGetInt32(out var wordIndex) || wordIndex < 0 || wordIndex >= (current.TurnWords?.Length ?? 0) || !payload.TryGetProperty("correct", out var correctValue) || correctValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return Reject(state, "alias.invalid_review_result");
            var reviewWords = current.TurnWords!.ToArray();
            var previousWord = reviewWords[wordIndex];
            var reviewCorrect = correctValue.GetBoolean();
            if (previousWord.Correct != reviewCorrect)
            {
                var reviewScores = new Dictionary<string, int>(current.Scores);
                var reviewKey = current.CurrentTeam.ToString();
                var newDelta = reviewCorrect ? 1 : current.SkipPenalty ? -1 : 0;
                reviewWords[wordIndex] = previousWord with { Correct = reviewCorrect, ScoreDelta = newDelta };
                reviewScores[reviewKey] = AliasTurnRules.CalculateScore(current.TurnStartingScore, reviewWords.Select(word => word.ScoreDelta));
                current = current with
                {
                    Scores = reviewScores,
                    TurnWords = reviewWords,
                    CurrentTurnCorrect = reviewWords.Count(word => word.Correct),
                    CurrentTurnSkipped = reviewWords.Count(word => !word.Correct)
                };
            }
            return new GameCommandResult(true, null, JsonSerializer.SerializeToElement(current, StateJsonOptions), new[] { new GameEvent("alias.review_updated", JsonSerializer.SerializeToElement(new { wordIndex, correct = reviewCorrect })) });
        }

        if (current.Phase == "review" || current.Phase == "ready") return Reject(state, "alias.turn_not_active");
        if (isTimeout)
        {
            if (context.MemberId != "__system__") return Reject(state, "platform.system_command_only");
            if (current.TurnEndsAt is null || context.ReceivedAt < current.TurnEndsAt)
                return Reject(state, "alias.turn_not_expired");
            if (!current.CompleteLastWordAfterTimeout)
            {
                var review = current with { Phase = "review", TurnEndsAt = null };
                return new GameCommandResult(true, null, JsonSerializer.SerializeToElement(review, StateJsonOptions),
                    new[] { new GameEvent("alias.turn_time_expired", JsonSerializer.SerializeToElement(new { team = current.CurrentTeam })) });
            }
            var resolving = current with { Phase = "resolving", TurnEndsAt = null };
            return new GameCommandResult(true, null, JsonSerializer.SerializeToElement(resolving, StateJsonOptions), new[] { new GameEvent("alias.last_word_pending", JsonSerializer.SerializeToElement(new { team = current.CurrentTeam, word = current.Cards.ElementAtOrDefault(current.CurrentCardIndex)?.Text })) });
        }
        else
        {
            if (current.TurnEndsAt is not null && context.ReceivedAt >= current.TurnEndsAt && current.Phase == "playing")
                return Reject(state, "alias.turn_expired");
            if (isHostCommand)
            {
                if (!string.Equals(context.Role, "Host", StringComparison.Ordinal))
                    return Reject(state, "platform.host_only");
            }
            else
            {
                var actor = current.Members.SingleOrDefault(x => x.MemberId == context.MemberId);
                if (actor is null) return Reject(state, "platform.not_a_participant");
                if (actor.Team != current.CurrentTeam || actor.MemberId != current.CurrentTurnMemberId)
                    return Reject(state, "alias.not_your_turn");
            }
        }

        var correct = commandType switch
        {
            "alias.correct" or "alias.host.correct" => true,
            "alias.skip" or "alias.host.skip" => false,
            _ => (bool?)null
        };
        if (correct is null) return Reject(state, "platform.unknown_command");

        var card = current.Cards.ElementAtOrDefault(current.CurrentCardIndex);
        if (card is null) return Reject(state, "alias.deck_empty");
        var words = (current.TurnWords ?? Array.Empty<AliasTurnWord>()).Append(new AliasTurnWord(card.Text, correct.Value, correct.Value ? 1 : current.SkipPenalty ? -1 : 0)).ToArray();
        var scores = new Dictionary<string, int>(current.Scores);
        var teamKey = current.CurrentTeam.ToString();
        scores[teamKey] = AliasTurnRules.CalculateScore(current.TurnStartingScore, words.Select(word => word.ScoreDelta));
        var nextCardIndex = current.CurrentCardIndex + 1;
        var deckExhausted = nextCardIndex >= current.Cards.Length;
        // Exhausting a pack must never end a match below the target score.
        // Recycle the shuffled deck and keep the active timed turn running.
        var nextCards = deckExhausted ? AliasTurnRules.ShuffleDeck(current.Cards) : current.Cards;
        var nextIndex = deckExhausted ? 0 : nextCardIndex;
        var shouldReview = current.Phase == "resolving";
        var next = current with
        {
            Scores = scores,
            Cards = nextCards,
            CurrentCardIndex = nextIndex,
            CurrentTurnCorrect = current.CurrentTurnCorrect + (correct.Value ? 1 : 0),
            CurrentTurnSkipped = current.CurrentTurnSkipped + (correct.Value ? 0 : 1),
            TurnWords = words,
            Phase = shouldReview ? "review" : "playing",
            TurnEndsAt = shouldReview ? null : current.TurnEndsAt
        };
        var nextState = JsonSerializer.SerializeToElement(next, StateJsonOptions);
        var eventPayload = JsonSerializer.SerializeToElement(new
        {
            team = current.CurrentTeam, correct = correct.Value, score = scores[teamKey],
            guessed = next.CurrentTurnCorrect, skipped = next.CurrentTurnSkipped,
            words = next.TurnWords, phase = next.Phase, cardsRemaining = Math.Max(0, next.Cards.Length - next.CurrentCardIndex)
        });
        return new GameCommandResult(true, null, nextState, new[]
        {
            new GameEvent(correct.Value ? "alias.answer_correct" : "alias.card_skipped", eventPayload)
        });
    }

    private static GameCommandResult AdvanceTurn(AliasState current, DateTimeOffset now)
    {
        var currentKey = current.CurrentTeam.ToString();
        var turnCounts = new Dictionary<string, int>(current.TeamTurnCounts);
        turnCounts[currentKey] = turnCounts.GetValueOrDefault(currentKey) + 1;
        var nextTeam = (current.CurrentTeam + 1) % current.TeamNames.Length;
        var nextMembers = current.Members.Where(x => x.Team == nextTeam).ToArray();
        var nextMember = nextMembers[turnCounts.GetValueOrDefault(nextTeam.ToString()) % nextMembers.Length].MemberId;
        var completed = AliasTurnRules.HasReachedTargetScore(current.Scores.GetValueOrDefault(currentKey), current.TargetScore);
        var next = current with
        {
            Phase = completed ? "completed" : "ready",
            Round = current.Round + (nextTeam == 0 ? 1 : 0),
            CurrentTeam = nextTeam,
            CurrentTurnMemberId = nextMember,
            TeamTurnCounts = turnCounts,
            TurnEndsAt = null,
            CurrentTurnCorrect = 0,
            CurrentTurnSkipped = 0,
            TurnWords = Array.Empty<AliasTurnWord>(),
            TurnStartingScore = current.Scores.GetValueOrDefault(nextTeam.ToString()),
            PausedRemainingSeconds = null
        };
        var payload = JsonSerializer.SerializeToElement(new
        {
            team = current.CurrentTeam, score = current.Scores.GetValueOrDefault(currentKey),
            guessed = current.CurrentTurnCorrect, skipped = current.CurrentTurnSkipped,
            nextTeam, phase = next.Phase
        });
        return new GameCommandResult(true, null, JsonSerializer.SerializeToElement(next, StateJsonOptions),
            new[] { new GameEvent("alias.turn_completed", payload) });
    }

    public JsonElement ProjectState(JsonElement state, GameViewer viewer)
    {
        var current = state.Deserialize<AliasState>(StateJsonOptions);
        if (current is null) return state.Clone();
        var projected = JsonNode.Parse(state.GetRawText())!.AsObject();
        projected.Remove("cards");
        projected.Remove("contentPacks");
        if (viewer.MemberId == current.CurrentTurnMemberId && current.Phase is "playing" or "resolving" && current.CurrentCardIndex >= 0 && current.CurrentCardIndex < current.Cards.Length)
            projected["currentWord"] = current.Cards[current.CurrentCardIndex].Text;
        else
        {
            projected.Remove("currentWord");
            projected.Remove("forbiddenWords");
        }
        return JsonSerializer.SerializeToElement(projected, StateJsonOptions);
    }

    public GameScheduledAction? GetNextScheduledAction(JsonElement state)
    {
        var current = state.Deserialize<AliasState>(StateJsonOptions);
        if (current?.Phase != "playing" || current.TurnEndsAt is null) return null;
        return new GameScheduledAction(
            $"turn:{current.Round}:{current.CurrentCardIndex}",
            current.TurnEndsAt.Value,
            "alias.timeout",
            JsonSerializer.SerializeToElement(new { }));
    }

    private static bool IsIntegerInRange(JsonElement element, string name, int minimum, int maximum) =>
        !element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var parsed) && parsed >= minimum && parsed <= maximum;

    private static bool IsBoolean(JsonElement settings, string name) => settings.TryGetProperty(name, out var value) && (value.ValueKind is JsonValueKind.True or JsonValueKind.False);

    private static bool IsTeamNameValid(JsonElement settings, string name) =>
        !settings.TryGetProperty(name, out var value) ||
        value.ValueKind == JsonValueKind.String && value.GetString()?.Trim() is { Length: >= 2 and <= 24 };

    private static string ReadTeamName(JsonElement settings, string name, string fallback) =>
        settings.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!.Trim() : fallback;
    private static IEnumerable<AliasCard> ReadAliasCards(GameContentPackSnapshot pack)
    {
        if (pack.Payload is { ValueKind: JsonValueKind.Object } payload
            && payload.TryGetProperty("words", out var words)
            && words.ValueKind == JsonValueKind.Array)
        {
            foreach (var word in words.EnumerateArray())
            {
                if (!word.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
                    continue;
                var value = text.GetString()?.Trim();
                if (string.IsNullOrWhiteSpace(value)) continue;
                yield return new AliasCard(value);
            }
            yield break;
        }

        // Backward compatibility for room/session snapshots created before content payloads became generic.
        if (pack.Cards is not null)
        {
            foreach (var card in pack.Cards)
                yield return new AliasCard(card.Text);
        }
        else if (pack.Words is not null)
        {
            foreach (var word in pack.Words)
                yield return new AliasCard(word);
        }
    }

    private static GameStartResult RejectStart(string code) =>
        new(false, code, JsonSerializer.SerializeToElement(new { }), Array.Empty<GameEvent>());
    private static GameCommandResult Reject(JsonElement state, string code) =>
        new(false, code, state, Array.Empty<GameEvent>());

    private sealed record AliasState(
        string Phase, int Round, int CurrentTeam, string CurrentTurnMemberId,
        Dictionary<string, int> Scores, Dictionary<string, int> TeamTurnCounts, AliasMember[] Members,
        int CurrentCardIndex, AliasCard[] Cards, GameContentPackSnapshot[] ContentPacks,
        DateTimeOffset? TurnEndsAt, int TargetScore, int RoundDurationSeconds, string[] TeamNames,
        int CurrentTurnCorrect = 0, int CurrentTurnSkipped = 0, int? PausedRemainingSeconds = null,
        bool SkipPenalty = false, AliasTurnWord[]? TurnWords = null, int TurnStartingScore = 0, bool CompleteLastWordAfterTimeout = true);
    private sealed record AliasTurnWord(string Text, bool Correct, int ScoreDelta);
    private sealed record AliasMember(string MemberId, string DisplayName, int Team);
    private sealed record AliasCard(string Text);
}
