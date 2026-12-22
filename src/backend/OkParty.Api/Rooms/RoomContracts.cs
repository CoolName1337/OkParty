using System.Text.Json;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Rooms;

public sealed record CreateRoomRequest(
    string GameId,
    string HostDisplayName,
    string? PresetId = null,
    bool? HostParticipatesAsPlayer = null,
    JsonElement Settings = default,
    Guid[]? ContentPackIds = null,
    bool HostIsBigScreen = false);
public sealed record JoinRoomRequest(string DisplayName);
public sealed record SetDisplayModeRequest(bool IsBigScreen);
public sealed record SetGameRoleRequest(string? GameRole);
public sealed record SetMemberTeamRequest(string? TeamId);
public sealed record UpdateRoomSettingsRequest(JsonElement Settings, bool? HostParticipatesAsPlayer = null);
public sealed record UpdateRoomActivityRequest(
    string GameId, string? PresetId = null, Guid[]? ContentPackIds = null,
    bool? HostParticipatesAsPlayer = null, JsonElement Settings = default);
public sealed record RoomContentPackResponse(Guid ContentId, string ContentTypeId, int Version, string Title, string? PreviewImage = null);
public sealed record RoomResponse(string Id, string Code, string JoinUrl, string QrPayload, string GameId, string? PresetId, int MinimumPlayers, int MaximumPlayers, bool HostParticipatesAsPlayer, JsonElement Settings, string Status, IReadOnlyList<RoomMemberResponse> Members, DateTimeOffset CreatedAt, IReadOnlyList<RoomContentPackResponse>? ContentPacks = null);
public sealed record RoomMemberResponse(string MemberId, string DisplayName, string Role, bool IsConnected, bool IsBigScreen = false, string? TeamId = null, string? GameRole = null);
