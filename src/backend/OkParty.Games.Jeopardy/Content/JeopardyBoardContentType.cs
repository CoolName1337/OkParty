using System.Text.Json;
using OkParty.Contracts.Content;

namespace OkParty.Games.Jeopardy.Content;

/// <summary>Validated, versioned Jeopardy packs with rounds, question mechanics and shared media references.</summary>
public sealed class JeopardyBoardContentType : IContentTypeDefinition
{
    private static readonly HashSet<string> QuestionTypes = new(StringComparer.Ordinal)
        { "button", "wager", "secret", "all", "allWager" };

    public ContentTypeDescriptor Descriptor { get; } = new(
        "jeopardy.board", "Своя игра — табло",
        "Раунды, категории, вопросы, игровые механики и медиафайлы.", 1, "jeopardy-board-editor");

    public ContentValidationResult Validate(JsonElement payload, int schemaVersion)
    {
        if (schemaVersion != 1) return ContentValidationResult.Reject("content.schema_version_unsupported");
        if (payload.ValueKind != JsonValueKind.Object) return ContentValidationResult.Reject("content.jeopardy.payload_invalid");

        // Backwards compatibility: v1 packs created before rounds existed are treated as one round.
        JsonElement rounds;
        if (payload.TryGetProperty("rounds", out var suppliedRounds))
            rounds = suppliedRounds;
        else if (payload.TryGetProperty("categories", out var legacyCategories))
        {
            using var legacy = JsonDocument.Parse(JsonSerializer.Serialize(new[] { new { title = "Раунд 1", categories = legacyCategories } }));
            return ValidateRounds(legacy.RootElement, payload);
        }
        else return ContentValidationResult.Reject("content.jeopardy.rounds_invalid");

        return ValidateRounds(rounds, payload);
    }

    private static ContentValidationResult ValidateRounds(JsonElement rounds, JsonElement payload)
    {
        if (rounds.ValueKind != JsonValueKind.Array || rounds.GetArrayLength() is < 1 or > 5)
            return ContentValidationResult.Reject("content.jeopardy.rounds_invalid");

        var roundNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var round in rounds.EnumerateArray())
        {
            if (round.ValueKind != JsonValueKind.Object || !round.TryGetProperty("title", out var roundTitle) || roundTitle.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(roundTitle.GetString()) || roundTitle.GetString()!.Length > 80 ||
                !roundNames.Add(roundTitle.GetString()!.Trim()) ||
                !round.TryGetProperty("categories", out var categories) || categories.ValueKind != JsonValueKind.Array ||
                categories.GetArrayLength() is < 1 or > 7)
                return ContentValidationResult.Reject("content.jeopardy.round_invalid");

            var categoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var category in categories.EnumerateArray())
            {
                if (category.ValueKind != JsonValueKind.Object || !category.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(title.GetString()) || title.GetString()!.Length > 80 ||
                    !categoryNames.Add(title.GetString()!.Trim()) ||
                    !category.TryGetProperty("questions", out var questions) || questions.ValueKind != JsonValueKind.Array ||
                    questions.GetArrayLength() is < 1 or > 10)
                    return ContentValidationResult.Reject("content.jeopardy.category_invalid");
                foreach (var question in questions.EnumerateArray())
                    if (!ValidQuestion(question)) return ContentValidationResult.Reject("content.jeopardy.question_invalid");
            }
        }

        if (payload.TryGetProperty("finalRound", out var finalRound) && finalRound.ValueKind is not (JsonValueKind.Null or JsonValueKind.False))
        {
            if (finalRound.ValueKind != JsonValueKind.Object ||
                !finalRound.TryGetProperty("title", out var finalTitle) || finalTitle.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(finalTitle.GetString()) ||
                !finalRound.TryGetProperty("question", out var finalQuestion) || !ValidQuestion(finalQuestion))
                return ContentValidationResult.Reject("content.jeopardy.final_round_invalid");
        }
        return ContentValidationResult.Accept();
    }

    private static bool ValidQuestion(JsonElement question)
    {
        if (question.ValueKind != JsonValueKind.Object ||
            !question.TryGetProperty("points", out var value) || !value.TryGetInt32(out var amount) ||
            amount is < 1 or > 100000 ||
            !Text(question, "prompt", 2000) || !Text(question, "answer", 1000))
            return false;

        if (question.TryGetProperty("type", out var type) &&
            (type.ValueKind != JsonValueKind.String || !QuestionTypes.Contains(type.GetString() ?? "")))
            return false;

        foreach (var optional in new[] { "explanation" })
            if (question.TryGetProperty(optional, out var text) && text.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                return false;

        foreach (var mediaName in new[] { "media", "answerMedia" })
        {
            if (!question.TryGetProperty(mediaName, out var media)) continue;
            if (media.ValueKind != JsonValueKind.Array || media.GetArrayLength() > 10) return false;
            foreach (var asset in media.EnumerateArray())
                if (asset.ValueKind != JsonValueKind.Object ||
                    !asset.TryGetProperty("mediaAssetId", out var id) || id.ValueKind != JsonValueKind.String ||
                    !Guid.TryParse(id.GetString(), out _))
                    return false;
        }
        return true;
    }

    private static bool Text(JsonElement value, string name, int max) =>
        value.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(text.GetString()) && text.GetString()!.Length <= max;
}
