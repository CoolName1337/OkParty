using System.Security.Cryptography;
using System.Text.Json;
using OkParty.Api.Games;
using OkParty.Api.Billing;
using OkParty.Domain.Rooms;
using OkParty.Api.Identity;
using OkParty.Api.Content;

namespace OkParty.Api.Rooms;

public sealed class RoomService(
    IRoomRepository repository, GameCatalog games, ContentPublishingService content, EntitlementService entitlements)
{
    public async Task<Room> CreateAsync(CreateRoomRequest request, GuestIdentity identity, Guid? ownerUserId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.GameId) || string.IsNullOrWhiteSpace(request.HostDisplayName))
            throw new ArgumentException("GameId and host display name are required.");

        var entitlement = await entitlements.ResolveForIdentityAsync(identity.Id, ct);
        var platformMaximumPlayers = ReadPlayerLimit(entitlement);
        var game = games.Find(request.GameId.Trim());
        if (game is null) throw new ArgumentException("Unknown game.");
        if (game.Definition.MinimumPlayers > platformMaximumPlayers)
            throw new ArgumentException("billing.room_player_limit_game_minimum");

        var hostParticipates = request.HostParticipatesAsPlayer
            ?? game.Definition.Capabilities.HasFlag(OkParty.Contracts.Games.GameCapability.HostMayPlay);
        var settings = request.Settings.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? game.DefaultSettings.Clone()
            : request.Settings.Clone();
        var validation = games.ValidateSettings(game.Definition.GameId, hostParticipates, settings);
        if (!validation.IsValid) throw new ArgumentException($"Invalid game rules: {validation.ErrorCode}");

        IReadOnlyList<RoomContentPackSnapshot> contentPacks = Array.Empty<RoomContentPackSnapshot>();
        if (request.ContentPackIds is { Length: > 0 })
        {
            try
            {
                var snapshots = await content.GetPlayableSnapshotsAsync(ownerUserId, request.ContentPackIds, ct);
                var supported = game.Definition.SupportedContentTypeIds ?? Array.Empty<string>();
                if (snapshots.Any(x => !supported.Contains(x.ContentTypeId, StringComparer.OrdinalIgnoreCase)))
                    throw new ArgumentException("game.content_type_not_supported");
                contentPacks = snapshots.Select(x => new RoomContentPackSnapshot(
                    x.ContentId, x.Version, x.Title, x.ContentTypeId, x.SchemaVersion, x.Payload.Clone())).ToArray();
            }
            catch (ContentValidationException ex) { throw new ArgumentException(ex.ErrorCode); }
        }

        var setup = new RoomGameSetup(game.Definition.GameId, game.Definition.MinimumPlayers,
            game.Definition.MaximumPlayers, hostParticipates, validation.NormalizedSettings, contentPacks);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var room = new Room(Guid.NewGuid().ToString("N"), CreateCode(), Guid.NewGuid().ToString("N"),
                request.HostDisplayName.Trim(), setup, DateTimeOffset.UtcNow, identity.Id, request.HostIsBigScreen);
            try { await repository.AddAsync(room, ct); return room; }
            catch (InvalidOperationException) when (attempt < 4) { }
        }
        throw new InvalidOperationException("Could not allocate a unique room code.");
    }

    public async Task UpdateActivityAsync(Room room, string requesterMemberId, UpdateRoomActivityRequest request,
        string ownerIdentityId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.GameId)) throw new ArgumentException("GameId is required.");
        var entitlement = await entitlements.ResolveForIdentityAsync(ownerIdentityId, ct);
        var game = games.Find(request.GameId.Trim());
        if (game is null) throw new ArgumentException("Unknown game.");
        if (game.Definition.MinimumPlayers > ReadPlayerLimit(entitlement))
            throw new ArgumentException("billing.room_player_limit_game_minimum");

        var hostParticipates = request.HostParticipatesAsPlayer
            ?? game.Definition.Capabilities.HasFlag(OkParty.Contracts.Games.GameCapability.HostMayPlay);
        var settings = request.Settings.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? game.DefaultSettings.Clone() : request.Settings.Clone();
        var validation = games.ValidateSettings(game.Definition.GameId, hostParticipates, settings);
        if (!validation.IsValid) throw new ArgumentException($"Invalid game rules: {validation.ErrorCode}");

        IReadOnlyList<RoomContentPackSnapshot> contentPacks = Array.Empty<RoomContentPackSnapshot>();
        if (request.ContentPackIds is { Length: > 0 })
        {
            try
            {
                var snapshots = await content.GetPlayableSnapshotsAsync(entitlement.UserId, request.ContentPackIds, ct);
                var supported = game.Definition.SupportedContentTypeIds ?? Array.Empty<string>();
                if (snapshots.Any(x => !supported.Contains(x.ContentTypeId, StringComparer.OrdinalIgnoreCase)))
                    throw new ArgumentException("game.content_type_not_supported");
                contentPacks = snapshots.Select(x => new RoomContentPackSnapshot(
                    x.ContentId, x.Version, x.Title, x.ContentTypeId, x.SchemaVersion, x.Payload.Clone())).ToArray();
            }
            catch (ContentValidationException ex) { throw new ArgumentException(ex.ErrorCode); }
        }

        room.UpdateGameSetup(requesterMemberId, new RoomGameSetup(game.Definition.GameId,
            game.Definition.MinimumPlayers, game.Definition.MaximumPlayers, hostParticipates,
            validation.NormalizedSettings, contentPacks), ReadPlayerLimit(entitlement));
    }

    public async Task UpdateRulesAsync(Room room, string requesterMemberId, UpdateRoomSettingsRequest request,
        string ownerIdentityId, CancellationToken ct)
    {
        var entitlement = await entitlements.ResolveForIdentityAsync(ownerIdentityId, ct);
        var hostParticipates = request.HostParticipatesAsPlayer ?? room.GameSetup.HostParticipatesAsPlayer;
        var settings = request.Settings.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? room.GameSetup.Settings.Clone() : request.Settings.Clone();
        var validation = games.ValidateSettings(room.GameSetup.GameId, hostParticipates, settings);
        if (!validation.IsValid) throw new ArgumentException($"Invalid game rules: {validation.ErrorCode}");
        room.UpdateGameSetup(requesterMemberId, room.GameSetup with
        {
            HostParticipatesAsPlayer = hostParticipates,
            Settings = validation.NormalizedSettings
        }, ReadPlayerLimit(entitlement));
    }

    public void SetGameRole(Room room, string requesterMemberId, string targetMemberId, string? gameRole, bool selfAssignment)
    {
        var game = games.Find(room.GameSetup.GameId);
        if (game is null) throw new InvalidOperationException("game.definition_not_registered");
        if (gameRole is not null)
        {
            var role = game.Definition.Roles.SingleOrDefault(x =>
                string.Equals(x.Id, gameRole, StringComparison.OrdinalIgnoreCase));
            if (role is null) throw new InvalidOperationException("game.role_not_supported");
            if (!selfAssignment && !role.IsAssignableByHost)
                throw new InvalidOperationException("game.role_host_assignment_not_allowed");
            if (role.MaximumCount is int maximum)
            {
                var currentCount = room.Members.Count(x => x.MemberId != targetMemberId
                    && string.Equals(x.GameRole, role.Id, StringComparison.OrdinalIgnoreCase));
                if (currentCount >= maximum) throw new InvalidOperationException("game.role_limit_reached");
            }
        }

        if (selfAssignment) room.SetOwnGameRole(targetMemberId, gameRole);
        else room.SetGameRole(requesterMemberId, targetMemberId, gameRole);
    }

    public static RoomResponse ToResponse(Room room, string? publicBaseUrl)
    {
        var joinUrl = $"{(publicBaseUrl ?? "").TrimEnd('/')}/join/{room.Code}";
        return new RoomResponse(room.Id, room.Code, joinUrl, joinUrl, room.GameSetup.GameId,
            room.GameSetup.MinimumPlayers, room.GameSetup.MaximumPlayers, room.PlayerCount,
            room.GameSetup.HostParticipatesAsPlayer, room.GameSetup.Settings, room.Status.ToString(),
            room.Members.Select(m => new RoomMemberResponse(m.MemberId, m.DisplayName, m.Role.ToString(),
                m.IsConnected, m.IsBigScreen, m.TeamId, m.GameRole)).ToArray(),
            room.CreatedAt, room.GameSetup.ContentPacks?.Select(pack => new RoomContentPackResponse(
                pack.ContentId, pack.ContentTypeId ?? "alias.words", pack.Version, pack.Title, ReadPreviewImage(pack.Payload))).ToArray());
    }

    private static string? ReadPreviewImage(JsonElement? payload)
    {
        if (payload is not { } value || value.ValueKind != JsonValueKind.Object) return null;
        var scene = value.TryGetProperty("scene", out var current) ? current
            : value.TryGetProperty("scenes", out var legacy) && legacy.ValueKind == JsonValueKind.Array && legacy.GetArrayLength() > 0 ? legacy[0] : default;
        return scene.ValueKind == JsonValueKind.Object && scene.TryGetProperty("previewImage", out var image)
            && image.ValueKind == JsonValueKind.String ? image.GetString() : null;
    }

    private static int ReadPlayerLimit(EntitlementSnapshot snapshot) =>
        snapshot.Entitlements.TryGetValue("room.max_players", out var value) && value.TryGetInt32(out var limit)
            ? Math.Clamp(limit, 1, 99) : 6;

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
