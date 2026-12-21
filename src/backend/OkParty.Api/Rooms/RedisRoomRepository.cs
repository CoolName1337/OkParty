using System.Text.Json;
using OkParty.Domain.Rooms;
using StackExchange.Redis;

namespace OkParty.Api.Rooms;

public sealed class RedisRoomRepository(IConnectionMultiplexer redis) : IRoomRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IDatabase _db = redis.GetDatabase();
    private static RedisKey RoomKey(string id) => $"okparty:room:{id}";
    private static RedisKey CodeKey(string code) => $"okparty:room-code:{code.Trim().ToUpperInvariant()}";

    public async Task AddAsync(Room room, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string script = """
            if redis.call('EXISTS', KEYS[1]) == 1 or redis.call('EXISTS', KEYS[2]) == 1 then return 0 end
            redis.call('SET', KEYS[1], ARGV[1])
            redis.call('SET', KEYS[2], ARGV[2])
            return 1
            """;
        var payload = JsonSerializer.Serialize(room.ToSnapshot(), JsonOptions);
        var result = (long)await _db.ScriptEvaluateAsync(script,
            [RoomKey(room.Id), CodeKey(room.Code)], [payload, room.Id]);
        if (result != 1) throw new InvalidOperationException("Room code collision; retry room creation.");
    }

    public async Task SaveAsync(Room room, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _db.StringSetAsync(RoomKey(room.Id), JsonSerializer.Serialize(room.ToSnapshot(), JsonOptions));
    }

    public async Task DeleteAsync(Room room, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string script = """
            if redis.call('GET', KEYS[2]) == ARGV[1] then redis.call('DEL', KEYS[2]) end
            return redis.call('DEL', KEYS[1])
            """;
        await _db.ScriptEvaluateAsync(script, [RoomKey(room.Id), CodeKey(room.Code)], [room.Id]);
    }

    public async Task<Room?> GetByIdAsync(string roomId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var value = await _db.StringGetAsync(RoomKey(roomId));
        return value.IsNullOrEmpty ? null : Room.FromSnapshot(JsonSerializer.Deserialize<RoomSnapshot>(value.ToString(), JsonOptions)!);
    }

    public async Task<Room?> GetByCodeAsync(string code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = await _db.StringGetAsync(CodeKey(code));
        return id.IsNullOrEmpty ? null : await GetByIdAsync(id.ToString(), cancellationToken);
    }
}
