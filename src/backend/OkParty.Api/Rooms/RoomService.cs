using System.Security.Cryptography;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Rooms;

public sealed class RoomService(IRoomRepository repository)
{
    public async Task<(Room Room, string HostMemberId)> CreateAsync(CreateRoomRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.GameId) || string.IsNullOrWhiteSpace(request.HostDisplayName))
            throw new ArgumentException("GameId and host display name are required.");
        if (request.MinimumPlayers < 1 || request.MaximumPlayers < request.MinimumPlayers || request.MaximumPlayers > 100)
            throw new ArgumentException("Player limits must satisfy 1 <= minimum <= maximum <= 100.");

        var roomId = Guid.NewGuid().ToString("N");
        var hostId = Guid.NewGuid().ToString("N");
        var settings = request.Settings.ValueKind == System.Text.Json.JsonValueKind.Undefined
            ? System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone() : request.Settings.Clone();
        var setup = new RoomGameSetup(request.GameId.Trim(), request.PresetId, request.MinimumPlayers,
            request.MaximumPlayers, request.HostParticipatesAsPlayer, request.AllowSpectators, settings);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var room = new Room(roomId, CreateCode(), hostId, request.HostDisplayName.Trim(), setup, DateTimeOffset.UtcNow);
            try { await repository.AddAsync(room, ct); return (room, hostId); }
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
            room.Members.Select(m => new RoomMemberResponse(m.MemberId, m.DisplayName, m.Role.ToString(), m.IsConnected)).ToArray(),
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
