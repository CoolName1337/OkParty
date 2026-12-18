using System.Text.Json;
using OkParty.Contracts.Games;

namespace OkParty.Api.Games;

public sealed record GameSession(
    string RoomId,
    string GameId,
    int ContractVersion,
    long Version,
    DateTimeOffset StartedAt,
    JsonElement State,
    IReadOnlyList<GameEvent> StartEvents);

public interface IGameSessionRepository
{
    Task SaveAsync(GameSession session, CancellationToken cancellationToken);
    Task<GameSession?> GetByRoomIdAsync(string roomId, CancellationToken cancellationToken);
}

/// <summary>Development-only, single-process session store.</summary>
public sealed class InMemoryGameSessionRepository : IGameSessionRepository
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, GameSession> _sessions = new(StringComparer.Ordinal);
    public Task SaveAsync(GameSession session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _sessions[session.RoomId] = session;
        return Task.CompletedTask;
    }
    public Task<GameSession?> GetByRoomIdAsync(string roomId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _sessions.TryGetValue(roomId, out var session);
        return Task.FromResult(session);
    }
}

public sealed record GameSessionResponse(
    string RoomId, string GameId, int ContractVersion, long Version,
    DateTimeOffset StartedAt, JsonElement State);
