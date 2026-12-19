using System.Text.Json;
using OkParty.Contracts.Content;

namespace OkParty.Api.Content;

public sealed class ContentTypeRegistry(IEnumerable<IContentTypeDefinition> definitions)
{
    private readonly IReadOnlyDictionary<string, IContentTypeDefinition> _definitions =
        definitions.ToDictionary(x => x.Descriptor.ContentTypeId, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ContentTypeDescriptor> GetAll() =>
        _definitions.Values.Select(x => x.Descriptor).OrderBy(x => x.ContentTypeId).ToArray();

    public IContentTypeDefinition? Find(string contentTypeId) => _definitions.GetValueOrDefault(contentTypeId);
}

public sealed class AliasWordsContentType : IContentTypeDefinition
{
    public ContentTypeDescriptor Descriptor { get; } = new("alias.words", "Alias — набор слов",
        "Слова и необязательные метаданные для игры Alias.", 1, "word-list");

    public ContentValidationResult Validate(JsonElement payload, int schemaVersion)
    {
        if (schemaVersion != Descriptor.CurrentSchemaVersion)
            return ContentValidationResult.Reject("content.schema_version_unsupported");
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("words", out var words) || words.ValueKind != JsonValueKind.Array)
            return ContentValidationResult.Reject("content.alias.words_required");
        if (words.GetArrayLength() is < 1 or > 10000)
            return ContentValidationResult.Reject("content.alias.word_count_invalid");

        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var word in words.EnumerateArray())
        {
            if (word.ValueKind != JsonValueKind.Object ||
                !word.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
                return ContentValidationResult.Reject("content.alias.word_invalid");
            var value = text.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(value) || value.Length > 120)
                return ContentValidationResult.Reject("content.alias.word_invalid");
            if (!unique.Add(value))
                return ContentValidationResult.Reject("content.alias.duplicate_word");
            if (word.TryGetProperty("difficulty", out var difficulty) && difficulty.ValueKind != JsonValueKind.String)
                return ContentValidationResult.Reject("content.alias.difficulty_invalid");
            if (word.TryGetProperty("category", out var category) &&
                (category.ValueKind != JsonValueKind.String || (category.GetString()?.Length ?? 0) > 60))
                return ContentValidationResult.Reject("content.alias.category_invalid");
            if (word.TryGetProperty("forbiddenWords", out var forbidden))
            {
                if (forbidden.ValueKind != JsonValueKind.Array || forbidden.GetArrayLength() > 8)
                    return ContentValidationResult.Reject("content.alias.forbidden_words_invalid");
                var forbiddenUnique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var forbiddenWord in forbidden.EnumerateArray())
                {
                    if (forbiddenWord.ValueKind != JsonValueKind.String)
                        return ContentValidationResult.Reject("content.alias.forbidden_words_invalid");
                    var forbiddenValue = forbiddenWord.GetString()?.Trim();
                    if (string.IsNullOrWhiteSpace(forbiddenValue) || forbiddenValue.Length > 80 || !forbiddenUnique.Add(forbiddenValue))
                        return ContentValidationResult.Reject("content.alias.forbidden_words_invalid");
                }
            }
        }
        return ContentValidationResult.Accept();
    }
}
