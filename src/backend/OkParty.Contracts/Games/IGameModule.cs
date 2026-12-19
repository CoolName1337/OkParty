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
public sealed record ContentPackSnapshot(Guid ContentId, int Version, string Title, IReadOnlyList<string> Words, IReadOnlyList<AliasCardSnapshot>? Cards = null);
public sealed record GameStartContext(string RoomId, IReadOnlyList<GameParticipant> Participants, DateTimeOffset StartedAt, IReadOnlyList<ContentPackSnapshot>? ContentPacks = null);
public sealed record GameParticipant(string MemberId, string DisplayName, string? TeamId = null);
public sealed record GameCommandContext(string RoomId, string SessionId, string MemberId, string CommandId, long ExpectedVersion, DateTimeOffset ReceivedAt, string Role = "Player");
public sealed record GameScheduledAction(string ActionId, DateTimeOffset DueAt, string CommandType, JsonElement Payload);
public sealed record GameViewer(string MemberId, string Role);
public sealed record GameStartResult(bool Accepted, string? ErrorCode, JsonElement InitialState, IReadOnlyList<GameEvent> Events);
public sealed record GameCommandResult(bool Accepted, string? ErrorCode, JsonElement State, IReadOnlyList<GameEvent> Events);
public sealed record GameEvent(string EventType, JsonElement Payload, bool IsPrivate = false, string? RecipientMemberId = null);
