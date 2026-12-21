using System.Collections.Concurrent;
using System.Text.Json;
using OkParty.Contracts.Games;

namespace OkParty.Api.Games;

public sealed record GameSession(
    string RoomId, string GameId, int ContractVersion, long Version,
    DateTimeOffset StartedAt, JsonElement State, IReadOnlyList<GameEvent> StartEvents);

public interface IGameSessionRepository
{
    Task SaveAsync(GameSession session, CancellationToken cancellationToken);
    Task<GameSession?> GetByRoomIdAsync(string roomId, CancellationToken cancellationToken);
    Task DeleteAsync(string roomId, CancellationToken cancellationToken);
    Task<string?> GetCommandResultAsync(string roomId, string commandId, CancellationToken cancellationToken);
    Task<bool> TryCommitCommandAsync(GameSession session, long expectedVersion, string commandId, string commandResult, string outboxEventsJson, CancellationToken cancellationToken);
}

/// <summary>Development-only, single-process session store with atomic version checks.</summary>
public sealed class InMemoryGameSessionRepository : IGameSessionRepository
{
    private readonly ConcurrentDictionary<string, GameSession> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _commands = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, object> _gates = new(StringComparer.Ordinal);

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

    public Task DeleteAsync(string roomId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _sessions.TryRemove(roomId, out _);
        var prefix = roomId + ":";
        foreach (var key in _commands.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)))
            _commands.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task<string?> GetCommandResultAsync(string roomId, string commandId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _commands.TryGetValue($"{roomId}:{commandId}", out var result);
        return Task.FromResult(result);
    }

    public Task<bool> TryCommitCommandAsync(GameSession session, long expectedVersion, string commandId, string commandResult, string outboxEventsJson, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gates.GetOrAdd(session.RoomId, _ => new object()))
        {
            var key = $"{session.RoomId}:{commandId}";
            if (_commands.ContainsKey(key) || !_sessions.TryGetValue(session.RoomId, out var current) || current.Version != expectedVersion)
                return Task.FromResult(false);
            _sessions[session.RoomId] = session;
            _commands[key] = commandResult;
            return Task.FromResult(true);
        }
    }
}

public sealed record GameSessionResponse(
    string RoomId, string GameId, int ContractVersion, long Version,
    DateTimeOffset StartedAt, JsonElement State);
