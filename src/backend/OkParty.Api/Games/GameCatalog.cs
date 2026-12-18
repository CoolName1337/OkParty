using System.Text.Json;
using OkParty.Contracts.Games;

namespace OkParty.Api.Games;

/// <summary>Application-facing catalog of game definitions and their launch presets.</summary>
public sealed class GameCatalog(IEnumerable<IGameDefinition> definitions, IEnumerable<IGamePresetProvider> presetProviders)
{
    private readonly IReadOnlyDictionary<string, IGameDefinition> _definitions =
        definitions.ToDictionary(x => x.Definition.GameId, StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyDictionary<string, IGamePresetProvider> _presetProviders =
        presetProviders.ToDictionary(x => x.GetType().Name, StringComparer.Ordinal);

    public IReadOnlyList<GameCatalogEntry> GetGames() => _definitions.Values
        .OrderBy(x => x.Definition.GameId, StringComparer.Ordinal)
        .Select(definition => new GameCatalogEntry(
            definition.Definition,
            GetPresets(definition.Definition.GameId)))
        .ToArray();

    public GameCatalogEntry? Find(string gameId) =>
        _definitions.TryGetValue(gameId, out var definition)
            ? new GameCatalogEntry(definition.Definition, GetPresets(gameId))
            : null;

    public GameSetupValidation ValidateSetup(
        string gameId,
        string presetId,
        int playerCount,
        bool hostParticipatesAsPlayer,
        bool allowSpectators,
        JsonElement settings)
    {
        if (!_definitions.TryGetValue(gameId, out var definition))
            return GameSetupValidation.Reject("game.unknown");
        var provider = FindProvider(gameId);
        var preset = provider?.GetPresets().FirstOrDefault(x =>
            string.Equals(x.PresetId, presetId, StringComparison.OrdinalIgnoreCase));
        if (preset is null)
            return GameSetupValidation.Reject("game.unknown_preset");
        if (playerCount < definition.Definition.MinimumPlayers ||
            playerCount > definition.Definition.MaximumPlayers)
            return GameSetupValidation.Reject("game.player_count_out_of_range");
        if (playerCount < preset.MinimumPlayers || playerCount > preset.MaximumPlayers)
            return GameSetupValidation.Reject("game.player_count_out_of_preset_range");
        if (allowSpectators && !definition.Definition.Capabilities.HasFlag(GameCapability.Spectators))
            return GameSetupValidation.Reject("game.spectators_not_supported");
        return definition.ValidateSetup(new GameSetupRequest(
            presetId, playerCount, hostParticipatesAsPlayer, allowSpectators, settings), preset);
    }

    private IReadOnlyList<GamePresetDefinition> GetPresets(string gameId) =>
        FindProvider(gameId)?.GetPresets() ?? Array.Empty<GamePresetDefinition>();

    private IGamePresetProvider? FindProvider(string gameId) =>
        _definitions.TryGetValue(gameId, out var definition)
            ? _presetProviders.Values.FirstOrDefault(provider =>
                provider.GetType() == definition.GetType() ||
                provider.GetType().IsAssignableFrom(definition.GetType()))
            : null;
}

public sealed record GameCatalogEntry(
    GameDefinitionDescriptor Definition,
    IReadOnlyList<GamePresetDefinition> Presets);
