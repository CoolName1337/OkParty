using System.Collections.Concurrent;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Rooms;

/// <summary>Single-process development adapter with the same optimistic concurrency contract as PostgreSQL.</summary>
public sealed class InMemoryRoomRepository : IRoomRepository
{
    private readonly ConcurrentDictionary<string, Room> _byId = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _idByCode = new(StringComparer.OrdinalIgnoreCase);

    public Task AddAsync(Room room, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_idByCode.TryAdd(room.Code, room.Id)) throw new InvalidOperationException("Room code collision; retry room creation.");
        if (!_byId.TryAdd(room.Id, Room.FromSnapshot(room.ToSnapshot())))
        {
            _idByCode.TryRemove(room.Code, out _);
            throw new InvalidOperationException("Room already exists.");
        }
        return Task.CompletedTask;
    }

    public Task SaveAsync(Room room, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_byId.TryGetValue(room.Id, out var current)) throw new InvalidOperationException("Room was not found.");
        if (current.Version != room.Version) throw new InvalidOperationException("room.version_conflict");
        var expectedVersion = room.Version;
        var nextVersion = checked(expectedVersion + 1);
        room.SetVersion(nextVersion);
        var updated = Room.FromSnapshot(room.ToSnapshot());
        if (!_byId.TryUpdate(room.Id, updated, current))
        {
            room.SetVersion(expectedVersion);
            throw new InvalidOperationException("room.version_conflict");
        }
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Room room, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _byId.TryRemove(room.Id, out _);
        _idByCode.TryRemove(room.Code, out _);
        return Task.CompletedTask;
    }

    public Task<Room?> GetByIdAsync(string roomId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_byId.TryGetValue(roomId, out var room) ? Room.FromSnapshot(room.ToSnapshot()) : null);
    }

    public Task<Room?> GetByCodeAsync(string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var room = _idByCode.TryGetValue(code.Trim().ToUpperInvariant(), out var id) && _byId.TryGetValue(id, out var found)
            ? Room.FromSnapshot(found.ToSnapshot()) : null;
        return Task.FromResult(room);
    }
}
