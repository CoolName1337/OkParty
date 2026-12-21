using System.Text.Json;
using System.Text.Json.Nodes;
using OkParty.Contracts.Games;

namespace OkParty.Api.Games;

/// <summary>
/// Server-authoritative Jeopardy-style game. The host controls the board and adjudicates
/// spoken answers; contestants use their phones as buzzers. Correct answers stay private
/// until the host reveals them.
/// </summary>
public sealed class JeopardyGameModule : IGameModule, IGameDefinition, IGamePresetProvider
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonElement Defaults = System.Text.Json.JsonDocument.Parse("""
    {"buzzWindowSeconds":8,"answerWindowSeconds":15,"wrongAnswerPenalty":true}
    """).RootElement.Clone();
    private static readonly JsonElement Schema = System.Text.Json.JsonDocument.Parse("""
    {"type":"object","additionalProperties":false,"properties":{
      "buzzWindowSeconds":{"type":"integer","minimum":3,"maximum":30},
      "answerWindowSeconds":{"type":"integer","minimum":5,"maximum":60},
      "wrongAnswerPenalty":{"type":"boolean"}
    }}
    """).RootElement.Clone();

    public string GameId => "jeopardy";
    string IGamePresetProvider.GameId => GameId;
    public int ContractVersion => 1;
    public GameDefinitionDescriptor Definition { get; } = new(
        "jeopardy", 1, "Своя игра",
        "Выбирайте темы и стоимость вопросов, жмите на кнопку первыми и отвечайте быстрее соперников.",
        2, 12, GameCapability.CustomSettings | GameCapability.ContentPacks,
        [new("host", "Ведущий"), new("contestant", "Игрок")], ["jeopardy.board"]);

    public IReadOnlyList<GamePresetDefinition> GetPresets() =>
    [
        new("classic", "Классическая", "Ведущий управляет табло и принимает ответы игроков.", 2, 12,
            false, false, Defaults, Schema)
    ];

    public GameSetupValidation ValidateSetup(GameSetupRequest request, GamePresetDefinition preset)
    {
        if (request.PlayerCount is < 2 or > 12) return GameSetupValidation.Reject("jeopardy.player_count_out_of_range");
        if (request.AllowSpectators) return GameSetupValidation.Reject("game.spectators_not_supported");
        var supplied = request.Settings.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone() : request.Settings.Clone();
        if (supplied.ValueKind != JsonValueKind.Object) return GameSetupValidation.Reject("game.settings_must_be_object");
        var allowed = new HashSet<string>(["buzzWindowSeconds","answerWindowSeconds","wrongAnswerPenalty"], StringComparer.Ordinal);
        foreach (var p in supplied.EnumerateObject())
            if (!allowed.Contains(p.Name)) return GameSetupValidation.Reject("game.settings_unknown_property");
        var merged = JsonNode.Parse(Defaults.GetRawText())!.AsObject();
        foreach (var p in supplied.EnumerateObject()) merged[p.Name] = JsonNode.Parse(p.Value.GetRawText());
        var normalized = JsonSerializer.SerializeToElement(merged);
        if (!Int(normalized, "buzzWindowSeconds", 3, 30) ||
            !Int(normalized, "answerWindowSeconds", 5, 60) ||
            !Bool(normalized, "wrongAnswerPenalty"))
            return GameSetupValidation.Reject("jeopardy.settings_invalid");
        return GameSetupValidation.Accept(preset, normalized);
    }

    public GameStartResult Start(GameStartContext context, JsonElement settings)
    {
        var contestants = context.Participants.Select(p => new Contestant(p.MemberId, p.DisplayName, 0)).ToArray();
        if (contestants.Length is < 2 or > 12) return StartReject("jeopardy.requires_two_to_twelve_players");
        var packs = context.ContentPacks?.Where(p => p.ContentTypeId == "jeopardy.board").ToArray() ?? [];
        if (packs.Length == 0) return StartReject("jeopardy.board_required");
        var categories = packs.SelectMany(ReadCategories).ToArray();
        if (categories.Length is < 2 or > 8 || categories.Any(c => c.Questions.Length is < 3 or > 6))
            return StartReject("jeopardy.board_invalid");
        var state = new State("board", categories, contestants, null, null, null, null,
            Array.Empty<string>(), null,
            IntValue(settings, "buzzWindowSeconds", 8), IntValue(settings, "answerWindowSeconds", 15),
            BoolValue(settings, "wrongAnswerPenalty", true), false);
        return new(true, null, JsonSerializer.SerializeToElement(state, Json),
            [new("jeopardy.started", JsonSerializer.SerializeToElement(new { categories = categories.Length, contestants = contestants.Length }))]);
    }

    public GameCommandResult HandleCommand(JsonElement state, GameCommandContext context, string commandType, JsonElement payload)
    {
        var current = state.Deserialize<State>(Json);
        if (current is null) return Reject(state, "jeopardy.invalid_state");
        if (current.Phase == "completed") return Reject(state, "jeopardy.completed");
        var host = context.Role == "Host";
        var playerIndex = Array.FindIndex(current.Contestants, p => p.MemberId == context.MemberId);

        if (commandType == "jeopardy.host.select")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (current.Phase != "board") return Reject(state, "jeopardy.question_in_progress");
            if (!TryInt(payload, "categoryIndex", out var category) || !TryInt(payload, "questionIndex", out var question) ||
                category < 0 || category >= current.Categories.Length || question < 0 || question >= current.Categories[category].Questions.Length)
                return Reject(state, "jeopardy.question_not_found");
            var selected = current.Categories[category].Questions[question];
            if (selected.Used) return Reject(state, "jeopardy.question_already_used");
            var categories = current.Categories.ToArray();
            var questions = categories[category].Questions.ToArray();
            questions[question] = questions[question] with { Used = true };
            categories[category] = categories[category] with { Questions = questions };
            var next = current with { Phase = "buzzing", Categories = categories, ActiveCategoryIndex = category,
                ActiveQuestionIndex = question, ActiveQuestion = selected, BuzzedMemberId = null,
                LockedOutMemberIds = Array.Empty<string>(), Revealed = false, DueAt = context.ReceivedAt.AddSeconds(current.BuzzWindowSeconds) };
            return Accept(next, "jeopardy.question_selected", new { categoryIndex = category, questionIndex = question, points = selected.Points });
        }

        if (commandType == "jeopardy.buzz")
        {
            if (host || playerIndex < 0) return Reject(state, "platform.not_a_player");
            if (current.BuzzedMemberId is not null) return Reject(state, "jeopardy.already_claimed");
            if (current.Phase != "buzzing") return Reject(state, "jeopardy.buzzer_closed");
            if (current.DueAt is null || context.ReceivedAt > current.DueAt) return Reject(state, "jeopardy.buzzer_closed");
            if (current.LockedOutMemberIds.Contains(context.MemberId, StringComparer.Ordinal)) return Reject(state, "jeopardy.locked_out");
            var next = current with { Phase = "answering", BuzzedMemberId = context.MemberId,
                DueAt = context.ReceivedAt.AddSeconds(current.AnswerWindowSeconds) };
            return Accept(next, "jeopardy.player_buzzed", new { memberId = context.MemberId, displayName = current.Contestants[playerIndex].DisplayName });
        }

        if (commandType == "jeopardy.host.correct" || commandType == "jeopardy.host.wrong")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (current.Phase != "answering" || current.BuzzedMemberId is null || current.ActiveQuestion is null)
                return Reject(state, "jeopardy.no_answer_to_review");
            if (current.DueAt is null || context.ReceivedAt > current.DueAt)
                return Reject(state, "jeopardy.answer_window_closed");
            var correct = commandType.EndsWith(".correct", StringComparison.Ordinal);
            var contestants = current.Contestants.ToArray();
            var index = Array.FindIndex(contestants, p => p.MemberId == current.BuzzedMemberId);
            if (index < 0) return Reject(state, "jeopardy.contestant_not_found");
            var delta = correct ? current.ActiveQuestion.Points : current.WrongAnswerPenalty ? -current.ActiveQuestion.Points : 0;
            contestants[index] = contestants[index] with { Score = contestants[index].Score + delta };
            if (!correct)
            {
                var locked = current.LockedOutMemberIds.Append(current.BuzzedMemberId).Distinct(StringComparer.Ordinal).ToArray();
                var remaining = contestants.Length - locked.Length;
                var nextPhase = remaining > 0 ? "buzzing" : "review";
                var next = current with { Phase = nextPhase, Contestants = contestants, LockedOutMemberIds = locked,
                    BuzzedMemberId = null, DueAt = nextPhase == "buzzing" ? context.ReceivedAt.AddSeconds(current.BuzzWindowSeconds) : null,
                    Revealed = nextPhase == "review" };
                return Accept(next, "jeopardy.answer_wrong", new { memberId = current.BuzzedMemberId, scoreChange = delta, anotherChance = nextPhase == "buzzing" });
            }
            var reveal = current with { Phase = "review", Contestants = contestants, DueAt = null, Revealed = true };
            return Accept(reveal, "jeopardy.answer_correct", new { memberId = current.BuzzedMemberId, scoreChange = delta });
        }

        if (commandType == "jeopardy.host.reveal")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (current.Phase is not ("buzzing" or "review")) return Reject(state, "jeopardy.cannot_reveal");
            return Accept(current with { Phase = "review", DueAt = null, Revealed = true, BuzzedMemberId = null },
                "jeopardy.answer_revealed", new { });
        }

        if (commandType == "jeopardy.host.next")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (current.Phase != "review") return Reject(state, "jeopardy.review_required");
            var remaining = current.Categories.SelectMany(c => c.Questions).Any(q => !q.Used);
            if (!remaining) return Accept(current with { Phase = "completed", DueAt = null }, "jeopardy.completed", new { });
            return Accept(current with { Phase = "board", ActiveCategoryIndex = null, ActiveQuestionIndex = null,
                ActiveQuestion = null, BuzzedMemberId = null, LockedOutMemberIds = Array.Empty<string>(), DueAt = null, Revealed = false },
                "jeopardy.board_returned", new { });
        }

        if (commandType == "jeopardy.timeout")
        {
            if (context.Role != "system") return Reject(state, "platform.system_only");
            if (current.DueAt is null || context.ReceivedAt < current.DueAt) return Reject(state, "jeopardy.timer_not_due");
            if (current.Phase == "buzzing")
                return Accept(current with { Phase = "review", DueAt = null, Revealed = true }, "jeopardy.buzz_timeout", new { });
            if (current.Phase == "answering")
            {
                var locked = current.BuzzedMemberId is null ? current.LockedOutMemberIds :
                    current.LockedOutMemberIds.Append(current.BuzzedMemberId).Distinct(StringComparer.Ordinal).ToArray();
                var contestants = current.Contestants.ToArray();
                var timedOutIndex = current.BuzzedMemberId is null ? -1 : Array.FindIndex(contestants, p => p.MemberId == current.BuzzedMemberId);
                var penalty = current.WrongAnswerPenalty && current.ActiveQuestion is not null ? current.ActiveQuestion.Points : 0;
                if (timedOutIndex >= 0 && penalty > 0)
                    contestants[timedOutIndex] = contestants[timedOutIndex] with { Score = contestants[timedOutIndex].Score - penalty };
                var nextPhase = contestants.Length - locked.Length > 0 ? "buzzing" : "review";
                return Accept(current with { Phase = nextPhase, Contestants = contestants, LockedOutMemberIds = locked, BuzzedMemberId = null,
                    DueAt = nextPhase == "buzzing" ? context.ReceivedAt.AddSeconds(current.BuzzWindowSeconds) : null,
                    Revealed = nextPhase == "review" }, "jeopardy.answer_timeout", new { anotherChance = nextPhase == "buzzing", scorePenalty = penalty });
            }
        }
        return Reject(state, "platform.unknown_command");
    }

    public JsonElement ProjectState(JsonElement state, GameViewer viewer)
    {
        var current = state.Deserialize<State>(Json);
        if (current is null) return state.Clone();
        var isHost = viewer.Role == "Host";
        var question = current.ActiveQuestion;
        var projectedQuestion = question is null ? null : new
        {
            question.Prompt, question.Points, question.Media,
            answer = isHost || current.Revealed ? question.Answer : null,
            explanation = isHost || current.Revealed ? question.Explanation : null
        };
        var projected = new
        {
            current.Phase, Categories = current.Categories.Select(category => new { category.Title, Questions = category.Questions.Select(cell => new { cell.Points, cell.Used }).ToArray() }).ToArray(), current.Contestants, current.ActiveCategoryIndex, current.ActiveQuestionIndex,
            Question = projectedQuestion, current.BuzzedMemberId, current.LockedOutMemberIds, current.DueAt,
            current.BuzzWindowSeconds, current.AnswerWindowSeconds, current.WrongAnswerPenalty,
            IsHost = isHost, MyBuzzed = current.BuzzedMemberId == viewer.MemberId,
            CanBuzz = !isHost && current.Phase == "buzzing" && current.BuzzedMemberId is null &&
                !current.LockedOutMemberIds.Contains(viewer.MemberId, StringComparer.Ordinal),
            current.Revealed
        };
        return JsonSerializer.SerializeToElement(projected, Json);
    }

    public GameScheduledAction? GetNextScheduledAction(JsonElement state)
    {
        var current = state.Deserialize<State>(Json);
        return current?.DueAt is DateTimeOffset due
            ? new("jeopardy:" + current.Phase + ":" + current.ActiveCategoryIndex + ":" + current.ActiveQuestionIndex + ":" + due.ToUnixTimeMilliseconds(),
                due, "jeopardy.timeout", JsonSerializer.SerializeToElement(new { }))
            : null;
    }

    private static IEnumerable<Category> ReadCategories(GameContentPackSnapshot pack)
    {
        if (pack.Payload is not JsonElement payload || !payload.TryGetProperty("categories", out var list) || list.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var category in list.EnumerateArray())
        {
            if (!category.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String ||
                !category.TryGetProperty("questions", out var questions) || questions.ValueKind != JsonValueKind.Array) continue;
            var parsed = new List<Question>();
            foreach (var q in questions.EnumerateArray())
            {
                if (!TryInt(q, "points", out var points) || !q.TryGetProperty("prompt", out var prompt) ||
                    prompt.ValueKind != JsonValueKind.String || !q.TryGetProperty("answer", out var answer) ||
                    answer.ValueKind != JsonValueKind.String) continue;
                parsed.Add(new(prompt.GetString()!, answer.GetString()!, points,
                    q.TryGetProperty("explanation", out var explanation) ? explanation.GetString() : null,
                    q.TryGetProperty("media", out var media) ? media.Clone() : JsonSerializer.SerializeToElement(Array.Empty<object>()), false));
            }
            if (parsed.Count > 0) yield return new(title.GetString()!, parsed.ToArray());
        }
    }

    private static GameStartResult StartReject(string error) => new(false, error, JsonDocumentEmpty(), Array.Empty<GameEvent>());
    private static JsonElement JsonDocumentEmpty() => System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone();
    private static GameCommandResult Reject(JsonElement state, string error) => new(false, error, state.Clone(), Array.Empty<GameEvent>());
    private static GameCommandResult Accept(State state, string eventType, object payload) =>
        new(true, null, JsonSerializer.SerializeToElement(state, Json), [new(eventType, JsonSerializer.SerializeToElement(payload))]);
    private static bool TryInt(JsonElement value, string name, out int result)
    {
        result = 0;
        return value.ValueKind == JsonValueKind.Object &&
            value.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out result);
    }
    private static bool Int(JsonElement value, string name, int min, int max) => TryInt(value, name, out var n) && n >= min && n <= max;
    private static bool Bool(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False;
    private static int IntValue(JsonElement value, string name, int fallback) => TryInt(value, name, out var n) ? n : fallback;
    private static bool BoolValue(JsonElement value, string name, bool fallback) => value.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

    private sealed record Category(string Title, Question[] Questions);
    private sealed record Question(string Prompt, string Answer, int Points, string? Explanation, JsonElement Media, bool Used);
    private sealed record Contestant(string MemberId, string DisplayName, int Score);
    private sealed record State(string Phase, Category[] Categories, Contestant[] Contestants,
        int? ActiveCategoryIndex, int? ActiveQuestionIndex, Question? ActiveQuestion, string? BuzzedMemberId,
        string[] LockedOutMemberIds, DateTimeOffset? DueAt,
        int BuzzWindowSeconds, int AnswerWindowSeconds, bool WrongAnswerPenalty, bool Revealed);
}
