using System.Text.Json;
using OkParty.Contracts.Content;

namespace OkParty.Games.Jeopardy.Content;

/// <summary>Validated, versioned Jeopardy boards. Media is referenced by asset ID, never embedded.</summary>
public sealed class JeopardyBoardContentType : IContentTypeDefinition
{
    public ContentTypeDescriptor Descriptor { get; } = new(
        "jeopardy.board", "Своя игра — табло",
        "Категории, вопросы, стоимость, ответы и медиафайлы для раундов.", 1, "jeopardy-board-editor");

    public ContentValidationResult Validate(JsonElement payload, int schemaVersion)
    {
        if (schemaVersion != 1) return ContentValidationResult.Reject("content.schema_version_unsupported");
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("categories", out var categories) ||
            categories.ValueKind != JsonValueKind.Array || categories.GetArrayLength() is < 2 or > 8)
            return ContentValidationResult.Reject("content.jeopardy.categories_invalid");
        var categoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var category in categories.EnumerateArray())
        {
            if (category.ValueKind != JsonValueKind.Object ||
                !category.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(title.GetString()) || title.GetString()!.Length > 80 ||
                !categoryNames.Add(title.GetString()!.Trim()) ||
                !category.TryGetProperty("questions", out var questions) || questions.ValueKind != JsonValueKind.Array ||
                questions.GetArrayLength() is < 3 or > 6)
                return ContentValidationResult.Reject("content.jeopardy.category_invalid");
            var points = new HashSet<int>();
            foreach (var question in questions.EnumerateArray())
            {
                if (question.ValueKind != JsonValueKind.Object ||
                    !question.TryGetProperty("points", out var value) || !value.TryGetInt32(out var amount) ||
                    amount is < 100 or > 10000 || !points.Add(amount) ||
                    !Text(question, "prompt", 1000) || !Text(question, "answer", 500))
                    return ContentValidationResult.Reject("content.jeopardy.question_invalid");
                if (question.TryGetProperty("explanation", out var explanation) &&
                    explanation.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                    return ContentValidationResult.Reject("content.jeopardy.explanation_invalid");
                if (question.TryGetProperty("media", out var media))
                {
                    if (media.ValueKind != JsonValueKind.Array || media.GetArrayLength() > 10)
                        return ContentValidationResult.Reject("content.jeopardy.media_invalid");
                    foreach (var asset in media.EnumerateArray())
                        if (asset.ValueKind != JsonValueKind.Object ||
                            !asset.TryGetProperty("mediaAssetId", out var id) || id.ValueKind != JsonValueKind.String ||
                            !Guid.TryParse(id.GetString(), out _))
                            return ContentValidationResult.Reject("content.jeopardy.media_reference_invalid");
                }
            }
        }
        return ContentValidationResult.Accept();
    }

    private static bool Text(JsonElement value, string name, int max) =>
        value.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(text.GetString()) && text.GetString()!.Length <= max;
}
