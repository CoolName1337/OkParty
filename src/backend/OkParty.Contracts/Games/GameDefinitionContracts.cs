using System.Text.Json;

namespace OkParty.Contracts.Games;

[Flags]
public enum GameCapability
{
    None = 0,
    Teams = 1 << 0,
    GameRoles = 1 << 1,
    HostMayPlay = 1 << 3,
    CustomSettings = 1 << 4,
    ContentPacks = 1 << 5
}

public sealed record GameRoleDefinition(string Id, string DisplayName, bool IsAssignableByHost = false, int MinimumCount = 0, int? MaximumCount = null);

public sealed record GameDefinitionDescriptor(
    string GameId,
    int DefinitionVersion,
    string DisplayName,
    string Description,
    int MinimumPlayers,
    int MaximumPlayers,
    GameCapability Capabilities,
    IReadOnlyList<GameRoleDefinition> Roles,
    IReadOnlyList<string>? SupportedContentTypeIds = null,
    string? ParticipantGameRoleId = null,
    string? HostBigScreenViewerRole = null);

public sealed record GameSetupRequest(bool HostParticipatesAsPlayer, JsonElement Settings);

public sealed record GameSetupValidation(bool IsValid, string? ErrorCode, JsonElement NormalizedSettings)
{
    public static GameSetupValidation Reject(string errorCode) =>
        new(false, errorCode, JsonDocument.Parse("{}").RootElement.Clone());

    public static GameSetupValidation Accept(JsonElement settings) =>
        new(true, null, settings.Clone());
}

/// <summary>Game-owned rules and launch requirements. All launch variants are expressed as rules/settings.</summary>
public interface IGameDefinition
{
    GameDefinitionDescriptor Definition { get; }
    JsonElement DefaultSettings { get; }
    GameSetupValidation ValidateSetup(GameSetupRequest request);
}
