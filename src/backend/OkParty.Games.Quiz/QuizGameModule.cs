using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OkParty.Contracts.Games;

namespace OkParty.Games.Quiz;

/// <summary>Server-authoritative multiple-choice quiz. Correct answers stay private until a question is revealed.</summary>
public sealed class QuizGameModule : IGameModule, IGameDefinition, IGamePresetProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly JsonElement Defaults = JsonDocument.Parse("""{"questionTimeSeconds":20,"pointsPerQuestion":1000,"shuffleQuestions":true}""").RootElement.Clone();
    private static readonly JsonElement Schema = JsonDocument.Parse("""
    {"type":"object","additionalProperties":false,"properties":{
      "questionTimeSeconds":{"type":"integer","minimum":10,"maximum":90},
      "pointsPerQuestion":{"type":"integer","minimum":100,"maximum":5000},
      "shuffleQuestions":{"type":"boolean"}
    }}
    """).RootElement.Clone();

    public string GameId => "quiz";
    string IGamePresetProvider.GameId => GameId;
    public int ContractVersion => 1;
    public GameDefinitionDescriptor Definition { get; } = new(
        "quiz", 1, "Квиз", "Отвечайте на вопросы быстрее и набирайте очки.",
        2, 24, GameCapability.HostMayPlay | GameCapability.CustomSettings | GameCapability.ContentPacks,
        Array.Empty<GameRoleDefinition>(), new[] { "quiz.questions" });

    public IReadOnlyList<GamePresetDefinition> GetPresets() =>
    [
        new("classic", "Классический", "Вопросы с вариантами ответа и общим табло.", 2, 24, true, false, Defaults, Schema),
        new("party", "Большая компания", "Быстрые раунды для большой компании.", 3, 24, true, false, Defaults, Schema)
    ];

    public GameSetupValidation ValidateSetup(GameSetupRequest request, GamePresetDefinition preset)
    {
        if (request.PlayerCount < preset.MinimumPlayers || request.PlayerCount > preset.MaximumPlayers)
            return GameSetupValidation.Reject("game.player_count_out_of_preset_range");
        if (request.AllowSpectators) return GameSetupValidation.Reject("game.spectators_not_supported_by_preset");
        var overrides = request.Settings.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? JsonDocument.Parse("{}").RootElement.Clone() : request.Settings.Clone();
        if (overrides.ValueKind != JsonValueKind.Object) return GameSetupValidation.Reject("game.settings_must_be_object");
        var allowed = new HashSet<string>(["questionTimeSeconds", "pointsPerQuestion", "shuffleQuestions"], StringComparer.Ordinal);
        foreach (var property in overrides.EnumerateObject())
            if (!allowed.Contains(property.Name)) return GameSetupValidation.Reject("game.settings_unknown_property");
        var merged = JsonNode.Parse(preset.DefaultSettings.GetRawText())!.AsObject();
        foreach (var property in overrides.EnumerateObject()) merged[property.Name] = JsonNode.Parse(property.Value.GetRawText());
        var normalized = JsonSerializer.SerializeToElement(merged);
        if (!Integer(normalized, "questionTimeSeconds", 10, 90) ||
            !Integer(normalized, "pointsPerQuestion", 100, 5000) ||
            !Boolean(normalized, "shuffleQuestions"))
            return GameSetupValidation.Reject("quiz.settings_out_of_range");
        return GameSetupValidation.Accept(preset, normalized);
    }

    public GameStartResult Start(GameStartContext context, JsonElement settings)
    {
        if (context.Participants.Count < 2) return RejectStart("quiz.requires_two_players");
        var packs = context.ContentPacks?.Where(x => x.ContentTypeId == "quiz.questions").ToArray() ?? [];
        if (packs.Length == 0) return RejectStart("quiz.questions_pack_required");
        var questions = packs.SelectMany(ReadQuestions).ToList();
        if (questions.Count == 0) return RejectStart("quiz.questions_empty");
        if (settings.TryGetProperty("shuffleQuestions", out var shuffle) && shuffle.ValueKind == JsonValueKind.True)
            Shuffle(questions);
        var duration = ReadInt(settings, "questionTimeSeconds", 20);
        var points = ReadInt(settings, "pointsPerQuestion", 1000);
        var players = context.Participants.Select(x => new QuizPlayer(x.MemberId, x.DisplayName)).ToArray();
        var state = new QuizState("question", 1, 0, questions.ToArray(),
            players, players.ToDictionary(x => x.MemberId, _ => 0, StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal), context.StartedAt.AddSeconds(duration),
            duration, points, false);
        return new(true, null, JsonSerializer.SerializeToElement(state, JsonOptions),
            [new GameEvent("quiz.started", JsonSerializer.SerializeToElement(new { questionCount = questions.Count, playerCount = players.Length }))]);
    }

    public GameCommandResult HandleCommand(JsonElement state, GameCommandContext context, string commandType, JsonElement payload)
    {
        var current = state.Deserialize<QuizState>(JsonOptions);
        if (current is null) return Reject(state, "quiz.invalid_state");
        if (current.Phase == "completed") return Reject(state, "quiz.completed");

        if (commandType == "quiz.timeout")
        {
            if (context.MemberId != "__system__") return Reject(state, "platform.system_command_only");
            if (current.Phase != "question" || current.QuestionEndsAt is null || context.ReceivedAt < current.QuestionEndsAt)
                return Reject(state, "quiz.question_not_expired");
            return Reveal(current, context.ReceivedAt, timedOut: true);
        }

        if (commandType == "quiz.host.next")
        {
            if (context.Role != "Host") return Reject(state, "platform.host_only");
            if (current.Phase != "revealed") return Reject(state, "quiz.question_not_revealed");
            var nextIndex = current.QuestionIndex + 1;
            if (nextIndex >= current.Questions.Length)
            {
                var done = current with { Phase = "completed", QuestionEndsAt = null };
                return Accepted(done, "quiz.completed", new { });
            }
            var next = current with
            {
                Phase = "question", QuestionIndex = nextIndex, Answers = new Dictionary<string, string>(StringComparer.Ordinal),
                QuestionEndsAt = context.ReceivedAt.AddSeconds(current.QuestionTimeSeconds)
            };
            return Accepted(next, "quiz.question_started", new { questionNumber = nextIndex + 1 });
        }

        if (commandType != "quiz.answer") return Reject(state, "platform.unknown_command");
        if (current.Phase != "question") return Reject(state, "quiz.answers_closed");
        if (current.QuestionEndsAt is null || context.ReceivedAt >= current.QuestionEndsAt) return Reject(state, "quiz.question_expired");
        if (!current.Players.Any(x => x.MemberId == context.MemberId)) return Reject(state, "platform.not_a_participant");
        if (current.Answers.ContainsKey(context.MemberId)) return Reject(state, "quiz.already_answered");
        if (!payload.TryGetProperty("optionId", out var optionValue) || optionValue.ValueKind != JsonValueKind.String)
            return Reject(state, "quiz.option_required");
        var optionId = optionValue.GetString()!;
        var question = current.Questions[current.QuestionIndex];
        if (!question.Options.Any(x => x.Id == optionId)) return Reject(state, "quiz.option_invalid");

        var answers = new Dictionary<string, string>(current.Answers, StringComparer.Ordinal) { [context.MemberId] = optionId };
        var updated = current with { Answers = answers };
        if (answers.Count == current.Players.Length) return Reveal(updated, context.ReceivedAt, timedOut: false);
        return Accepted(updated, "quiz.answer_received", new { answeredCount = answers.Count, playerCount = current.Players.Length });
    }

    private static GameCommandResult Reveal(QuizState current, DateTimeOffset now, bool timedOut)
    {
        var question = current.Questions[current.QuestionIndex];
        var scores = new Dictionary<string, int>(current.Scores, StringComparer.Ordinal);
        foreach (var answer in current.Answers)
            if (answer.Value == question.CorrectOptionId) scores[answer.Key] = scores.GetValueOrDefault(answer.Key) + current.PointsPerQuestion;
        var revealed = current with { Phase = "revealed", Scores = scores, QuestionEndsAt = null, TimedOut = timedOut };
        return Accepted(revealed, "quiz.answer_revealed", new { correctOptionId = question.CorrectOptionId, explanation = question.Explanation, answeredCount = current.Answers.Count, playerCount = current.Players.Length });
    }

    public JsonElement ProjectState(JsonElement state, GameViewer viewer)
    {
        var current = state.Deserialize<QuizState>(JsonOptions);
        if (current is null) return state.Clone();
        var projected = JsonNode.Parse(state.GetRawText())!.AsObject();
        projected.Remove("questions");
        projected.Remove("answers");
        projected["questionCount"] = current.Questions.Length;
        projected["answeredCount"] = current.Answers.Count;
        var question = current.Questions[current.QuestionIndex];
        projected["question"] = JsonSerializer.SerializeToNode(new { question.Prompt, options = question.Options }, JsonOptions);
        if (current.Phase == "revealed")
        {
            projected["correctOptionId"] = question.CorrectOptionId;
            projected["explanation"] = question.Explanation;
        }
        else
        {
            projected.Remove("correctOptionId");
            projected.Remove("explanation");
        }
        projected["myAnswer"] = current.Answers.TryGetValue(viewer.MemberId, out var answer) ? answer : null;
        return JsonSerializer.SerializeToElement(projected, JsonOptions);
    }

    public GameScheduledAction? GetNextScheduledAction(JsonElement state)
    {
        var current = state.Deserialize<QuizState>(JsonOptions);
        if (current?.Phase != "question" || current.QuestionEndsAt is null) return null;
        return new($"question:{current.QuestionIndex}", current.QuestionEndsAt.Value, "quiz.timeout", JsonSerializer.SerializeToElement(new { }));
    }

    private static IEnumerable<QuizQuestion> ReadQuestions(GameContentPackSnapshot pack)
    {
        if (pack.Payload is not { ValueKind: JsonValueKind.Object } payload ||
            !payload.TryGetProperty("questions", out var questions) || questions.ValueKind != JsonValueKind.Array) yield break;
        foreach (var item in questions.EnumerateArray())
        {
            if (!item.TryGetProperty("prompt", out var prompt) || prompt.ValueKind != JsonValueKind.String ||
                !item.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Array ||
                !item.TryGetProperty("correctOptionId", out var correct) || correct.ValueKind != JsonValueKind.String) continue;
            var parsedOptions = options.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object)
                .Select(x => new QuizOption(x.GetProperty("id").GetString() ?? "", x.GetProperty("text").GetString() ?? "")).ToArray();
            if (parsedOptions.Length < 2 || !parsedOptions.Any(x => x.Id == correct.GetString())) continue;
            var explanation = item.TryGetProperty("explanation", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            yield return new QuizQuestion(prompt.GetString()!, parsedOptions, correct.GetString()!, explanation);
        }
    }

    private static void Shuffle<T>(IList<T> items)
    {
        for (var i = items.Count - 1; i > 0; i--) { var j = RandomNumberGenerator.GetInt32(i + 1); (items[i], items[j]) = (items[j], items[i]); }
    }
    private static int ReadInt(JsonElement e, string key, int fallback) => e.TryGetProperty(key, out var v) && v.TryGetInt32(out var n) ? n : fallback;
    private static bool Integer(JsonElement e, string key, int min, int max) => e.TryGetProperty(key, out var v) && v.TryGetInt32(out var n) && n >= min && n <= max;
    private static bool Boolean(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False;
    private static GameStartResult RejectStart(string code) => new(false, code, JsonSerializer.SerializeToElement(new { }), []);
    private static GameCommandResult Reject(JsonElement state, string code) => new(false, code, state, []);
    private static GameCommandResult Accepted(QuizState state, string eventType, object payload) =>
        new(true, null, JsonSerializer.SerializeToElement(state, JsonOptions), [new GameEvent(eventType, JsonSerializer.SerializeToElement(payload, JsonOptions))]);

    private sealed record QuizOption(string Id, string Text);
    private sealed record QuizQuestion(string Prompt, QuizOption[] Options, string CorrectOptionId, string? Explanation);
    private sealed record QuizPlayer(string MemberId, string DisplayName);
    private sealed record QuizState(string Phase, int Round, int QuestionIndex, QuizQuestion[] Questions, QuizPlayer[] Players,
        Dictionary<string, int> Scores, Dictionary<string, string> Answers, DateTimeOffset? QuestionEndsAt,
        int QuestionTimeSeconds, int PointsPerQuestion, bool TimedOut);
}
