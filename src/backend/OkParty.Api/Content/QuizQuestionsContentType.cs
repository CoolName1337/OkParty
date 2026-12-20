using System.Text.Json;
using OkParty.Contracts.Content;

namespace OkParty.Api.Content;

public sealed class QuizQuestionsContentType : IContentTypeDefinition
{
    public ContentTypeDescriptor Descriptor { get; } = new("quiz.questions", "Квиз — вопросы",
        "Вопросы с вариантами ответов, правильным вариантом и пояснением.", 1, "quiz-question-editor");

    public ContentValidationResult Validate(JsonElement payload, int schemaVersion)
    {
        if (schemaVersion != Descriptor.CurrentSchemaVersion) return ContentValidationResult.Reject("content.schema_version_unsupported");
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("questions", out var questions) ||
            questions.ValueKind != JsonValueKind.Array || questions.GetArrayLength() is < 1 or > 500)
            return ContentValidationResult.Reject("content.quiz.questions_required");
        foreach (var question in questions.EnumerateArray())
        {
            if (question.ValueKind != JsonValueKind.Object ||
                !question.TryGetProperty("prompt", out var prompt) || prompt.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(prompt.GetString()) || prompt.GetString()!.Length > 1000 ||
                !question.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Array ||
                options.GetArrayLength() is < 2 or > 6 ||
                !question.TryGetProperty("correctOptionId", out var correct) || correct.ValueKind != JsonValueKind.String)
                return ContentValidationResult.Reject("content.quiz.question_invalid");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var correctFound = false;
            foreach (var option in options.EnumerateArray())
            {
                if (option.ValueKind != JsonValueKind.Object ||
                    !option.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(id.GetString()) || !ids.Add(id.GetString()!) ||
                    !option.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(text.GetString()) || text.GetString()!.Length > 300)
                    return ContentValidationResult.Reject("content.quiz.option_invalid");
                if (id.GetString() == correct.GetString()) correctFound = true;
            }
            if (!correctFound) return ContentValidationResult.Reject("content.quiz.correct_option_invalid");
            if (question.TryGetProperty("explanation", out var explanation) &&
                explanation.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                return ContentValidationResult.Reject("content.quiz.explanation_invalid");
            if (question.TryGetProperty("media", out var media))
            {
                if (media.ValueKind != JsonValueKind.Array || media.GetArrayLength() > 10)
                    return ContentValidationResult.Reject("content.quiz.media_invalid");
                foreach (var asset in media.EnumerateArray())
                {
                    if (asset.ValueKind != JsonValueKind.Object ||
                        !asset.TryGetProperty("mediaAssetId", out var assetId) ||
                        assetId.ValueKind != JsonValueKind.String ||
                        !Guid.TryParse(assetId.GetString(), out _))
                        return ContentValidationResult.Reject("content.quiz.media_reference_invalid");
                    if (asset.TryGetProperty("altText", out var alt) &&
                        (alt.ValueKind != JsonValueKind.String || (alt.GetString()?.Length ?? 0) > 300))
                        return ContentValidationResult.Reject("content.quiz.media_alt_text_invalid");
                }
            }
        }
        return ContentValidationResult.Accept();
    }
}
