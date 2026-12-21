using System.Collections.Concurrent;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Rooms;

/// <summary>Single-process development adapter. Replace with durable storage for production.</summary>
public sealed class InMemoryRoomRepository : IRoomRepository
{
    private readonly ConcurrentDictionary<string, Room> _byId = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _idByCode = new(StringComparer.OrdinalIgnoreCase);

    public Task AddAsync(Room room, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_idByCode.TryAdd(room.Code, room.Id)) throw new InvalidOperationException("Room code collision; retry room creation.");
        if (!_byId.TryAdd(room.Id, room))
        {
            _idByCode.TryRemove(room.Code, out _);
            throw new InvalidOperationException("Room already exists.");
        }
        return Task.CompletedTask;
    }

    public Task SaveAsync(Room room, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_byId.ContainsKey(room.Id)) throw new InvalidOperationException("Room was not found.");
        _byId[room.Id] = room;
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
        _byId.TryGetValue(roomId, out var room);
        return Task.FromResult(room);
    }

    public Task<Room?> GetByCodeAsync(string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_idByCode.TryGetValue(code.Trim().ToUpperInvariant(), out var id) && _byId.TryGetValue(id, out var room) ? room : null);
    }
}
