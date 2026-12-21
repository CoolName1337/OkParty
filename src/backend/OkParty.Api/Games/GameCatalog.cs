using System.Text.Json;
using OkParty.Contracts.Games;

namespace OkParty.Api.Games;

public sealed class GameCatalog(
    IEnumerable<IGameDefinition> definitions,
    IEnumerable<IGamePresetProvider> presetProviders,
    IEnumerable<IGameModule> modules)
{
    private readonly IReadOnlyDictionary<string, IGameDefinition> _definitions =
        definitions.ToDictionary(x => x.Definition.GameId, StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyDictionary<string, IGamePresetProvider> _presetProviders =
        presetProviders.ToDictionary(x => x.GameId, StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyDictionary<string, IGameModule> _modules =
        modules.ToDictionary(x => x.GameId, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<GameCatalogEntry> GetGames() => _definitions.Values
        .OrderBy(x => x.Definition.GameId, StringComparer.Ordinal)
        .Select(definition => new GameCatalogEntry(definition.Definition, GetPresets(definition.Definition.GameId)))
        .ToArray();

    public GameCatalogEntry? Find(string gameId) =>
        _definitions.TryGetValue(gameId, out var definition)
            ? new GameCatalogEntry(definition.Definition, GetPresets(gameId))
            : null;

    public IGameModule? GetModule(string gameId) =>
        _modules.TryGetValue(gameId, out var module) ? module : null;

    public GameSetupValidation ValidateSetup(
        string gameId, string presetId, int playerCount,
        bool hostParticipatesAsPlayer, bool allowSpectators, JsonElement settings)
    {
        if (!_definitions.TryGetValue(gameId, out var definition))
            return GameSetupValidation.Reject("game.unknown");
        var preset = FindProvider(gameId)?.GetPresets().FirstOrDefault(x =>
            string.Equals(x.PresetId, presetId, StringComparison.OrdinalIgnoreCase));
        if (preset is null) return GameSetupValidation.Reject("game.unknown_preset");
        if (playerCount < definition.Definition.MinimumPlayers || playerCount > definition.Definition.MaximumPlayers)
            return GameSetupValidation.Reject("game.player_count_out_of_range");
        if (playerCount < preset.MinimumPlayers || playerCount > preset.MaximumPlayers)
            return GameSetupValidation.Reject("game.player_count_out_of_preset_range");
        if (allowSpectators && !definition.Definition.Capabilities.HasFlag(GameCapability.Spectators))
            return GameSetupValidation.Reject("game.spectators_not_supported");
        if (hostParticipatesAsPlayer && !definition.Definition.Capabilities.HasFlag(GameCapability.HostMayPlay))
            return GameSetupValidation.Reject("game.host_participation_not_supported");
        return definition.ValidateSetup(new GameSetupRequest(
            presetId, playerCount, hostParticipatesAsPlayer, allowSpectators, settings), preset);
    }

    private IReadOnlyList<GamePresetDefinition> GetPresets(string gameId) =>
        FindProvider(gameId)?.GetPresets() ?? Array.Empty<GamePresetDefinition>();

    private IGamePresetProvider? FindProvider(string gameId) =>
        _presetProviders.TryGetValue(gameId, out var provider) ? provider : null;
}

public sealed record GameCatalogEntry(GameDefinitionDescriptor Definition, IReadOnlyList<GamePresetDefinition> Presets);
