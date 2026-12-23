using System.Text.Json;
using System.Text.Json.Nodes;
using OkParty.Contracts.Games;

namespace OkParty.Games.Dubbing;

/// <summary>Server-authoritative session state for collaborative video dubbing.</summary>
public sealed class DubbingGameModule : IGameModule, IGameDefinition, IGamePresetProvider
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonElement Defaults = JsonDocument.Parse("""
    {"performanceMode":"sequential","participationMode":"by-line","allowPvp":false}
    """).RootElement.Clone();
    private static readonly JsonElement Schema = JsonDocument.Parse("""
    {"type":"object","additionalProperties":false,"properties":{
      "performanceMode":{"enum":["sequential","parallel"]},
      "participationMode":{"enum":["by-line","by-role"]},
      "allowPvp":{"type":"boolean"}
    }}
    """).RootElement.Clone();

    public string GameId => "dubbing";
    string IGamePresetProvider.GameId => GameId;
    public int ContractVersion => 1;
    public GameDefinitionDescriptor Definition { get; } = new(
        "dubbing", 1, "Дубляж",
        "Озвучивайте роли в выбранных сценах, записывайте свои реплики и смотрите общий результат.",
        1, 16, GameCapability.CustomSettings | GameCapability.ContentPacks | GameCapability.GameRoles | GameCapability.HostMayPlay,
        [new("voice-actor", "Актёр озвучки")], ["dubbing.scenes"]);

    public IReadOnlyList<GamePresetDefinition> GetPresets() =>
    [
        new("studio", "Студия дубляжа", "Совместная озвучка сцен.", 1, 16, true, Defaults, Schema)
    ];

    public GameSetupValidation ValidateSetup(GameSetupRequest request, GamePresetDefinition preset)
    {
        if (request.PlayerCount is < 1 or > 16) return GameSetupValidation.Reject("dubbing.player_count_out_of_range");
        if (request.Settings.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null))
            return GameSetupValidation.Reject("game.settings_must_be_object");
        var supplied = request.Settings.ValueKind == JsonValueKind.Object
            ? request.Settings : JsonDocument.Parse("{}").RootElement.Clone();
        var merged = JsonNode.Parse(Defaults.GetRawText())!.AsObject();
        foreach (var p in supplied.EnumerateObject())
        {
            if (!new[] { "performanceMode", "participationMode", "allowPvp", "allowDuplicateRoles", "maxRetakes" }.Contains(p.Name, StringComparer.Ordinal))
                return GameSetupValidation.Reject("game.settings_unknown_property");
            if (p.Name is not ("allowDuplicateRoles" or "maxRetakes")) merged[p.Name] = JsonNode.Parse(p.Value.GetRawText());
        }
        var normalized = JsonSerializer.SerializeToElement(merged);
        if (!TextChoice(normalized, "performanceMode", "sequential", "parallel") ||
            !TextChoice(normalized, "participationMode", "by-line", "by-role") ||
            !Bool(normalized, "allowPvp"))
            return GameSetupValidation.Reject("dubbing.settings_invalid");
        return GameSetupValidation.Accept(preset, normalized);
    }

    public GameStartResult Start(GameStartContext context, JsonElement settings)
    {
        if (context.Participants.Count is < 1 or > 16) return Reject("dubbing.requires_players");
        var packs = context.ContentPacks?.Where(x => x.ContentTypeId == "dubbing.scenes").ToArray() ?? [];
        if (packs.Length != 1) return Reject("dubbing.scene_pack_required");
        var scenes = ReadScenes(packs[0]);
        if (scenes.Length == 0 || scenes.Any(x => x.Roles.Length == 0 || x.Lines.Length == 0))
            return Reject("dubbing.scene_pack_invalid");
        var members = context.Participants.Select(x => new Member(x.MemberId, x.DisplayName, [], 0, 0, [])).ToArray();
        var initialPhase = String(settings, "participationMode", "by-line") == "by-line" ? "recording" : "role-selection";
        var state = new State(initialPhase, scenes, members, 0, 0, 0, null,
            String(settings, "performanceMode", "sequential"), String(settings, "participationMode", "by-line"),
            false,
            int.MaxValue, false, null, []);
        return new(true, null, JsonSerializer.SerializeToElement(state, Json),
            [new("dubbing.started", JsonSerializer.SerializeToElement(new { players = members.Length, scenes = scenes.Length }))]);
    }

    public GameCommandResult HandleCommand(JsonElement state, GameCommandContext context, string commandType, JsonElement payload)
    {
        var current = state.Deserialize<State>(Json);
        if (current is null) return Reject(state, "dubbing.invalid_state");
        var host = context.Role is "Host" or "HostBigScreen";
        if (commandType.StartsWith("dubbing.host.", StringComparison.Ordinal) && !host)
            return Reject(state, "platform.host_only");
        if (current.Phase is "completed") return Reject(state, "dubbing.session_completed");

        if (commandType is "dubbing.host.pause" or "dubbing.host.resume")
        {
            if (commandType.EndsWith("pause", StringComparison.Ordinal))
            {
                if (current.Paused) return Reject(state, "dubbing.already_paused");
                return Accept(current with { Paused = true }, "dubbing.paused");
            }
            if (!current.Paused) return Reject(state, "dubbing.not_paused");
            return Accept(current with { Paused = false }, "dubbing.resumed");
        }
        if (current.Paused) return Reject(state, "dubbing.paused");

        if (commandType == "dubbing.roles.select")
        {
            if (current.ParticipationMode != "by-role" || current.Phase != "role-selection")
                return Reject(state, "dubbing.role_selection_closed");
            if (!payload.TryGetProperty("roleIds", out var roleIds) || roleIds.ValueKind != JsonValueKind.Array)
                return Reject(state, "dubbing.role_ids_required");
            var member = current.Members.SingleOrDefault(x => x.MemberId == context.MemberId);
            if (member is null) return Reject(state, "dubbing.not_a_player");
            var available = current.Scenes[current.SceneIndex].Roles.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            var selected = roleIds.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString()!).Distinct(StringComparer.Ordinal).ToArray();
            if (selected.Any(x => !available.Contains(x))) return Reject(state, "dubbing.invalid_roles");
            if (current.Members.Where(x => x.MemberId != context.MemberId)
                .SelectMany(x => x.RoleIds).Intersect(selected, StringComparer.Ordinal).Any())
                return Reject(state, "dubbing.role_already_taken");
            var updated = current with { Members = current.Members.Select(x => x.MemberId == context.MemberId ? x with { RoleIds = selected } : x).ToArray() };
            return new(true, null, JsonSerializer.SerializeToElement(updated, Json),
                [new("dubbing.roles_selected", JsonSerializer.SerializeToElement(new { memberId = context.MemberId, count = selected.Length }))]);
        }

        if (commandType == "dubbing.host.begin")
        {
            if (current.Phase != "role-selection") return Reject(state, "dubbing.cannot_begin");
            var firstLine = current.Scenes[current.SceneIndex].Lines[0];
            if (current.ParticipationMode == "by-role" &&
                current.Scenes[current.SceneIndex].Lines.Select(x => x.RoleId).Distinct(StringComparer.Ordinal)
                    .Any(roleId => !current.Members.Any(member => member.RoleIds.Contains(roleId, StringComparer.Ordinal))))
                return Reject(state, "dubbing.roles_not_assigned");
            var firstMember = current.ParticipationMode == "by-role"
                ? FindEligibleMemberIndex(current.Members, firstLine, 0)
                : 0;
            if (firstMember < 0) return Reject(state, "dubbing.roles_not_assigned");
            return Accept(current with { Phase = "recording", ActiveMemberIndex = firstMember, ActiveLineIndex = 0 }, "dubbing.recording_started");
        }

        if (commandType == "dubbing.line.claim")
        {
            if (current.ParticipationMode != "by-line" || current.Phase != "recording") return Reject(state, "dubbing.line_claim_unavailable");
            if (!payload.TryGetProperty("lineId", out var claimLine) || claimLine.ValueKind != JsonValueKind.String) return Reject(state, "dubbing.line_id_required");
            var member = current.Members.SingleOrDefault(x => x.MemberId == context.MemberId);
            if (member is null) return Reject(state, "dubbing.not_a_player");
            var lineId = claimLine.GetString()!;
            if (!current.Scenes[current.SceneIndex].Lines.Any(x => x.Id == lineId)) return Reject(state, "dubbing.line_not_found");
            if (current.Members.SelectMany(x => x.Recordings ?? []).Any(x => x.LineId == lineId)) return Reject(state, "dubbing.line_already_recorded");
            var existingClaim = (current.LineClaims ?? []).SingleOrDefault(x => x.LineId == lineId);
            if (existingClaim is not null && existingClaim.MemberId != context.MemberId) return Reject(state, "dubbing.line_already_claimed");
            var claims = (current.LineClaims ?? []).Where(x => x.LineId != lineId)
                .Append(new LineClaim(lineId, member.MemberId, member.DisplayName, context.ReceivedAt)).ToArray();
            return Accept(current with { LineClaims = claims }, "dubbing.line_claimed");
        }

        if (commandType == "dubbing.line.release")
        {
            if (!payload.TryGetProperty("lineId", out var releaseLine) || releaseLine.ValueKind != JsonValueKind.String) return Reject(state, "dubbing.line_id_required");
            var lineId = releaseLine.GetString()!;
            var claim = (current.LineClaims ?? []).SingleOrDefault(x => x.LineId == lineId);
            if (claim is null || claim.MemberId != context.MemberId) return Reject(state, "dubbing.line_not_yours");
            return Accept(current with { LineClaims = (current.LineClaims ?? []).Where(x => x.LineId != lineId).ToArray() }, "dubbing.line_released");
        }

        if (commandType == "dubbing.recording.delete")
        {
            if (current.ParticipationMode != "by-line" || current.Phase != "recording") return Reject(state, "dubbing.recording_delete_unavailable");
            if (!payload.TryGetProperty("lineId", out var deleteLine) || deleteLine.ValueKind != JsonValueKind.String) return Reject(state, "dubbing.line_id_required");
            var member = current.Members.SingleOrDefault(x => x.MemberId == context.MemberId);
            if (member is null) return Reject(state, "dubbing.not_a_player");
            var lineId = deleteLine.GetString()!;
            if (!member.Recordings.Any(x => x.LineId == lineId)) return Reject(state, "dubbing.recording_not_yours");
            var updatedMember = member with { Recordings = member.Recordings.Where(x => x.LineId != lineId).ToArray(), CompletedLines = Math.Max(0, member.CompletedLines - 1) };
            return Accept(current with { Members = current.Members.Select(x => x.MemberId == member.MemberId ? updatedMember : x).ToArray() }, "dubbing.recording_deleted");
        }

        if (commandType == "dubbing.recording.submit")
        {
            if (current.Phase != "recording") return Reject(state, "dubbing.not_recording");
            var member = current.Members.SingleOrDefault(x => x.MemberId == context.MemberId);
            if (member is null) return Reject(state, "dubbing.not_a_player");
            if (!payload.TryGetProperty("mediaAssetId", out var asset) || !Guid.TryParse(asset.GetString(), out var assetId) ||
                !payload.TryGetProperty("lineId", out var line) || line.ValueKind != JsonValueKind.String ||
                !payload.TryGetProperty("durationMs", out var duration) || !duration.TryGetInt32(out var durationMs) ||
                durationMs is < 100 or > 120000)
                return Reject(state, "dubbing.recording_invalid");
            var scene = current.Scenes[current.SceneIndex];
            var targetLine = scene.Lines.SingleOrDefault(x => x.Id == line.GetString());
            if (targetLine is null) return Reject(state, "dubbing.line_not_found");
            if (current.ParticipationMode == "by-role" && !member.RoleIds.Contains(targetLine.RoleId, StringComparer.Ordinal))
                return Reject(state, "dubbing.role_not_assigned");
            if (current.ParticipationMode == "by-line")
            {
                var claim = (current.LineClaims ?? []).SingleOrDefault(x => x.LineId == targetLine.Id);
                if (claim?.MemberId != context.MemberId) return Reject(state, "dubbing.line_not_claimed_by_you");
            }
            if (current.ParticipationMode == "by-role" && current.PerformanceMode == "sequential" && current.Members[current.ActiveMemberIndex].MemberId != context.MemberId)
                return Reject(state, "dubbing.not_your_turn");
            if (current.ParticipationMode == "by-role" && current.PerformanceMode == "sequential" && current.Scenes[current.SceneIndex].Lines[current.ActiveLineIndex].Id != targetLine.Id)
                return Reject(state, "dubbing.line_not_active");
            var prior = member.Recordings.Any(x => x.LineId == targetLine.Id);
            var recording = new Recording(Guid.NewGuid().ToString("N"), assetId, targetLine.Id, durationMs, context.ReceivedAt);
            var updatedMember = member with
            {
                Recordings = member.Recordings.Where(x => x.LineId != targetLine.Id).Append(recording).ToArray(),
                CompletedLines = prior ? member.CompletedLines : member.CompletedLines + 1
            };
            var updated = current with { Members = current.Members.Select(x => x.MemberId == member.MemberId ? updatedMember : x).ToArray(), LineClaims = (current.LineClaims ?? []).Where(x => x.LineId != targetLine.Id).ToArray() };
            return new(true, null, JsonSerializer.SerializeToElement(updated, Json),
                [new("dubbing.recording_submitted", JsonSerializer.SerializeToElement(new { memberId = member.MemberId, lineId = targetLine.Id }))]);
        }

        if (commandType == "dubbing.host.previous")
        {
            if (current.Phase != "recording") return Reject(state, "dubbing.not_recording");
            if (current.ActiveLineIndex <= 0) return Reject(state, "dubbing.first_line");
            var previousLineIndex = current.ActiveLineIndex - 1;
            var previousMemberIndex = current.ActiveMemberIndex;
            if (current.PerformanceMode == "sequential")
            {
                previousMemberIndex = current.ParticipationMode == "by-role"
                    ? FindEligibleMemberIndex(current.Members, current.Scenes[current.SceneIndex].Lines[previousLineIndex], 0)
                    : (current.ActiveMemberIndex - 1 + current.Members.Length) % current.Members.Length;
                if (previousMemberIndex < 0) return Reject(state, "dubbing.roles_not_assigned");
            }
            return Accept(current with { ActiveLineIndex = previousLineIndex, ActiveMemberIndex = previousMemberIndex }, "dubbing.line_rewound");
        }

        if (commandType == "dubbing.host.next")
        {
            if (current.Phase != "recording") return Reject(state, "dubbing.not_recording");
            if (current.ParticipationMode == "by-role" && current.PerformanceMode == "sequential")
            {
                var activeLineId = current.Scenes[current.SceneIndex].Lines[current.ActiveLineIndex].Id;
                var activeLineRecorded = current.Members.Any(member =>
                    member.MemberId == current.Members[current.ActiveMemberIndex].MemberId &&
                    member.Recordings.Any(recording => recording.LineId == activeLineId));
                if (!activeLineRecorded) return Reject(state, "dubbing.current_line_not_recorded");
            }
            var lineCount = current.Scenes[current.SceneIndex].Lines.Length;
            if (current.ActiveLineIndex + 1 < lineCount)
            {
                var nextLineIndex = current.ActiveLineIndex + 1;
                var nextMemberIndex = current.ActiveMemberIndex;
                if (current.PerformanceMode == "sequential")
                {
                    nextMemberIndex = current.ParticipationMode == "by-role"
                        ? FindEligibleMemberIndex(current.Members, current.Scenes[current.SceneIndex].Lines[nextLineIndex],
                            (current.ActiveMemberIndex + 1) % current.Members.Length)
                        : (current.ActiveMemberIndex + 1) % current.Members.Length;
                    if (nextMemberIndex < 0) return Reject(state, "dubbing.roles_not_assigned");
                }
                return Accept(current with { ActiveLineIndex = nextLineIndex, ActiveMemberIndex = nextMemberIndex }, "dubbing.line_advanced");
            }
            if (current.SceneIndex + 1 < current.Scenes.Length)
                return Accept(current with { SceneIndex = current.SceneIndex + 1, ActiveLineIndex = 0, ActiveMemberIndex = 0 }, "dubbing.scene_advanced");
            return Reject(state, "dubbing.use_finish");
        }
        if (commandType == "dubbing.host.finish")
        {
            var requiredLineIds = current.Scenes.SelectMany(x => x.Lines).Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            var completedLineIds = current.Members.SelectMany(x => x.Recordings ?? [])
                .Select(x => x.LineId).Where(requiredLineIds.Contains).ToHashSet(StringComparer.Ordinal);
            if (completedLineIds.Count != requiredLineIds.Count)
                return Reject(state, "dubbing.lines_not_completed");
            return Accept(current with { Phase = "completed", CompletedAt = context.ReceivedAt }, "dubbing.completed");
        }

        return Reject(state, "dubbing.command_unknown");
    }

    public JsonElement ProjectState(JsonElement state, GameViewer viewer)
    {
        var current = state.Deserialize<State>(Json);
        if (current is null) return state.Clone();
        var scene = current.Scenes[current.SceneIndex];
        var isBigScreen = viewer.Role is "BigScreen" or "HostBigScreen";
        var isHost = viewer.Role is "Host" or "HostBigScreen";
        var me = current.Members.SingleOrDefault(x => x.MemberId == viewer.MemberId);
        var visibleLines = scene.Lines.Where(line =>
            isBigScreen || isHost || current.ParticipationMode == "by-line" ||
            me?.RoleIds.Contains(line.RoleId, StringComparer.Ordinal) == true).ToArray();
        var activeLine = scene.Lines.ElementAtOrDefault(current.ActiveLineIndex);
        var canSeeActiveLine = activeLine is not null && (isBigScreen || isHost || current.ParticipationMode == "by-line" || me?.RoleIds.Contains(activeLine.RoleId, StringComparer.Ordinal) == true);
        var totalLineCount = current.Scenes.Sum(x => x.Lines.Length);
        var requiredLineIds = current.Scenes.SelectMany(x => x.Lines).Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var completedLineIds = current.Members.SelectMany(x => x.Recordings ?? [])
            .Select(x => x.LineId).Where(requiredLineIds.Contains).ToHashSet(StringComparer.Ordinal);
        var recordedLineCount = completedLineIds.Count;
        var canFinish = recordedLineCount == totalLineCount;
        var lineStatuses = visibleLines.Select(line =>
        {
            var recording = current.Members.SelectMany(member => (member.Recordings ?? []).Select(take => new { Member = member, Take = take }))
                .FirstOrDefault(x => x.Take.LineId == line.Id);
            var claim = (current.LineClaims ?? []).SingleOrDefault(x => x.LineId == line.Id);
            return new { lineId = line.Id, recordingOwnerMemberId = recording?.Member.MemberId, recordingOwnerName = recording?.Member.DisplayName, claimOwnerMemberId = claim?.MemberId, claimOwnerName = claim?.DisplayName };
        }).ToArray();
        var progress = current.Members.Select(member =>
        {
            var memberTotalLines = current.ParticipationMode == "by-role"
                ? current.Scenes.Sum(item => item.Lines.Count(line => member.RoleIds.Contains(line.RoleId, StringComparer.Ordinal)))
                : totalLineCount;
            return new
            {
                member.MemberId, member.DisplayName, member.CompletedLines,
                totalLines = memberTotalLines,
                percentage = Math.Min(100, (int)Math.Round(member.CompletedLines * 100d / Math.Max(1, memberTotalLines)))
            };
        }).ToArray();
        return JsonSerializer.SerializeToElement(new
        {
            current.Phase, current.SceneIndex, current.ActiveLineIndex, current.ActiveMemberIndex,
            totalLineCount, recordedLineCount, canFinish,
            current.PerformanceMode, current.ParticipationMode, AllowDuplicateRoles = false, MaxRetakes = int.MaxValue, current.Paused,
            scene = new { scene.Id, scene.Title, scene.Video, audio = scene.Audio, roles = scene.Roles, lines = visibleLines },
            scenes = current.Phase == "completed"
                ? current.Scenes.Select((item, index) => new { index, item.Id, item.Title, item.Video, audio = item.Audio, roles = item.Roles, lines = item.Lines }).ToArray()
                : null,
            activeLine = canSeeActiveLine ? activeLine : null,
            members = current.Members.Select(x => new { x.MemberId, x.DisplayName, roleIds = x.RoleIds }),
            progress,
            lineStatuses,
            myRecordings = me?.Recordings ?? [],
            results = current.Phase == "completed" ? progress.OrderByDescending(x => x.percentage).ToArray() : null
        }, Json);
    }

    private static int FindEligibleMemberIndex(Member[] members, Line line, int startIndex)
    {
        if (members.Length == 0) return -1;
        for (var offset = 0; offset < members.Length; offset++)
        {
            var index = (startIndex + offset) % members.Length;
            if (members[index].RoleIds.Contains(line.RoleId, StringComparer.Ordinal)) return index;
        }
        return -1;
    }

    private static GameCommandResult Accept(State state, string eventName) =>
        new(true, null, JsonSerializer.SerializeToElement(state, Json), [new(eventName, JsonSerializer.SerializeToElement(new { state.SceneIndex, state.ActiveLineIndex }))]);
    private static GameCommandResult Reject(JsonElement state, string code) => new(false, code, state.Clone(), []);
    private static GameStartResult Reject(string code) => new(false, code, JsonDocument.Parse("{}").RootElement.Clone(), []);
    private static bool Int(JsonElement x, string key, int min, int max) => x.TryGetProperty(key, out var v) && v.TryGetInt32(out var n) && n >= min && n <= max;
    private static bool Bool(JsonElement x, string key) => x.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False;
    private static bool TextChoice(JsonElement x, string key, params string[] values) => x.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && values.Contains(v.GetString());
    private static string String(JsonElement x, string key, string fallback) => x.TryGetProperty(key, out var v) ? v.GetString() ?? fallback : fallback;
    private static bool BoolValue(JsonElement x, string key) => x.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;
    private static int IntValue(JsonElement x, string key, int fallback) => x.TryGetProperty(key, out var v) && v.TryGetInt32(out var n) ? n : fallback;

    private static Scene[] ReadScenes(GameContentPackSnapshot pack)
    {
        if (pack.Payload is not { } payload || payload.ValueKind != JsonValueKind.Object) return [];

        // Current Studio contract: one content pack is one scene.
        // Legacy packs with a "scenes" array remain readable for existing rooms/content.
        if (payload.TryGetProperty("scene", out var singleScene))
            return [ReadScene(singleScene)];

        if (!payload.TryGetProperty("scenes", out var scenes) || scenes.ValueKind != JsonValueKind.Array)
            return [];

        return scenes.EnumerateArray().Select(ReadScene).ToArray();
    }

    private static Scene ReadScene(JsonElement scene)
    {
        var roles = scene.GetProperty("roles").EnumerateArray()
            .Select(role => new Role(role.GetProperty("id").GetString()!, role.GetProperty("name").GetString()!))
            .ToArray();
        var lines = scene.GetProperty("lines").EnumerateArray()
            .Select(line => new Line(
                line.GetProperty("id").GetString()!,
                line.GetProperty("roleId").GetString()!,
                line.GetProperty("text").GetString()!,
                line.TryGetProperty("startMs", out var start) && start.TryGetInt32(out var s) ? s : 0,
                line.TryGetProperty("endMs", out var end) && end.TryGetInt32(out var e) ? e : 0))
            .OrderBy(line => line.StartMs)
            .ThenBy(line => line.EndMs)
            .ToArray();
        return new Scene(
            scene.GetProperty("id").GetString()!,
            scene.GetProperty("title").GetString()!,
            scene.TryGetProperty("video", out var video)
                ? video.Clone()
                : JsonDocument.Parse("{}").RootElement.Clone(),
            scene.TryGetProperty("audio", out var audio)
                ? audio.Clone()
                : null,
            roles,
            lines);
    }

    private sealed record Role(string Id, string Name);
    private sealed record Line(string Id, string RoleId, string Text, int StartMs, int EndMs);
    private sealed record Scene(string Id, string Title, JsonElement Video, JsonElement? Audio, Role[] Roles, Line[] Lines);
    private sealed record Recording(string Id, Guid MediaAssetId, string LineId, int DurationMs, DateTimeOffset SubmittedAt);
    private sealed record Member(string MemberId, string DisplayName, string[] RoleIds, int CompletedLines, int Score, Recording[] Recordings = null!);
    private sealed record LineClaim(string LineId, string MemberId, string DisplayName, DateTimeOffset ClaimedAt);
    private sealed record State(string Phase, Scene[] Scenes, Member[] Members, int SceneIndex, int ActiveLineIndex,
        int ActiveMemberIndex, DateTimeOffset? CompletedAt, string PerformanceMode, string ParticipationMode,
        bool AllowDuplicateRoles, int MaxRetakes, bool Paused, string? Reserved = null, LineClaim[]? LineClaims = null);
}
