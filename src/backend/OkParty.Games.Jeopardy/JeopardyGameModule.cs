using System.Text.Json;
using System.Text.Json.Nodes;
using OkParty.Contracts.Games;

namespace OkParty.Games.Jeopardy;

/// <summary>Server-authoritative multi-round Jeopardy with private submissions and five question mechanics.</summary>
public sealed class JeopardyGameModule : IGameModule, IGameDefinition, IGamePresetProvider
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonElement Defaults = JsonDocument.Parse("""{"questionSelectionSeconds":20,"allowFalseStarts":false,"buzzWindowSeconds":8,"answerWindowSeconds":45,"answerRevealSeconds":5,"wrongAnswerPenalty":true}""").RootElement.Clone();
    private static readonly JsonElement Schema = JsonDocument.Parse("""{"type":"object","additionalProperties":false,"properties":{"questionSelectionSeconds":{"type":"integer","minimum":5,"maximum":60},"allowFalseStarts":{"type":"boolean"},"buzzWindowSeconds":{"type":"integer","minimum":3,"maximum":30},"answerWindowSeconds":{"type":"integer","minimum":5,"maximum":180},"answerRevealSeconds":{"type":"integer","minimum":0,"maximum":30},"wrongAnswerPenalty":{"type":"boolean"}}}""").RootElement.Clone();

    public string GameId => "jeopardy";
    string IGamePresetProvider.GameId => GameId;
    public int ContractVersion => 1;
    public GameDefinitionDescriptor Definition { get; } = new(
        "jeopardy", 1, "Своя игра",
        "Раунды, тематические вопросы и пять механик ответа для компании.",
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
            ? JsonDocument.Parse("{}").RootElement.Clone() : request.Settings.Clone();
        if (supplied.ValueKind != JsonValueKind.Object) return GameSetupValidation.Reject("game.settings_must_be_object");
        var allowed = new HashSet<string>(["questionSelectionSeconds", "allowFalseStarts", "buzzWindowSeconds", "answerWindowSeconds", "answerRevealSeconds", "wrongAnswerPenalty"], StringComparer.Ordinal);
        foreach (var p in supplied.EnumerateObject())
            if (!allowed.Contains(p.Name)) return GameSetupValidation.Reject("game.settings_unknown_property");
        var merged = JsonNode.Parse(Defaults.GetRawText())!.AsObject();
        foreach (var p in supplied.EnumerateObject()) merged[p.Name] = JsonNode.Parse(p.Value.GetRawText());
        var normalized = JsonSerializer.SerializeToElement(merged);
        if (!Int(normalized, "questionSelectionSeconds", 5, 60) || !Bool(normalized, "allowFalseStarts") ||
            !Int(normalized, "buzzWindowSeconds", 3, 30) || !Int(normalized, "answerWindowSeconds", 5, 180) ||
            !Int(normalized, "answerRevealSeconds", 0, 30) || !Bool(normalized, "wrongAnswerPenalty")) return GameSetupValidation.Reject("jeopardy.settings_invalid");
        return GameSetupValidation.Accept(preset, normalized);
    }

    public GameStartResult Start(GameStartContext context, JsonElement settings)
    {
        var contestants = context.Participants.Select(p => new Contestant(p.MemberId, p.DisplayName, 0)).ToArray();
        if (contestants.Length is < 2 or > 12) return StartReject("jeopardy.requires_two_to_twelve_players");
        var packs = context.ContentPacks?.Where(p => p.ContentTypeId == "jeopardy.board").ToArray() ?? [];
        if (packs.Length != 1) return StartReject("jeopardy.board_required");
        var rounds = ReadRounds(packs[0]).ToArray();
        if (rounds.Length is < 1 or > 6 || rounds.Any(r => r.Categories.Length is < 1 or > 7 ||
            r.Categories.Any(c => c.Questions.Length is < 1 or > 10)))
            return StartReject("jeopardy.board_invalid");
        var first = rounds[0];
        var state = new State("board", rounds, 0, first.Title, first.IsFinal, first.Categories, contestants,
            null, null, null, null, null, null, 0, Array.Empty<string>(), Array.Empty<Submission>(), context.StartedAt.AddSeconds(IntValue(settings, "questionSelectionSeconds", 20)),
            IntValue(settings, "buzzWindowSeconds", 8), IntValue(settings, "answerWindowSeconds", 45),
            BoolValue(settings, "wrongAnswerPenalty", true), false, null, null,
            IntValue(settings, "questionSelectionSeconds", 20), BoolValue(settings, "allowFalseStarts", false),
            IntValue(settings, "answerRevealSeconds", 5));
        return new(true, null, JsonSerializer.SerializeToElement(state, Json),
            [new("jeopardy.started", JsonSerializer.SerializeToElement(new { rounds = rounds.Length, contestants = contestants.Length }))]);
    }

    public GameCommandResult HandleCommand(JsonElement state, GameCommandContext context, string commandType, JsonElement payload)
    {
        var current = state.Deserialize<State>(Json);
        if (current is null) return Reject(state, "jeopardy.invalid_state");
        if (current.Phase == "completed") return Reject(state, "jeopardy.completed");
        var host = string.Equals(context.Role, "host", StringComparison.OrdinalIgnoreCase);
        var playerIndex = Array.FindIndex(current.Contestants, p => p.MemberId == context.MemberId);
        var question = current.ActiveQuestion;

        if (commandType == "jeopardy.host.pause")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (current.Phase is "paused" or "completed") return Reject(state, "jeopardy.cannot_pause");
            var remaining = current.DueAt is DateTimeOffset due
                ? Math.Max(0, (int)Math.Ceiling((due - context.ReceivedAt).TotalSeconds)) : (int?)null;
            return Accept(current with { Phase = "paused", PausedPhase = current.Phase,
                PausedRemainingSeconds = remaining, DueAt = null }, "jeopardy.paused", new { remainingSeconds = remaining });
        }

        if (commandType == "jeopardy.host.resume")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (current.Phase != "paused" || current.PausedPhase is null) return Reject(state, "jeopardy.not_paused");
            var resumedDueAt = current.PausedRemainingSeconds is int seconds
                ? context.ReceivedAt.AddSeconds(seconds) : (DateTimeOffset?)null;
            return Accept(current with { Phase = current.PausedPhase, DueAt = resumedDueAt,
                PausedPhase = null, PausedRemainingSeconds = null }, "jeopardy.resumed", new { });
        }

        if (commandType == "jeopardy.host.openBuzzer")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (current.Phase != "reading") return Reject(state, "jeopardy.buzzer_not_waiting");
            return Accept(current with { Phase = "buzzing", DueAt = context.ReceivedAt.AddSeconds(current.BuzzWindowSeconds) },
                "jeopardy.buzzer_opened", new { });
        }

        if (commandType == "jeopardy.host.skip")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (current.Phase is "board" or "completed" or "paused" || current.ActiveQuestion is null)
                return Reject(state, "jeopardy.nothing_to_skip");
            return Accept(current with { Phase = "review", DueAt = RevealDueAt(current, context.ReceivedAt), Revealed = true,
                BuzzedMemberId = null, SecretHolderMemberId = null }, "jeopardy.question_skipped", new { });
        }

        if (commandType == "jeopardy.host.score")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (!TryString(payload, "memberId", out var scoreMember) ||
                !TryInt(payload, "score", out var newScore) || newScore < 0 || newScore > 1000000)
                return Reject(state, "jeopardy.score_invalid");
            var scoreIndex = Array.FindIndex(current.Contestants, p => p.MemberId == scoreMember);
            if (scoreIndex < 0) return Reject(state, "jeopardy.contestant_not_found");
            var contestants = current.Contestants.ToArray();
            var previousScore = contestants[scoreIndex].Score;
            contestants[scoreIndex] = contestants[scoreIndex] with { Score = newScore };
            return Accept(current with { Contestants = contestants }, "jeopardy.score_adjusted",
                new { memberId = scoreMember, previousScore, score = newScore });
        }

        if (commandType is "jeopardy.host.select" or "jeopardy.select")
        {
            if (commandType == "jeopardy.host.select" && !host) return Reject(state, "platform.host_only");
            if (commandType == "jeopardy.select" && playerIndex < 0) return Reject(state, "platform.not_a_player");
            if (current.Phase != "board") return Reject(state, "jeopardy.question_in_progress");
            if (current.DueAt is DateTimeOffset selectionDue && context.ReceivedAt > selectionDue)
                return Reject(state, "jeopardy.question_selection_expired");
            if (!TryInt(payload, "categoryIndex", out var category) || !TryInt(payload, "questionIndex", out var cell) ||
                category < 0 || category >= current.Categories.Length || cell < 0 || cell >= current.Categories[category].Questions.Length)
                return Reject(state, "jeopardy.question_not_found");
            var selected = current.Categories[category].Questions[cell];
            if (selected.Used) return Reject(state, "jeopardy.question_already_used");
            var categories = current.Categories.ToArray();
            var questions = categories[category].Questions.ToArray();
            questions[cell] = selected with { Used = true };
            categories[category] = categories[category] with { Questions = questions };
            var type = NormalizeType(selected.Type);
            var holder = TryString(payload, "holderMemberId", out var requestedHolder) &&
                current.Contestants.Any(p => p.MemberId == requestedHolder) ? requestedHolder :
                type == "secret" ? current.Contestants[(current.RoundIndex + category + cell) % current.Contestants.Length].MemberId : null;
            var phase = type switch { "wager" => "bidding", "secret" => "secret-passing", "all" or "allWager" => "all-answering", _ => "reading" };
            DateTimeOffset? due = type switch
            {
                "all" or "allWager" => context.ReceivedAt.AddSeconds(current.AnswerWindowSeconds),
                "button" => null,
                _ => context.ReceivedAt.AddSeconds(current.BuzzWindowSeconds)
            };
            var next = current with { Phase = phase, Categories = categories, ActiveCategoryIndex = category,
                ActiveQuestionIndex = cell, ActiveQuestion = selected, BuzzedMemberId = null,
                SecretHolderMemberId = holder, HighBidderMemberId = null, CurrentWager = 0,
                LockedOutMemberIds = Array.Empty<string>(), Submissions = Array.Empty<Submission>(),
                DueAt = due, Revealed = false };
            return Accept(next, "jeopardy.question_selected", new { categoryIndex = category, questionIndex = cell, points = type == "secret" ? (int?)null : selected.Points, type, roundIndex = current.RoundIndex });
        }

        if (commandType == "jeopardy.buzz")
        {
            if (host || playerIndex < 0) return Reject(state, "platform.not_a_player");
            if (current.BuzzedMemberId is not null) return Reject(state, "jeopardy.already_claimed");
            if (current.Phase == "reading")
            {
                if (!current.AllowFalseStarts) return Reject(state, "jeopardy.false_start_disabled");
                var penalty = current.WrongAnswerPenalty && question is not null ? question.Points : 0;
                var contestants = current.Contestants.ToArray();
                contestants[playerIndex] = contestants[playerIndex] with { Score = contestants[playerIndex].Score - penalty };
                var locked = current.LockedOutMemberIds.Append(context.MemberId).Distinct(StringComparer.Ordinal).ToArray();
                var exhausted = locked.Length >= contestants.Length;
                return Accept(current with { Contestants = contestants, LockedOutMemberIds = locked,
                    Phase = exhausted ? "review" : "reading", DueAt = exhausted ? RevealDueAt(current, context.ReceivedAt) : null,
                    Revealed = exhausted }, "jeopardy.false_start", new { memberId = context.MemberId, scorePenalty = penalty, lockedOut = true });
            }
            if (current.Phase != "buzzing") return Reject(state, "jeopardy.buzzer_closed");
            if (current.DueAt is null || context.ReceivedAt > current.DueAt) return Reject(state, "jeopardy.buzzer_closed");
            if (current.LockedOutMemberIds.Contains(context.MemberId, StringComparer.Ordinal)) return Reject(state, "jeopardy.locked_out");
            return Accept(current with { Phase = "answering", BuzzedMemberId = context.MemberId,
                DueAt = context.ReceivedAt.AddSeconds(current.AnswerWindowSeconds) },
                "jeopardy.player_buzzed", new { memberId = context.MemberId, displayName = current.Contestants[playerIndex].DisplayName });
        }

        if (commandType == "jeopardy.bid")
        {
            if (host || playerIndex < 0) return Reject(state, "platform.not_a_player");
            if (current.Phase != "bidding" || question is null) return Reject(state, "jeopardy.bidding_closed");
            if (current.DueAt is null || context.ReceivedAt > current.DueAt) return Reject(state, "jeopardy.bidding_closed");
            if (!TryInt(payload, "amount", out var amount)) return Reject(state, "jeopardy.bid_invalid");
            var cap = Math.Max(question.Points, current.Contestants[playerIndex].Score);
            if (amount < question.Points || amount > cap || amount <= current.CurrentWager)
                return Reject(state, "jeopardy.bid_must_raise");
            return Accept(current with { HighBidderMemberId = context.MemberId, CurrentWager = amount },
                "jeopardy.bid_placed", new { memberId = context.MemberId, amount });
        }

        if (commandType == "jeopardy.host.closeBidding")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (current.Phase != "bidding") return Reject(state, "jeopardy.bidding_closed");
            if (current.HighBidderMemberId is null)
                return Accept(current with { Phase = "review", DueAt = null, Revealed = true }, "jeopardy.no_bids", new { });
            return Accept(current with { Phase = "answering", BuzzedMemberId = current.HighBidderMemberId,
                DueAt = context.ReceivedAt.AddSeconds(current.AnswerWindowSeconds) },
                "jeopardy.bidding_won", new { memberId = current.HighBidderMemberId, amount = current.CurrentWager });
        }

        if (commandType == "jeopardy.secret.pass")
        {
            if (playerIndex < 0 || current.Phase != "secret-passing" || current.SecretHolderMemberId != context.MemberId)
                return Reject(state, "jeopardy.secret_pass_not_allowed");
            if (!TryString(payload, "memberId", out var target) || target == context.MemberId ||
                !current.Contestants.Any(p => p.MemberId == target)) return Reject(state, "jeopardy.secret_target_invalid");
            return Accept(current with { Phase = "answering", BuzzedMemberId = target, SecretHolderMemberId = null,
                DueAt = context.ReceivedAt.AddSeconds(current.AnswerWindowSeconds) },
                "jeopardy.secret_passed", new { fromMemberId = context.MemberId, toMemberId = target });
        }

        if (commandType == "jeopardy.answer.submit")
        {
            if (host || playerIndex < 0 || current.Phase != "all-answering" || question is null)
                return Reject(state, "jeopardy.answer_submission_closed");
            if (current.Submissions.Any(s => s.MemberId == context.MemberId)) return Reject(state, "jeopardy.answer_already_submitted");
            if (!TryString(payload, "answer", out var answer) || string.IsNullOrWhiteSpace(answer) || answer.Length > 1000)
                return Reject(state, "jeopardy.answer_invalid");
            var wager = question.Points;
            if (NormalizeType(question.Type) == "allWager")
            {
                if (!TryInt(payload, "wager", out wager)) return Reject(state, "jeopardy.wager_invalid");
                var cap = Math.Max(question.Points, current.Contestants[playerIndex].Score);
                if (wager < question.Points || wager > cap) return Reject(state, "jeopardy.wager_invalid");
            }
            var submissions = current.Submissions.Append(new Submission(context.MemberId, answer.Trim(), wager, null, null)).ToArray();
            return Accept(current with { Submissions = submissions },
                "jeopardy.answer_submitted", new { memberId = context.MemberId, submitted = submissions.Length });
        }

        if (commandType == "jeopardy.host.grade")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (current.Phase is not ("all-answering" or "review") || question is null) return Reject(state, "jeopardy.no_submissions_to_grade");
            if (!TryString(payload, "memberId", out var gradedMember) || !TryBool(payload, "correct", out var isCorrect))
                return Reject(state, "jeopardy.grade_invalid");
            var submissionIndex = Array.FindIndex(current.Submissions, s => s.MemberId == gradedMember);
            var contestantIndex = Array.FindIndex(current.Contestants, p => p.MemberId == gradedMember);
            if (submissionIndex < 0 || contestantIndex < 0) return Reject(state, "jeopardy.submission_not_found");
            if (current.Submissions[submissionIndex].Correct is not null) return Reject(state, "jeopardy.already_graded");
            var submissions = current.Submissions.ToArray();
            var submission = submissions[submissionIndex];
            submissions[submissionIndex] = submission with { Correct = isCorrect };
            var contestants = current.Contestants.ToArray();
            var stake = NormalizeType(question.Type) == "allWager" ? submission.Wager : question.Points;
            var delta = isCorrect ? stake : current.WrongAnswerPenalty ? -stake : 0;
            contestants[contestantIndex] = contestants[contestantIndex] with { Score = contestants[contestantIndex].Score + delta };
            var done = submissions.Length == contestants.Length && submissions.All(s => s.Correct is not null);
            return Accept(current with { Submissions = submissions, Contestants = contestants,
                    Phase = done ? "review" : current.Phase, DueAt = done ? RevealDueAt(current, context.ReceivedAt) : current.DueAt,
                    Revealed = done },
                "jeopardy.answer_graded", new { memberId = gradedMember, correct = isCorrect, scoreChange = delta, complete = done });
        }

        if (commandType == "jeopardy.host.correct" || commandType == "jeopardy.host.wrong")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (current.Phase != "answering" || current.BuzzedMemberId is null || question is null)
                return Reject(state, "jeopardy.no_answer_to_review");
            if (current.DueAt is null || context.ReceivedAt > current.DueAt) return Reject(state, "jeopardy.answer_window_closed");
            var correct = commandType.EndsWith(".correct", StringComparison.Ordinal);
            var contestantIndex = Array.FindIndex(current.Contestants, p => p.MemberId == current.BuzzedMemberId);
            if (contestantIndex < 0) return Reject(state, "jeopardy.contestant_not_found");
            var stake = NormalizeType(question.Type) == "wager" ? current.CurrentWager : question.Points;
            var delta = correct ? stake : current.WrongAnswerPenalty ? -stake : 0;
            var contestants = current.Contestants.ToArray();
            contestants[contestantIndex] = contestants[contestantIndex] with { Score = contestants[contestantIndex].Score + delta };
            if (!correct && NormalizeType(question.Type) == "button")
            {
                var locked = current.LockedOutMemberIds.Append(current.BuzzedMemberId).Distinct(StringComparer.Ordinal).ToArray();
                var nextPhase = contestants.Length - locked.Length > 0 ? "buzzing" : "review";
                return Accept(current with { Phase = nextPhase, Contestants = contestants, LockedOutMemberIds = locked,
                    BuzzedMemberId = null, DueAt = nextPhase == "review" ? RevealDueAt(current, context.ReceivedAt) : context.ReceivedAt.AddSeconds(current.BuzzWindowSeconds),
                    Revealed = nextPhase == "review" },
                    "jeopardy.answer_wrong", new { memberId = current.BuzzedMemberId, scoreChange = delta, anotherChance = nextPhase == "buzzing" });
            }
            return Accept(current with { Phase = "review", Contestants = contestants, DueAt = RevealDueAt(current, context.ReceivedAt), Revealed = true },
                correct ? "jeopardy.answer_correct" : "jeopardy.answer_wrong",
                new { memberId = current.BuzzedMemberId, scoreChange = delta });
        }

        if (commandType == "jeopardy.host.reveal")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (current.Phase is not ("reading" or "buzzing" or "secret-passing" or "review")) return Reject(state, "jeopardy.cannot_reveal");
            return Accept(current with { Phase = "review", DueAt = RevealDueAt(current, context.ReceivedAt), Revealed = true, BuzzedMemberId = null },
                "jeopardy.answer_revealed", new { });
        }

        if (commandType == "jeopardy.host.next")
        {
            if (!host) return Reject(state, "platform.host_only");
            if (current.Phase != "review") return Reject(state, "jeopardy.review_required");
            if (current.Submissions.Any(s => s.Correct is null)) return Reject(state, "jeopardy.grading_incomplete");
            var currentRound = current.Rounds[current.RoundIndex];
            var roundHasUnused = current.Categories.SelectMany(c => c.Questions).Any(q => !q.Used);
            if (roundHasUnused)
                return Accept(current with { Phase = "board", ActiveCategoryIndex = null, ActiveQuestionIndex = null,
                    ActiveQuestion = null, BuzzedMemberId = null, SecretHolderMemberId = null, HighBidderMemberId = null,
                    CurrentWager = 0, LockedOutMemberIds = Array.Empty<string>(), Submissions = Array.Empty<Submission>(),
                    DueAt = context.ReceivedAt.AddSeconds(current.QuestionSelectionSeconds), Revealed = false }, "jeopardy.board_returned", new { roundIndex = current.RoundIndex });
            var nextRoundIndex = current.RoundIndex + 1;
            if (nextRoundIndex >= current.Rounds.Length)
                return Accept(current with { Phase = "completed", DueAt = null }, "jeopardy.completed", new { });
            var nextRound = current.Rounds[nextRoundIndex];
            return Accept(current with { Phase = "board", RoundIndex = nextRoundIndex, RoundTitle = nextRound.Title,
                IsFinalRound = nextRound.IsFinal, Categories = nextRound.Categories, ActiveCategoryIndex = null,
                ActiveQuestionIndex = null, ActiveQuestion = null, BuzzedMemberId = null, SecretHolderMemberId = null,
                HighBidderMemberId = null, CurrentWager = 0, LockedOutMemberIds = Array.Empty<string>(),
                Submissions = Array.Empty<Submission>(), DueAt = context.ReceivedAt.AddSeconds(current.QuestionSelectionSeconds), Revealed = false },
                "jeopardy.round_started", new { roundIndex = nextRoundIndex, title = nextRound.Title, isFinal = nextRound.IsFinal });
        }

        if (commandType == "jeopardy.timeout")
        {
            if (context.Role != "system") return Reject(state, "platform.system_only");
            if (current.DueAt is null || context.ReceivedAt < current.DueAt) return Reject(state, "jeopardy.timer_not_due");
            if (current.Phase == "board")
                return AutoSelectQuestion(current, context.ReceivedAt);
            if (current.Phase == "review" && current.Revealed)
                return AdvanceFromReview(current, context.ReceivedAt);
            if (current.Phase == "reading")
                return Reject(state, "jeopardy.reading_has_no_timeout");
            if (current.Phase == "secret-passing")
                return Accept(current with { Phase = "review", SecretHolderMemberId = null, DueAt = RevealDueAt(current, context.ReceivedAt), Revealed = true }, "jeopardy.secret_timeout", new { });
            if (current.Phase == "buzzing" || current.Phase == "bidding")
            {
                if (current.Phase == "bidding" && current.HighBidderMemberId is not null)
                    return Accept(current with { Phase = "answering", BuzzedMemberId = current.HighBidderMemberId,
                        DueAt = context.ReceivedAt.AddSeconds(current.AnswerWindowSeconds) }, "jeopardy.bidding_closed", new { });
                return Accept(current with { Phase = "review", DueAt = RevealDueAt(current, context.ReceivedAt), Revealed = true }, "jeopardy.buzz_timeout", new { });
            }
            if (current.Phase == "answering")
            {
                var penalty = current.WrongAnswerPenalty && question is not null
                    ? NormalizeType(question.Type) == "wager" ? current.CurrentWager : question.Points : 0;
                var contestants = current.Contestants.ToArray();
                var index = current.BuzzedMemberId is null ? -1 : Array.FindIndex(contestants, p => p.MemberId == current.BuzzedMemberId);
                if (index >= 0 && penalty > 0) contestants[index] = contestants[index] with { Score = contestants[index].Score - penalty };
                var nextPhase = NormalizeType(question?.Type ?? "button") == "button" &&
                    contestants.Length - current.LockedOutMemberIds.Append(current.BuzzedMemberId ?? "").Distinct().Count() > 0 ? "buzzing" : "review";
                var locked = current.BuzzedMemberId is null ? current.LockedOutMemberIds :
                    current.LockedOutMemberIds.Append(current.BuzzedMemberId).Distinct(StringComparer.Ordinal).ToArray();
                return Accept(current with { Phase = nextPhase, Contestants = contestants, LockedOutMemberIds = locked,
                    BuzzedMemberId = null, DueAt = nextPhase == "review" ? RevealDueAt(current, context.ReceivedAt) : context.ReceivedAt.AddSeconds(current.BuzzWindowSeconds),
                    Revealed = nextPhase == "review" }, "jeopardy.answer_timeout", new { anotherChance = nextPhase == "buzzing", scorePenalty = penalty });
            }
            if (current.Phase == "all-answering")
            {
                var contestants = current.Contestants.ToArray();
                var submissions = current.Submissions.ToList();
                foreach (var contestant in contestants.Where(p => submissions.All(s => s.MemberId != p.MemberId)))
                {
                    var penalty = current.WrongAnswerPenalty && question is not null
                        ? NormalizeType(question.Type) == "allWager" ? Math.Max(question.Points, contestant.Score) : question.Points : 0;
                    var i = Array.FindIndex(contestants, p => p.MemberId == contestant.MemberId);
                    if (penalty > 0) contestants[i] = contestants[i] with { Score = contestants[i].Score - penalty };
                    submissions.Add(new Submission(contestant.MemberId, "", question?.Points ?? 0, false, false));
                }
                return Accept(current with { Phase = "review", Contestants = contestants, Submissions = submissions.ToArray(),
                    DueAt = RevealDueAt(current, context.ReceivedAt), Revealed = true }, "jeopardy.answer_timeout", new { });
            }
        }
        return Reject(state, "platform.unknown_command");
    }

    public JsonElement ProjectState(JsonElement state, GameViewer viewer)
    {
        var current = state.Deserialize<State>(Json);
        if (current is null) return state.Clone();
        var isHost = string.Equals(viewer.Role, "host", StringComparison.OrdinalIgnoreCase);
        var question = current.ActiveQuestion;
        var type = question is null ? "button" : NormalizeType(question.Type);
        var canSeeSecret = question is null || NormalizeType(question.Type) != "secret" || isHost ||
            current.Revealed || (current.Phase == "answering" && current.BuzzedMemberId == viewer.MemberId);
        var projectedQuestion = question is null ? null : new
        {
            prompt = canSeeSecret ? question.Prompt : null,
            points = canSeeSecret ? (int?)question.Points : null,
            question.Type,
            media = canSeeSecret ? (object)question.Media : Array.Empty<object>(),
            answer = isHost || current.Revealed ? question.Answer : null,
            explanation = isHost || current.Revealed ? question.Explanation : null,
            answerMedia = isHost || current.Revealed ? (object)question.AnswerMedia : Array.Empty<object>()
        };
        var submissions = isHost
            ? current.Submissions.Select(s => new { memberId = s.MemberId, answer = s.Answer, wager = s.Wager, correct = s.Correct }).ToArray()
            : current.Submissions.Where(s => s.MemberId == viewer.MemberId)
                .Select(s => new { memberId = s.MemberId, answer = (string?)null, wager = s.Wager, correct = s.Correct }).ToArray();
        var projected = new
        {
            current.Phase, current.RoundIndex, current.RoundTitle, current.IsFinalRound,
            Rounds = current.Rounds.Select(r => new { r.Title, r.IsFinal }).ToArray(),
            Categories = current.Categories.Select((c, categoryIndex) => new
            {
                Title = !isHost && c.Questions.Select((q, questionIndex) => new { q, questionIndex }).Any(x =>
                    NormalizeType(x.q.Type) == "secret" && !(current.ActiveCategoryIndex == categoryIndex &&
                    current.ActiveQuestionIndex == x.questionIndex && (current.Revealed ||
                    current.Phase == "answering" && current.BuzzedMemberId == viewer.MemberId))) ? "__SECRET__" : c.Title,
                Questions = c.Questions.Select((q, questionIndex) => new
                {
                    Points = !isHost && NormalizeType(q.Type) == "secret" &&
                        !(current.ActiveCategoryIndex == categoryIndex && current.ActiveQuestionIndex == questionIndex &&
                        (current.Revealed || current.Phase == "answering" && current.BuzzedMemberId == viewer.MemberId))
                        ? (int?)null : q.Points,
                    q.Used, q.Type
                }).ToArray()
            }).ToArray(),
            current.Contestants, current.ActiveCategoryIndex, current.ActiveQuestionIndex, Question = projectedQuestion,
            current.BuzzedMemberId, current.SecretHolderMemberId, current.HighBidderMemberId, current.CurrentWager,
            current.LockedOutMemberIds, current.DueAt, current.BuzzWindowSeconds, current.AnswerWindowSeconds,
            current.WrongAnswerPenalty, current.QuestionSelectionSeconds, current.AllowFalseStarts, current.AnswerRevealSeconds, IsPaused = current.Phase == "paused", PausedRemainingSeconds = current.PausedRemainingSeconds, IsHost = isHost, MyBuzzed = current.BuzzedMemberId == viewer.MemberId,
            CanBuzz = !isHost && (current.Phase == "buzzing" || current.Phase == "reading" && current.AllowFalseStarts) && current.BuzzedMemberId is null &&
                !current.LockedOutMemberIds.Contains(viewer.MemberId, StringComparer.Ordinal),
            CanPassSecret = !isHost && current.Phase == "secret-passing" && current.SecretHolderMemberId == viewer.MemberId,
            MySubmission = current.Submissions.FirstOrDefault(s => s.MemberId == viewer.MemberId) is { } own
                ? new { own.Wager, own.Correct, submitted = own.Reserved is null } : null,
            Submissions = submissions, current.Revealed
        };
        return JsonSerializer.SerializeToElement(projected, Json);
    }

    public GameScheduledAction? GetNextScheduledAction(JsonElement state)
    {
        var current = state.Deserialize<State>(Json);
        return current?.DueAt is DateTimeOffset due
            ? new("jeopardy:" + current.Phase + ":" + current.RoundIndex + ":" + current.ActiveCategoryIndex + ":" + current.ActiveQuestionIndex + ":" + due.ToUnixTimeMilliseconds(),
                due, "jeopardy.timeout", JsonSerializer.SerializeToElement(new { }))
            : null;
    }

    private static DateTimeOffset? RevealDueAt(State state, DateTimeOffset now) =>
        state.AnswerRevealSeconds > 0 ? now.AddSeconds(state.AnswerRevealSeconds) : null;

    private static GameCommandResult AutoSelectQuestion(State state, DateTimeOffset now)
    {
        for (var categoryIndex = 0; categoryIndex < state.Categories.Length; categoryIndex++)
        {
            var questionIndex = Array.FindIndex(state.Categories[categoryIndex].Questions, q => !q.Used);
            if (questionIndex < 0) continue;
            var categories = state.Categories.ToArray();
            var questions = categories[categoryIndex].Questions.ToArray();
            var selected = questions[questionIndex];
            questions[questionIndex] = selected with { Used = true };
            categories[categoryIndex] = categories[categoryIndex] with { Questions = questions };
            var type = NormalizeType(selected.Type);
            var phase = type switch { "wager" => "bidding", "secret" => "secret-passing", "all" or "allWager" => "all-answering", _ => "reading" };
            DateTimeOffset? due = type switch
            {
                "all" or "allWager" => now.AddSeconds(state.AnswerWindowSeconds),
                "button" => null,
                _ => now.AddSeconds(state.BuzzWindowSeconds)
            };
            var holder = type == "secret" ? state.Contestants[(state.RoundIndex + categoryIndex + questionIndex) % state.Contestants.Length].MemberId : null;
            var next = state with { Phase = phase, Categories = categories, ActiveCategoryIndex = categoryIndex,
                ActiveQuestionIndex = questionIndex, ActiveQuestion = selected, BuzzedMemberId = null,
                SecretHolderMemberId = holder, HighBidderMemberId = null, CurrentWager = 0,
                LockedOutMemberIds = Array.Empty<string>(), Submissions = Array.Empty<Submission>(),
                DueAt = due, Revealed = false };
            return Accept(next, "jeopardy.question_auto_selected",
                new { categoryIndex, questionIndex, type, automatic = true });
        }
        return AdvanceFromReview(state with { Phase = "review", Revealed = true }, now);
    }

    private static GameCommandResult AdvanceFromReview(State state, DateTimeOffset now)
    {
        if (state.Submissions.Any(s => s.Correct is null)) return Reject(JsonSerializer.SerializeToElement(state, Json), "jeopardy.grading_incomplete");
        if (state.Categories.SelectMany(c => c.Questions).Any(q => !q.Used))
            return Accept(state with { Phase = "board", ActiveCategoryIndex = null, ActiveQuestionIndex = null,
                ActiveQuestion = null, BuzzedMemberId = null, SecretHolderMemberId = null, HighBidderMemberId = null,
                CurrentWager = 0, LockedOutMemberIds = Array.Empty<string>(), Submissions = Array.Empty<Submission>(),
                DueAt = now.AddSeconds(state.QuestionSelectionSeconds), Revealed = false },
                "jeopardy.board_returned", new { roundIndex = state.RoundIndex, automatic = true });
        var nextRoundIndex = state.RoundIndex + 1;
        if (nextRoundIndex >= state.Rounds.Length)
            return Accept(state with { Phase = "completed", DueAt = null }, "jeopardy.completed", new { });
        var nextRound = state.Rounds[nextRoundIndex];
        return Accept(state with { Phase = "board", RoundIndex = nextRoundIndex, RoundTitle = nextRound.Title,
            IsFinalRound = nextRound.IsFinal, Categories = nextRound.Categories, ActiveCategoryIndex = null,
            ActiveQuestionIndex = null, ActiveQuestion = null, BuzzedMemberId = null, SecretHolderMemberId = null,
            HighBidderMemberId = null, CurrentWager = 0, LockedOutMemberIds = Array.Empty<string>(),
            Submissions = Array.Empty<Submission>(), DueAt = now.AddSeconds(state.QuestionSelectionSeconds), Revealed = false },
            "jeopardy.round_started", new { roundIndex = nextRoundIndex, title = nextRound.Title, isFinal = nextRound.IsFinal, automatic = true });
    }

    private static IEnumerable<Round> ReadRounds(GameContentPackSnapshot pack)
    {
        if (pack.Payload is not JsonElement payload) yield break;
        if (payload.TryGetProperty("rounds", out var rounds) && rounds.ValueKind == JsonValueKind.Array)
        {
            foreach (var round in rounds.EnumerateArray())
            {
                if (!round.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String ||
                    !round.TryGetProperty("categories", out var categories)) continue;
                yield return new Round(title.GetString()!, ReadCategories(categories).ToArray(), false);
            }
        }
        else if (payload.TryGetProperty("categories", out var legacy))
            yield return new Round("Раунд 1", ReadCategories(legacy).ToArray(), false);

        if (payload.TryGetProperty("finalRound", out var final) && final.ValueKind == JsonValueKind.Object &&
            final.TryGetProperty("title", out var finalTitle) && finalTitle.ValueKind == JsonValueKind.String &&
            final.TryGetProperty("question", out var finalQuestion))
        {
            var category = new Category(finalTitle.GetString()!, [ReadQuestion(finalQuestion)]);
            yield return new Round(finalTitle.GetString()!, [category], true);
        }
    }

    private static IEnumerable<Category> ReadCategories(JsonElement list)
    {
        if (list.ValueKind != JsonValueKind.Array) yield break;
        foreach (var category in list.EnumerateArray())
        {
            if (!category.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String ||
                !category.TryGetProperty("questions", out var questions) || questions.ValueKind != JsonValueKind.Array) continue;
            var parsed = questions.EnumerateArray().Select(ReadQuestion).ToArray();
            if (parsed.Length > 0) yield return new Category(title.GetString()!, parsed);
        }
    }

    private static Question ReadQuestion(JsonElement q)
    {
        var media = q.TryGetProperty("media", out var m) ? m.Clone() : JsonSerializer.SerializeToElement(Array.Empty<object>());
        var answerMedia = q.TryGetProperty("answerMedia", out var am) ? am.Clone() : JsonSerializer.SerializeToElement(Array.Empty<object>());
        return new Question(GetString(q, "prompt"), GetString(q, "answer"), IntValue(q, "points", 100),
            GetStringOrNull(q, "explanation"), GetString(q, "type", "button"), media, answerMedia, false);
    }

    private static string NormalizeType(string type) => type is "wager" or "secret" or "all" or "allWager" ? type : "button";
    private static string GetString(JsonElement value, string name, string fallback = "") =>
        value.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;
    private static string? GetStringOrNull(JsonElement value, string name) =>
        value.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static GameStartResult StartReject(string error) => new(false, error, JsonDocument.Parse("{}").RootElement.Clone(), Array.Empty<GameEvent>());
    private static GameCommandResult Reject(JsonElement state, string error) => new(false, error, state.Clone(), Array.Empty<GameEvent>());
    private static GameCommandResult Accept(State state, string eventType, object payload) =>
        new(true, null, JsonSerializer.SerializeToElement(state, Json), [new(eventType, JsonSerializer.SerializeToElement(payload))]);
    private static bool TryInt(JsonElement value, string name, out int result)
    {
        result = 0;
        return value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var v) &&
            v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out result);
    }
    private static bool TryString(JsonElement value, string name, out string result)
    {
        result = "";
        return value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var v) &&
            v.ValueKind == JsonValueKind.String && (result = v.GetString() ?? "").Length > 0;
    }
    private static bool TryBool(JsonElement value, string name, out bool result)
    {
        result = false;
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out var v) ||
            v.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        result = v.GetBoolean();
        return true;
    }
    private static bool Int(JsonElement value, string name, int min, int max) => TryInt(value, name, out var n) && n >= min && n <= max;
    private static bool Bool(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False;
    private static int IntValue(JsonElement value, string name, int fallback) => TryInt(value, name, out var n) ? n : fallback;
    private static bool BoolValue(JsonElement value, string name, bool fallback) =>
        value.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;

    private sealed record Round(string Title, Category[] Categories, bool IsFinal);
    private sealed record Category(string Title, Question[] Questions);
    private sealed record Question(string Prompt, string Answer, int Points, string? Explanation, string Type,
        JsonElement Media, JsonElement AnswerMedia, bool Used);
    private sealed record Contestant(string MemberId, string DisplayName, int Score);
    private sealed record Submission(string MemberId, string Answer, int Wager, bool? Correct, bool? Reserved);
    private sealed record State(string Phase, Round[] Rounds, int RoundIndex, string RoundTitle, bool IsFinalRound,
        Category[] Categories, Contestant[] Contestants, int? ActiveCategoryIndex, int? ActiveQuestionIndex,
        Question? ActiveQuestion, string? BuzzedMemberId, string? SecretHolderMemberId, string? HighBidderMemberId,
        int CurrentWager, string[] LockedOutMemberIds, Submission[] Submissions, DateTimeOffset? DueAt,
        int BuzzWindowSeconds, int AnswerWindowSeconds, bool WrongAnswerPenalty, bool Revealed,
        string? PausedPhase = null, int? PausedRemainingSeconds = null,
        int QuestionSelectionSeconds = 20, bool AllowFalseStarts = false, int AnswerRevealSeconds = 5);
}
