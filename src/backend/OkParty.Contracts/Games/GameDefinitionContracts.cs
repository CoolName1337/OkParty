using System.Text.Json;

namespace OkParty.Contracts.Games;

[Flags]
public enum GameCapability
{
    None = 0,
    Teams = 1 << 0,
    GameRoles = 1 << 1,
    Spectators = 1 << 2,
    HostMayPlay = 1 << 3,
    CustomSettings = 1 << 4,
    ContentPacks = 1 << 5
}

public sealed record GameRoleDefinition(string Id, string DisplayName, bool IsAssignableByHost = false);

public sealed record GameDefinitionDescriptor(
    string GameId,
    int DefinitionVersion,
    string DisplayName,
    string Description,
    int MinimumPlayers,
    int MaximumPlayers,
    GameCapability Capabilities,
    IReadOnlyList<GameRoleDefinition> Roles,
    IReadOnlyList<string>? SupportedContentTypeIds = null);

/// <summary>A named, game-owned launch configuration. SettingsSchema is a JSON Schema document.</summary>
public sealed record GamePresetDefinition(
    string PresetId,
    string DisplayName,
    string Description,
    int MinimumPlayers,
    int MaximumPlayers,
    bool HostParticipatesAsPlayer,
    bool AllowSpectators,
    JsonElement DefaultSettings,
    JsonElement SettingsSchema);

public sealed record GameSetupRequest(
    string PresetId,
    int PlayerCount,
    bool HostParticipatesAsPlayer,
    bool AllowSpectators,
    JsonElement Settings);

public sealed record GameSetupValidation(
    bool IsValid,
    string? ErrorCode,
    GamePresetDefinition? Preset,
    JsonElement NormalizedSettings)
{
    public static GameSetupValidation Reject(string errorCode) =>
        new(false, errorCode, null, JsonDocument.Parse("{}").RootElement.Clone());

    public static GameSetupValidation Accept(GamePresetDefinition preset, JsonElement settings) =>
        new(true, null, preset, settings.Clone());
}

/// <summary>Describes what a game is and which room-level capabilities it requires or supports.</summary>
public interface IGameDefinition
{
    GameDefinitionDescriptor Definition { get; }

    /// <summary>Validates game-specific settings and returns a normalized settings document.</summary>
    GameSetupValidation ValidateSetup(GameSetupRequest request, GamePresetDefinition preset);
}

/// <summary>Supplies the launch presets exposed by a game.</summary>
public interface IGamePresetProvider
{
    string GameId { get; }
    IReadOnlyList<GamePresetDefinition> GetPresets();
}
