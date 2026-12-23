using System.Text.Json;
using OkParty.Contracts.Games;
using OkParty.Contracts.Content;

namespace OkParty.Api.Games;

public sealed class WhoAmIGameModule : IGameModule, IGameDefinition
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private static readonly JsonElement Defaults = JsonDocument.Parse("""{"limitAttempts":true,"maxAttempts":5,"showHints":true}""").RootElement.Clone();
    private static readonly JsonElement Schema = JsonDocument.Parse("""{"type":"object","additionalProperties":false,"properties":{"limitAttempts":{"type":"boolean"},"maxAttempts":{"type":"integer","minimum":1,"maximum":20},"showHints":{"type":"boolean"}}}""").RootElement.Clone();

    public string GameId => "whoami";
    public int ContractVersion => 1;
    public GameDefinitionDescriptor Definition { get; } = new("whoami", 1, "Кто я?", "Угадывай персонажа или предмет на своей карточке, задавая вопросы другим игрокам.", 2, 24,
        GameCapability.HostMayPlay | GameCapability.ContentPacks, Array.Empty<GameRoleDefinition>(), new[] { "whoami.identities" });
    public JsonElement DefaultSettings => Defaults;
public GameSetupValidation ValidateSetup(GameSetupRequest request)
    {
        var settings = request.Settings.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? Defaults : request.Settings;
        if (settings.ValueKind != JsonValueKind.Object) return GameSetupValidation.Reject("game.settings_must_be_object");
        var max = 5;
        if (settings.TryGetProperty("maxAttempts", out var a) && (a.ValueKind != JsonValueKind.Number || !a.TryGetInt32(out max)))
            return GameSetupValidation.Reject("whoami.settings_invalid");
        var limitAttempts = true;
        if (settings.TryGetProperty("limitAttempts", out var l))
        {
            if (l.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return GameSetupValidation.Reject("whoami.settings_invalid");
            limitAttempts = l.GetBoolean();
        }
        var hints = true;
        if (settings.TryGetProperty("showHints", out var h))
        {
            if (h.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return GameSetupValidation.Reject("whoami.settings_invalid");
            hints = h.GetBoolean();
        }
        if (max is < 1 or > 20) return GameSetupValidation.Reject("whoami.settings_invalid");
        return GameSetupValidation.Accept(JsonSerializer.SerializeToElement(new { limitAttempts, maxAttempts = max, showHints = hints }));
    }

    public GameStartResult Start(GameStartContext context, JsonElement settings)
    {
        if (context.Participants.Count is < 2 or > 24) return StartReject("whoami.requires_two_to_twenty_four_players");
        var pack = context.ContentPacks?.FirstOrDefault(x => x.ContentTypeId == "whoami.identities");
        var packWords = new List<string>();
        if (pack?.Payload is JsonElement payload && payload.TryGetProperty("identities", out var values) && values.ValueKind == JsonValueKind.Array)
            packWords = values.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString()?.Trim()).Where(x => !string.IsNullOrWhiteSpace(x)).Cast<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var players = context.Participants.Select(p => new Player(p.MemberId, p.DisplayName, null, false, 0)).ToArray();
        var max = settings.TryGetProperty("maxAttempts", out var a) && a.TryGetInt32(out var parsed) ? parsed : 5;
        var hints = !settings.TryGetProperty("showHints", out var h) || h.ValueKind == JsonValueKind.True;
        var limit = !settings.TryGetProperty("limitAttempts", out var l) || l.ValueKind == JsonValueKind.True;
        var state = new State("preparing", players, max, hints, limit, null, null, packWords.ToArray(), packWords.Count > 0);
        return new(true, null, JsonSerializer.SerializeToElement(state, Options),
            [new("whoami.preparation_started", JsonSerializer.SerializeToElement(new { playerCount = players.Length, hasPackWords = packWords.Count > 0 }))]);
    }

    public GameCommandResult HandleCommand(JsonElement state, GameCommandContext context, string commandType, JsonElement payload)
    {
        var current = state.Deserialize<State>(Options);
        if (current is null) return Reject(state, "whoami.invalid_state");
        if (current.Phase == "completed") return Reject(state, "whoami.completed");

        if (commandType == "whoami.submit-word")
        {
            if (current.Phase != "preparing") return Reject(state, "whoami.preparation_closed");
            var index = Array.FindIndex(current.Players, x => x.MemberId == context.MemberId);
            if (index < 0) return Reject(state, "platform.not_a_participant");
            if (current.Players[index].SubmittedWord is not null) return Reject(state, "whoami.word_already_submitted");

            string? word = null;
            var fromPack = payload.TryGetProperty("fromPack", out var fromPackValue) && fromPackValue.ValueKind == JsonValueKind.True;
            if (fromPack)
            {
                if (current.PackWords is not { Length: > 0 }) return Reject(state, "whoami.pack_words_unavailable");
                word = current.PackWords[Random.Shared.Next(current.PackWords.Length)];
                current = current with
                {
                    PackWords = current.PackWords.Where(candidate => !string.Equals(candidate, word, StringComparison.OrdinalIgnoreCase)).ToArray(),
                    HasPackWords = current.PackWords.Length > 1
                };
            }
            else if (payload.TryGetProperty("word", out var wordValue) && wordValue.ValueKind == JsonValueKind.String)
                word = wordValue.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(word)) return Reject(state, "whoami.word_required");
            if (word.Length > 120) return Reject(state, "whoami.word_too_long");
            if (current.Players.Any(existing => existing.MemberId != context.MemberId &&
                string.Equals(existing.SubmittedWord, word, StringComparison.OrdinalIgnoreCase)))
                return Reject(state, "whoami.word_already_used");
            if (!fromPack)
            {
                var remainingPackWords = (current.PackWords ?? Array.Empty<string>())
                    .Where(candidate => !string.Equals(candidate, word, StringComparison.OrdinalIgnoreCase)).ToArray();
                current = current with { PackWords = remainingPackWords, HasPackWords = remainingPackWords.Length > 0 };
            }

            var players = current.Players.ToArray();
            players[index] = players[index] with { SubmittedWord = word, HasSubmitted = true };
            var ready = players.Count(x => x.SubmittedWord is not null);
            if (ready == players.Length)
            {
                var order = Enumerable.Range(0, players.Length).ToArray();
                for (var i = order.Length - 1; i > 0; i--)
                {
                    var j = Random.Shared.Next(i + 1);
                    (order[i], order[j]) = (order[j], order[i]);
                }
                var submittedWords = players.Select(player => player.SubmittedWord).ToArray();
                for (var i = 0; i < order.Length; i++)
                {
                    var giver = order[i];
                    var receiver = order[(i + 1) % order.Length];
                    players[receiver] = players[receiver] with { Identity = submittedWords[giver], SubmittedWord = null, HasSubmitted = false };
                }
                var playing = current with { Phase = "playing", Players = players, PackWords = Array.Empty<string>() };
                return Accept(playing, "whoami.game_started", new { playerCount = players.Length });
            }

            var preparing = current with { Players = players };
            return Accept(preparing, "whoami.word_submitted", new { memberId = context.MemberId, ready, total = players.Length });
        }

        if (commandType == "whoami.host.reveal")
        {
            if (context.Role != "Host") return Reject(state, "platform.host_only");
            if (current.Phase != "playing") return Reject(state, "whoami.game_not_started");
            return Accept(current with { Phase = "completed" }, "whoami.revealed", new { });
        }

        if (commandType != "whoami.guess") return Reject(state, "platform.unknown_command");
        if (current.Phase != "playing") return Reject(state, "whoami.game_not_started");
        var playerIndex = Array.FindIndex(current.Players, x => x.MemberId == context.MemberId);
        if (playerIndex < 0) return Reject(state, "platform.not_a_participant");
        var player = current.Players[playerIndex];
        if (player.Guessed || player.Lost) return Reject(state, "whoami.already_guessed");
        if (current.LimitAttempts && player.Attempts >= current.MaxAttempts) return Reject(state, "whoami.attempts_exhausted");
        if (!payload.TryGetProperty("guess", out var guessValue) || guessValue.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(guessValue.GetString()))
            return Reject(state, "whoami.guess_required");

        var guess = guessValue.GetString()!.Trim();
        if (guess.Length > 100) return Reject(state, "whoami.guess_too_long");
        var correct = string.Equals(guess, player.Identity, StringComparison.OrdinalIgnoreCase);
        var attempts = player.Attempts + 1;
        var lost = !correct && current.LimitAttempts && attempts >= current.MaxAttempts;
        var orderNumber = correct ? current.Players.Count(x => x.Guessed) + 1 : (int?)null;
        var nextPlayers = current.Players.ToArray();
        nextPlayers[playerIndex] = player with { Guessed = correct, Lost = lost, Attempts = attempts, LastGuess = guess, GuessOrder = orderNumber };
        var finished = nextPlayers.All(x => x.Guessed || x.Lost);
        const int maxVisibleGuessHistory = 100;
        var history = (current.GuessHistory ?? Array.Empty<GuessEntry>())
            .Append(new GuessEntry(context.MemberId, player.DisplayName, guess, correct, attempts, orderNumber, lost))
            .TakeLast(maxVisibleGuessHistory).ToArray();
        var next = current with { Players = nextPlayers, GuessHistory = history, Phase = finished ? "completed" : "playing",
            WinnerMemberId = correct ? context.MemberId : current.WinnerMemberId };
        return Accept(next, lost ? "whoami.player_lost" : correct ? "whoami.guess_correct" : "whoami.guess_wrong",
            new { memberId = context.MemberId, displayName = player.DisplayName, guess, correct, lost, attempts, order = orderNumber, completed = finished });
    }

    public JsonElement ProjectState(JsonElement state, GameViewer viewer)
    {
        var current = state.Deserialize<State>(Options);
        if (current is null) return state.Clone();
        var bigScreen = viewer.Role == "BigScreen";
        var projected = current with
        {
            Players = current.Players.Select(p => p with
            {
                SubmittedWord = null,
                Identity = current.Phase == "preparing" ? null :
                    bigScreen ? (p.Guessed || current.Phase == "completed" ? p.Identity : null) :
                    p.MemberId != viewer.MemberId || p.Guessed || current.Phase == "completed" || p.Lost ? p.Identity : null,
                Hint = !bigScreen && p.MemberId == viewer.MemberId && current.ShowHints &&
                    current.Phase == "playing" && !p.Guessed && !p.Lost && !string.IsNullOrEmpty(p.Identity)
                    ? p.Identity[..1].ToUpperInvariant() + "…" : null
            }).ToArray(),
            PackWords = Array.Empty<string>(),
            GuessHistory = bigScreen ? current.GuessHistory ?? Array.Empty<GuessEntry>() : null
        };
        return JsonSerializer.SerializeToElement(projected, Options);
    }

    private static GameStartResult StartReject(string code) => new(false, code, JsonDocument.Parse("{}").RootElement.Clone(), []);
    private static GameCommandResult Reject(JsonElement state, string code) => new(false, code, state, []);
    private static GameCommandResult Accept(State state, string type, object payload) =>
        new(true, null, JsonSerializer.SerializeToElement(state, Options), [new(type, JsonSerializer.SerializeToElement(payload))]);

    private sealed record Player(string MemberId, string DisplayName, string? Identity, bool Guessed, int Attempts,
        string? LastGuess = null, int? GuessOrder = null, bool Lost = false, string? SubmittedWord = null,
        bool HasSubmitted = false, string? Hint = null);
    private sealed record GuessEntry(string MemberId, string DisplayName, string Guess, bool Correct, int Attempt, int? Order, bool Eliminated = false);
    private sealed record State(string Phase, Player[] Players, int MaxAttempts, bool ShowHints, bool LimitAttempts,
        string? WinnerMemberId, GuessEntry[]? GuessHistory = null, string[]? PackWords = null, bool HasPackWords = false);
}

public sealed class WhoAmIIdentitiesContentType : IContentTypeDefinition
{
    public ContentTypeDescriptor Descriptor { get; } = new("whoami.identities", "Кто я? — карточки",
        "Список персонажей, предметов или понятий для игры «Кто я?».", 1, "identity-list");

    public ContentValidationResult Validate(JsonElement payload, int schemaVersion)
    {
        if (schemaVersion != 1 || payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("identities", out var values) || values.ValueKind != JsonValueKind.Array ||
            values.GetArrayLength() is < 2 or > 500) return ContentValidationResult.Reject("content.whoami.identities_invalid");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in values.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) return ContentValidationResult.Reject("content.whoami.identity_invalid");
            var value = item.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(value) || value.Length > 120 || !seen.Add(value))
                return ContentValidationResult.Reject("content.whoami.identity_invalid");
        }
        return ContentValidationResult.Accept();
    }
}