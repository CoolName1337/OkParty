using System.Text.Json;
using OkParty.Contracts.Games;

namespace OkParty.Api.Games;

public sealed class GameCatalog(
    IEnumerable<IGameDefinition> definitions,
    IEnumerable<IGameModule> modules)
{
    private readonly IReadOnlyDictionary<string, IGameDefinition> _definitions =
        definitions.ToDictionary(x => x.Definition.GameId, StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyDictionary<string, IGameModule> _modules =
        modules.ToDictionary(x => x.GameId, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<GameCatalogEntry> GetGames() => _definitions.Values
        .OrderBy(x => x.Definition.GameId, StringComparer.Ordinal)
        .Select(x => new GameCatalogEntry(x.Definition, x.DefaultSettings.Clone()))
        .ToArray();

    public GameCatalogEntry? Find(string gameId) =>
        _definitions.TryGetValue(gameId, out var definition)
            ? new GameCatalogEntry(definition.Definition, definition.DefaultSettings.Clone())
            : null;

    public IGameModule? GetModule(string gameId) =>
        _modules.TryGetValue(gameId, out var module) ? module : null;

    public GameSetupValidation ValidateSetup(
        string gameId, int playerCount, bool hostParticipatesAsPlayer, JsonElement settings)
    {
        if (!_definitions.TryGetValue(gameId, out var definition))
            return GameSetupValidation.Reject("game.unknown");
        if (playerCount < definition.Definition.MinimumPlayers || playerCount > definition.Definition.MaximumPlayers)
            return GameSetupValidation.Reject("game.player_count_out_of_range");
        if (hostParticipatesAsPlayer && !definition.Definition.Capabilities.HasFlag(GameCapability.HostMayPlay))
            return GameSetupValidation.Reject("game.host_participation_not_supported");
        return definition.ValidateSetup(new GameSetupRequest(hostParticipatesAsPlayer, settings));
    }

    public GameSetupValidation ValidateSettings(string gameId, bool hostParticipatesAsPlayer, JsonElement settings)
    {
        if (!_definitions.TryGetValue(gameId, out var definition))
            return GameSetupValidation.Reject("game.unknown");
        if (hostParticipatesAsPlayer && !definition.Definition.Capabilities.HasFlag(GameCapability.HostMayPlay))
            return GameSetupValidation.Reject("game.host_participation_not_supported");
        return definition.ValidateSetup(new GameSetupRequest(hostParticipatesAsPlayer, settings));
    }
}

public sealed record GameCatalogEntry(GameDefinitionDescriptor Definition, JsonElement DefaultSettings);
