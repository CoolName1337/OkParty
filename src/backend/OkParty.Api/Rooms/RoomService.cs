using System.Security.Cryptography;
using System.Text.Json;
using OkParty.Api.Games;
using OkParty.Domain.Rooms;
using OkParty.Api.Identity;
using OkParty.Api.Content;

namespace OkParty.Api.Rooms;

public sealed class RoomService(IRoomRepository repository, GameCatalog games, ContentService content)
{
    public async Task<Room> CreateAsync(CreateRoomRequest request, GuestIdentity identity, Guid? ownerUserId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.GameId) || string.IsNullOrWhiteSpace(request.HostDisplayName))
            throw new ArgumentException("GameId and host display name are required.");

        var game = games.Find(request.GameId.Trim());
        if (game is null) throw new ArgumentException("Unknown game.");
        var presetId = string.IsNullOrWhiteSpace(request.PresetId)
            ? game.Presets.FirstOrDefault()?.PresetId
            : request.PresetId.Trim();
        if (presetId is null) throw new ArgumentException("The game has no launch presets.");
        var preset = game.Presets.FirstOrDefault(x =>
            string.Equals(x.PresetId, presetId, StringComparison.OrdinalIgnoreCase));
        if (preset is null) throw new ArgumentException("Unknown game preset.");

        var hostParticipates = request.HostParticipatesAsPlayer ?? preset.HostParticipatesAsPlayer;
        var allowSpectators = request.AllowSpectators ?? preset.AllowSpectators;
        var settings = request.Settings.ValueKind == JsonValueKind.Undefined
            ? JsonDocument.Parse("null").RootElement.Clone()
            : request.Settings.Clone();
        var validation = games.ValidateSetup(
            game.Definition.GameId, preset.PresetId, preset.MinimumPlayers,
            hostParticipates, allowSpectators, settings);
        if (!validation.IsValid)
            throw new ArgumentException($"Invalid game setup: {validation.ErrorCode}");

        var roomId = Guid.NewGuid().ToString("N");
        var hostId = Guid.NewGuid().ToString("N");
        IReadOnlyList<RoomContentPackSnapshot> contentPacks = Array.Empty<RoomContentPackSnapshot>();
        if (request.ContentPackIds is { Length: > 0 })
        {
            if (!string.Equals(game.Definition.GameId, "alias", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Content packs are not supported by this game.");
            if (ownerUserId is null)
                throw new ArgumentException("Sign in to use your private content packs.");
            try { contentPacks = (await content.GetOwnedPackSnapshotsAsync(ownerUserId.Value, request.ContentPackIds, ct))
                .Select(x => new RoomContentPackSnapshot(x.ContentId, x.Version, x.Title, x.Words,
                    x.Cards?.Select(card => new RoomContentCardSnapshot(card.Text, card.ForbiddenWords)).ToArray())).ToArray(); }
            catch (ContentValidationException ex) { throw new ArgumentException(ex.ErrorCode); }
        }

        var setup = new RoomGameSetup(game.Definition.GameId, preset.PresetId,
            preset.MinimumPlayers, preset.MaximumPlayers, hostParticipates, allowSpectators,
            validation.NormalizedSettings, contentPacks);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var room = new Room(roomId, CreateCode(), hostId, request.HostDisplayName.Trim(), setup, DateTimeOffset.UtcNow, identity.Id, request.HostIsBigScreen);
            try { await repository.AddAsync(room, ct); return room; }
            catch (InvalidOperationException) when (attempt < 4) { }
        }
        throw new InvalidOperationException("Could not allocate a unique room code.");
    }

    public static RoomResponse ToResponse(Room room, string? publicBaseUrl)
    {
        var joinUrl = $"{(publicBaseUrl ?? "").TrimEnd('/')}/join/{room.Code}";
        return new RoomResponse(room.Id, room.Code, joinUrl, joinUrl, room.GameSetup.GameId, room.GameSetup.PresetId,
            room.GameSetup.MinimumPlayers, room.GameSetup.MaximumPlayers, room.GameSetup.HostParticipatesAsPlayer,
            room.GameSetup.AllowSpectators, room.GameSetup.Settings, room.Status.ToString(),
            room.Members.Select(m => new RoomMemberResponse(m.MemberId, m.DisplayName, m.Role.ToString(), m.IsConnected, m.IsBigScreen, m.TeamId)).ToArray(),
            room.CreatedAt);
    }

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
