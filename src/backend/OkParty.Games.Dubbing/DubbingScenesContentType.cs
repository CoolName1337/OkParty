using System.Text.Json;
using OkParty.Contracts.Content;

namespace OkParty.Games.Dubbing;

/// <summary>Versioned dubbing scenes, dialogue, role metadata and media references.</summary>
public sealed class DubbingScenesContentType : IContentTypeDefinition
{
    public ContentTypeDescriptor Descriptor { get; } = new(
        "dubbing.scenes", "Дубляж — сцены",
        "Видеосцены, роли, реплики и исходные медиа для озвучки.", 1, "dubbing-scene-editor");

    public ContentValidationResult Validate(JsonElement payload, int schemaVersion)
    {
        if (schemaVersion != 1) return ContentValidationResult.Reject("content.schema_version_unsupported");
        if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("scenes", out var scenes) ||
            scenes.ValueKind != JsonValueKind.Array || scenes.GetArrayLength() is < 1 or > 50)
            return ContentValidationResult.Reject("content.dubbing.scenes_invalid");
        foreach (var scene in scenes.EnumerateArray())
        {
            if (!Text(scene, "id", 80) || !Text(scene, "title", 120) ||
                !scene.TryGetProperty("roles", out var roles) || roles.ValueKind != JsonValueKind.Array ||
                roles.GetArrayLength() is < 1 or > 32 ||
                !scene.TryGetProperty("lines", out var lines) || lines.ValueKind != JsonValueKind.Array ||
                lines.GetArrayLength() is < 1 or > 500)
                return ContentValidationResult.Reject("content.dubbing.scene_invalid");
            var roleIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var role in roles.EnumerateArray())
                if (!Text(role, "id", 80) || !Text(role, "name", 80) || !roleIds.Add(role.GetProperty("id").GetString()!))
                    return ContentValidationResult.Reject("content.dubbing.role_invalid");
            foreach (var line in lines.EnumerateArray())
            {
                if (!Text(line, "id", 80) || !Text(line, "roleId", 80) || !Text(line, "text", 2000) ||
                    !roleIds.Contains(line.GetProperty("roleId").GetString()!))
                    return ContentValidationResult.Reject("content.dubbing.line_invalid");
                if (line.TryGetProperty("startMs", out var start) && (!start.TryGetInt32(out var s) || s < 0))
                    return ContentValidationResult.Reject("content.dubbing.timestamp_invalid");
                if (line.TryGetProperty("endMs", out var end) && (!end.TryGetInt32(out var e) || e < 0))
                    return ContentValidationResult.Reject("content.dubbing.timestamp_invalid");
            }
            if (!scene.TryGetProperty("video", out var video) || video.ValueKind != JsonValueKind.Object ||
                !video.TryGetProperty("mediaAssetId", out var mediaId) || !Guid.TryParse(mediaId.GetString(), out _))
                return ContentValidationResult.Reject("content.dubbing.video_required");
        }
        return ContentValidationResult.Accept();
    }

    private static bool Text(JsonElement value, string key, int max) =>
        value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(item.GetString()) && item.GetString()!.Length <= max;
}
