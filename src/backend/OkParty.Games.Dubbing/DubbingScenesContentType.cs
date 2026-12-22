using System.Text.Json;
using OkParty.Contracts.Content;

namespace OkParty.Games.Dubbing;

/// <summary>Versioned dubbing scene, dialogue, role metadata and media references.</summary>
public sealed class DubbingScenesContentType : IContentTypeDefinition
{
    public ContentTypeDescriptor Descriptor { get; } = new(
        "dubbing.scenes", "Дубляж — сцена",
        "Одна видеосцена, роли, реплики и исходное медиа для озвучки.", 1, "dubbing-scene-editor");

    public ContentValidationResult Validate(JsonElement payload, int schemaVersion)
    {
        if (schemaVersion != 1) return ContentValidationResult.Reject("content.schema_version_unsupported");
        if (payload.ValueKind != JsonValueKind.Object)
            return ContentValidationResult.Reject("content.dubbing.scene_invalid");

        // New documents contain exactly one scene. Keep reading the legacy array
        // shape so packs created before the editor redesign remain playable.
        if (payload.TryGetProperty("scene", out var scene))
            return ValidateScene(scene);

        if (!payload.TryGetProperty("scenes", out var scenes) ||
            scenes.ValueKind != JsonValueKind.Array || scenes.GetArrayLength() is < 1 or > 50)
            return ContentValidationResult.Reject("content.dubbing.scenes_invalid");

        foreach (var legacyScene in scenes.EnumerateArray())
        {
            var result = ValidateScene(legacyScene);
            if (!result.IsValid) return result;
        }

        return ContentValidationResult.Accept();
    }

    private static ContentValidationResult ValidateScene(JsonElement scene)
    {
        if (scene.ValueKind != JsonValueKind.Object ||
            !Text(scene, "id", 80) || !Text(scene, "title", 120) ||
            !scene.TryGetProperty("roles", out var roles) || roles.ValueKind != JsonValueKind.Array ||
            roles.GetArrayLength() is < 1 or > 32 ||
            !scene.TryGetProperty("lines", out var lines) || lines.ValueKind != JsonValueKind.Array ||
            lines.GetArrayLength() is < 1 or > 500)
            return ContentValidationResult.Reject("content.dubbing.scene_invalid");

        var roleIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in roles.EnumerateArray())
            if (!Text(role, "id", 80) || !Text(role, "name", 80) ||
                !roleIds.Add(role.GetProperty("id").GetString()!))
                return ContentValidationResult.Reject("content.dubbing.role_invalid");

        var lineIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines.EnumerateArray())
        {
            if (!Text(line, "id", 80) || !lineIds.Add(line.GetProperty("id").GetString()!) ||
                !Text(line, "roleId", 80) || !Text(line, "text", 2000) ||
                !roleIds.Contains(line.GetProperty("roleId").GetString()!))
                return ContentValidationResult.Reject("content.dubbing.line_invalid");

            var startMs = 0;
            var endMs = 0;
            if (line.TryGetProperty("startMs", out var start) &&
                (!start.TryGetInt32(out startMs) || startMs < 0))
                return ContentValidationResult.Reject("content.dubbing.timestamp_invalid");
            if (line.TryGetProperty("endMs", out var end) &&
                (!end.TryGetInt32(out endMs) || endMs < 0))
                return ContentValidationResult.Reject("content.dubbing.timestamp_invalid");
            if (endMs < startMs)
                return ContentValidationResult.Reject("content.dubbing.timestamp_range_invalid");
        }

        if (!scene.TryGetProperty("video", out var video) || video.ValueKind != JsonValueKind.Object ||
            !video.TryGetProperty("mediaAssetId", out var mediaId) || !Guid.TryParse(mediaId.GetString(), out _))
            return ContentValidationResult.Reject("content.dubbing.video_required");

        if (scene.TryGetProperty("previewImage", out var previewImage) &&
            (previewImage.ValueKind != JsonValueKind.String ||
             !previewImage.GetString()!.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal) ||
             previewImage.GetString()!.Length > 180_000))
            return ContentValidationResult.Reject("content.dubbing.preview_invalid");

        if (scene.TryGetProperty("audio", out var audio))
        {
            if (audio.ValueKind != JsonValueKind.Object)
                return ContentValidationResult.Reject("content.dubbing.audio_invalid");
            foreach (var key in new[] { "background", "dialogue" })
                if (audio.TryGetProperty(key, out var track) && track.ValueKind != JsonValueKind.Null &&
                    (track.ValueKind != JsonValueKind.Object ||
                     !track.TryGetProperty("mediaAssetId", out var trackId) ||
                     trackId.ValueKind != JsonValueKind.String ||
                     !Guid.TryParse(trackId.GetString(), out _)))
                    return ContentValidationResult.Reject("content.dubbing.audio_invalid");
            foreach (var key in new[] { "backgroundMediaAssetId", "dialogueMediaAssetId" })
                if (audio.TryGetProperty(key, out var asset) && asset.ValueKind != JsonValueKind.Null &&
                    (asset.ValueKind != JsonValueKind.String || !Guid.TryParse(asset.GetString(), out _)))
                    return ContentValidationResult.Reject("content.dubbing.audio_invalid");
            if (audio.TryGetProperty("backgroundVolume", out var backgroundVolume) &&
                (backgroundVolume.ValueKind != JsonValueKind.Number ||
                 !backgroundVolume.TryGetDouble(out var volume) || volume is < 0 or > 1.5))
                return ContentValidationResult.Reject("content.dubbing.audio_volume_invalid");
        }

        return ContentValidationResult.Accept();
    }

    private static bool Text(JsonElement value, string key, int max) =>
        value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(item.GetString()) && item.GetString()!.Length <= max;
}
