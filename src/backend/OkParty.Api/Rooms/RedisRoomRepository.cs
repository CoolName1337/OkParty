using System.Text.Json;
using OkParty.Domain.Rooms;
using StackExchange.Redis;

namespace OkParty.Api.Rooms;

/// <summary>Redis-backed room store. Room snapshots are durable across API process restarts.</summary>
public sealed class RedisRoomRepository(IConnectionMultiplexer redis) : IRoomRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IDatabase _db = redis.GetDatabase();
    private static RedisKey RoomKey(string id) => $"okparty:room:{id}";
    private static RedisKey CodeKey(string code) => $"okparty:room-code:{code.Trim().ToUpperInvariant()}";

    public async Task AddAsync(Room room, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var payload = JsonSerializer.Serialize(room.ToSnapshot(), JsonOptions);
        var transaction = _db.CreateTransaction();
        _ = transaction.StringSetAsync(RoomKey(room.Id), payload, When.NotExists);
        _ = transaction.StringSetAsync(CodeKey(room.Code), room.Id, When.NotExists);
        if (!await transaction.ExecuteAsync())
        {
            await _db.KeyDeleteAsync(RoomKey(room.Id));
            throw new InvalidOperationException("Room code collision; retry room creation.");
        }
    }

    public async Task SaveAsync(Room room, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var payload = JsonSerializer.Serialize(room.ToSnapshot(), JsonOptions);
        await _db.StringSetAsync(RoomKey(room.Id), payload);
    }

    public async Task<Room?> GetByIdAsync(string roomId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var value = await _db.StringGetAsync(RoomKey(roomId));
        return value.IsNullOrEmpty ? null : Room.FromSnapshot(JsonSerializer.Deserialize<RoomSnapshot>(value!, JsonOptions)!);
    }

    public async Task<Room?> GetByCodeAsync(string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = await _db.StringGetAsync(CodeKey(code));
        return id.IsNullOrEmpty ? null : await GetByIdAsync(id.ToString(), cancellationToken);
    }
}
