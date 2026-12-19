using System.Text.Json;

namespace OkParty.Contracts.Games;

/// <summary>Transport- and persistence-agnostic game rules contract.</summary>
public interface IGameModule
{
    string GameId { get; }
    int ContractVersion { get; }
    GameStartResult Start(GameStartContext context, JsonElement settings);
    GameCommandResult HandleCommand(JsonElement state, GameCommandContext context, string commandType, JsonElement payload);
    JsonElement ProjectState(JsonElement state, GameViewer viewer);
    GameScheduledAction? GetNextScheduledAction(JsonElement state) => null;
}

public sealed record AliasCardSnapshot(string Text, IReadOnlyList<string> ForbiddenWords);
/// <summary>Version-pinned content supplied to a game. Payload meaning belongs to its content type.</summary>
public sealed record GameContentPackSnapshot(
    Guid ContentId, string? ContentTypeId, int Version, int SchemaVersion, string Title, JsonElement? Payload,
    IReadOnlyList<string>? Words = null, IReadOnlyList<AliasCardSnapshot>? Cards = null);
public sealed record GameStartContext(string RoomId, IReadOnlyList<GameParticipant> Participants, DateTimeOffset StartedAt, IReadOnlyList<GameContentPackSnapshot>? ContentPacks = null);
public sealed record GameParticipant(string MemberId, string DisplayName, string? TeamId = null);
public sealed record GameCommandContext(string RoomId, string SessionId, string MemberId, string CommandId, long ExpectedVersion, DateTimeOffset ReceivedAt, string Role = "Player");
public sealed record GameScheduledAction(string ActionId, DateTimeOffset DueAt, string CommandType, JsonElement Payload);
public sealed record GameViewer(string MemberId, string Role);
public sealed record GameStartResult(bool Accepted, string? ErrorCode, JsonElement InitialState, IReadOnlyList<GameEvent> Events);
public sealed record GameCommandResult(bool Accepted, string? ErrorCode, JsonElement State, IReadOnlyList<GameEvent> Events);
public sealed record GameEvent(string EventType, JsonElement Payload, bool IsPrivate = false, string? RecipientMemberId = null);
