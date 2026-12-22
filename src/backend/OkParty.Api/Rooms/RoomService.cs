using System.Security.Cryptography;
using System.Text.Json;
using OkParty.Api.Games;
using OkParty.Api.Billing;
using OkParty.Domain.Rooms;
using OkParty.Api.Identity;
using OkParty.Api.Content;
using OkParty.Contracts.Content;

namespace OkParty.Api.Rooms;

public sealed class RoomService(IRoomRepository repository, GameCatalog games, ContentPublishingService content, EntitlementService entitlements)
{
    public async Task<Room> CreateAsync(CreateRoomRequest request, GuestIdentity identity, Guid? ownerUserId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.GameId) || string.IsNullOrWhiteSpace(request.HostDisplayName))
            throw new ArgumentException("GameId and host display name are required.");

        var ownerEntitlements = await entitlements.ResolveForIdentityAsync(identity.Id, ct);
        var platformMaximumPlayers = ReadPlayerLimit(ownerEntitlements);
        var game = games.Find(request.GameId.Trim());
        if (game is null) throw new ArgumentException("Unknown game.");
        var presetId = string.IsNullOrWhiteSpace(request.PresetId)
            ? game.Presets.FirstOrDefault()?.PresetId
            : request.PresetId.Trim();
        if (presetId is null) throw new ArgumentException("The game has no launch presets.");
        var preset = game.Presets.FirstOrDefault(x =>
            string.Equals(x.PresetId, presetId, StringComparison.OrdinalIgnoreCase));
        if (preset is null) throw new ArgumentException("Unknown game preset.");
        if (preset.MinimumPlayers > platformMaximumPlayers)
            throw new ArgumentException("billing.room_player_limit_game_minimum");

        var hostParticipates = request.HostParticipatesAsPlayer ?? preset.HostParticipatesAsPlayer;
        var settings = request.Settings.ValueKind == JsonValueKind.Undefined
            ? JsonDocument.Parse("null").RootElement.Clone()
            : request.Settings.Clone();
        var validation = games.ValidateSetup(
            game.Definition.GameId, preset.PresetId, preset.MinimumPlayers,
            hostParticipates, settings);
        if (!validation.IsValid)
            throw new ArgumentException($"Invalid game setup: {validation.ErrorCode}");

        var roomId = Guid.NewGuid().ToString("N");
        var hostId = Guid.NewGuid().ToString("N");
        IReadOnlyList<RoomContentPackSnapshot> contentPacks = Array.Empty<RoomContentPackSnapshot>();
        if (request.ContentPackIds is { Length: > 0 })
        {
            try
            {
                var snapshots = await content.GetPlayableSnapshotsAsync(ownerUserId, request.ContentPackIds, ct);
                var supportedTypes = game.Definition.SupportedContentTypeIds ?? Array.Empty<string>();
                var unsupported = snapshots.FirstOrDefault(x =>
                    !supportedTypes.Contains(x.ContentTypeId, StringComparer.OrdinalIgnoreCase));
                if (unsupported is not null)
                    throw new ArgumentException("game.content_type_not_supported");
                contentPacks = snapshots.Select(x => new RoomContentPackSnapshot(
                    x.ContentId, x.Version, x.Title, x.ContentTypeId, x.SchemaVersion, x.Payload.Clone())).ToArray();
            }
            catch (ContentValidationException ex) { throw new ArgumentException(ex.ErrorCode); }
        }

        var setup = new RoomGameSetup(game.Definition.GameId, preset.PresetId,
            preset.MinimumPlayers, preset.MaximumPlayers, hostParticipates,
            validation.NormalizedSettings, contentPacks);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var room = new Room(roomId, CreateCode(), hostId, request.HostDisplayName.Trim(), setup, DateTimeOffset.UtcNow, identity.Id, request.HostIsBigScreen);
            try { await repository.AddAsync(room, ct); return room; }
            catch (InvalidOperationException) when (attempt < 4) { }
        }
        throw new InvalidOperationException("Could not allocate a unique room code.");
    }

    public async Task UpdateActivityAsync(
        Room room, string requesterMemberId, UpdateRoomActivityRequest request,
        string ownerIdentityId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.GameId))
            throw new ArgumentException("GameId is required.");

        var entitlementSnapshot = await entitlements.ResolveForIdentityAsync(ownerIdentityId, ct);
        var ownerUserId = entitlementSnapshot.UserId;
        var platformMaximumPlayers = ReadPlayerLimit(entitlementSnapshot);
        var game = games.Find(request.GameId.Trim());
        if (game is null) throw new ArgumentException("Unknown game.");
        var presetId = string.IsNullOrWhiteSpace(request.PresetId)
            ? game.Presets.FirstOrDefault()?.PresetId
            : request.PresetId.Trim();
        if (presetId is null) throw new ArgumentException("The game has no launch presets.");
        var preset = game.Presets.FirstOrDefault(x =>
            string.Equals(x.PresetId, presetId, StringComparison.OrdinalIgnoreCase));
        if (preset is null) throw new ArgumentException("Unknown game preset.");
        if (preset.MinimumPlayers > platformMaximumPlayers)
            throw new ArgumentException("billing.room_player_limit_game_minimum");

        var hostParticipates = request.HostParticipatesAsPlayer ?? preset.HostParticipatesAsPlayer;
        var hostIsBigScreen = room.Members.Single(x => x.MemberId == room.HostMemberId).IsBigScreen;
        var playerCount = string.Equals(game.Definition.GameId, "jeopardy", StringComparison.OrdinalIgnoreCase)
            ? room.Members.Count(x => string.Equals(x.GameRole, "player", StringComparison.OrdinalIgnoreCase) && !x.IsBigScreen)
            : room.Members.Count(x => x.Role == RoomRole.Player && !x.IsBigScreen)
                + (hostParticipates && !hostIsBigScreen ? 1 : 0);
        var settings = request.Settings.ValueKind == JsonValueKind.Undefined
            ? JsonDocument.Parse("null").RootElement.Clone()
            : request.Settings.Clone();
        // Activity selection is allowed before the room reaches its launch minimum.
        // The actual participant count is validated again when the host starts the game.
        var validation = games.ValidateSetup(
            game.Definition.GameId, preset.PresetId, Math.Max(playerCount, preset.MinimumPlayers),
            hostParticipates, settings);
        if (!validation.IsValid)
            throw new ArgumentException($"Invalid game setup: {validation.ErrorCode}");

        IReadOnlyList<RoomContentPackSnapshot> contentPacks = Array.Empty<RoomContentPackSnapshot>();
        if (request.ContentPackIds is { Length: > 0 })
        {
            try
            {
                var snapshots = await content.GetPlayableSnapshotsAsync(ownerUserId, request.ContentPackIds, ct);
                var supportedTypes = game.Definition.SupportedContentTypeIds ?? Array.Empty<string>();
                if (snapshots.Any(x => !supportedTypes.Contains(x.ContentTypeId, StringComparer.OrdinalIgnoreCase)))
                    throw new ArgumentException("game.content_type_not_supported");
                contentPacks = snapshots.Select(x => new RoomContentPackSnapshot(
                    x.ContentId, x.Version, x.Title, x.ContentTypeId, x.SchemaVersion, x.Payload.Clone())).ToArray();
            }
            catch (ContentValidationException ex) { throw new ArgumentException(ex.ErrorCode); }
        }

        room.UpdateGameSetup(requesterMemberId, new RoomGameSetup(
            game.Definition.GameId, preset.PresetId, preset.MinimumPlayers, preset.MaximumPlayers,
            hostParticipates, validation.NormalizedSettings, contentPacks), platformMaximumPlayers);
    }

    public static RoomResponse ToResponse(Room room, string? publicBaseUrl)
    {
        var joinUrl = $"{(publicBaseUrl ?? "").TrimEnd('/')}/join/{room.Code}";
        return new RoomResponse(room.Id, room.Code, joinUrl, joinUrl, room.GameSetup.GameId, room.GameSetup.PresetId,
            room.GameSetup.MinimumPlayers, room.GameSetup.MaximumPlayers, room.GameSetup.HostParticipatesAsPlayer,
            room.GameSetup.Settings, room.Status.ToString(),
            room.Members.Select(m => new RoomMemberResponse(m.MemberId, m.DisplayName, m.Role.ToString(), m.IsConnected, m.IsBigScreen, m.TeamId, m.GameRole)).ToArray(),
            room.CreatedAt,
            room.GameSetup.ContentPacks?.Select(pack => new RoomContentPackResponse(
                pack.ContentId, pack.ContentTypeId ?? "alias.words", pack.Version, pack.Title, ReadPreviewImage(pack.Payload))).ToArray());
    }

    private static string? ReadPreviewImage(JsonElement? payload)
    {
        if (payload is not { } value || value.ValueKind != JsonValueKind.Object) return null;
        var scene = value.TryGetProperty("scene", out var current) ? current
            : value.TryGetProperty("scenes", out var legacy) && legacy.ValueKind == JsonValueKind.Array && legacy.GetArrayLength() > 0 ? legacy[0]
            : default;
        return scene.ValueKind == JsonValueKind.Object && scene.TryGetProperty("previewImage", out var image)
            && image.ValueKind == JsonValueKind.String ? image.GetString() : null;
    }

    private static int ReadPlayerLimit(EntitlementSnapshot snapshot) =>
        snapshot.Entitlements.TryGetValue("room.max_players", out var value) && value.TryGetInt32(out var limit)
            ? Math.Clamp(limit, 1, 99)
            : 6;

    private static string CreateCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        Span<byte> bytes = stackalloc byte[6];
        RandomNumberGenerator.Fill(bytes);
        return string.Create(6, bytes.ToArray(), (chars, values) =>
        {
            for (var i = 0; i < chars.Length; i++) chars[i] = alphabet[values[i] % alphabet.Length];
        });
    }
}
