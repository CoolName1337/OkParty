using System.Text.Json;
using StackExchange.Redis;

namespace OkParty.Api.Games;

/// <summary>Redis-backed game sessions with atomic compare-and-swap and command idempotency.</summary>
public sealed class RedisGameSessionRepository(IConnectionMultiplexer redis) : IGameSessionRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IDatabase _db = redis.GetDatabase();
    private static RedisKey SessionKey(string roomId) => $"okparty:game-session:{roomId}";
    private static RedisKey CommandKey(string roomId, string commandId) => $"okparty:game-command:{roomId}:{commandId}";
    private static RedisKey OutboxKey => "okparty:outbox:game-events";

    public async Task SaveAsync(GameSession session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _db.StringSetAsync(SessionKey(session.RoomId), JsonSerializer.Serialize(session, JsonOptions));
    }

    public async Task<GameSession?> GetByRoomIdAsync(string roomId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var value = await _db.StringGetAsync(SessionKey(roomId));
        return value.IsNullOrEmpty ? null : JsonSerializer.Deserialize<GameSession>(value.ToString(), JsonOptions);
    }

    public async Task DeleteAsync(string roomId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _db.KeyDeleteAsync(SessionKey(roomId));
    }

    public async Task<string?> GetCommandResultAsync(string roomId, string commandId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var value = await _db.StringGetAsync(CommandKey(roomId, commandId));
        return value.IsNullOrEmpty ? null : value.ToString();
    }

    public async Task<bool> TryCommitCommandAsync(GameSession session, long expectedVersion, string commandId, string commandResult, string outboxEventsJson, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string script = """
            local current = redis.call('GET', KEYS[1])
            if not current then return -1 end
            if redis.call('EXISTS', KEYS[2]) == 1 then return 0 end
            local decoded = cjson.decode(current)
            if tonumber(decoded.version) ~= tonumber(ARGV[1]) then return -2 end
            redis.call('SET', KEYS[1], ARGV[2])
            redis.call('SET', KEYS[2], ARGV[3], 'EX', 86400)
            local events = cjson.decode(ARGV[4])
            for _, event in ipairs(events) do
                redis.call('XADD', KEYS[3], '*',
                    'roomId', event.roomId,
                    'version', tostring(event.version),
                    'eventType', event.eventType,
                    'payload', event.payload,
                    'isPrivate', event.isPrivate and '1' or '0',
                    'recipientMemberId', event.recipientMemberId or '')
            end
            return 1
            """;
        var result = (long)await _db.ScriptEvaluateAsync(script,
            [SessionKey(session.RoomId), CommandKey(session.RoomId, commandId), OutboxKey],
            [expectedVersion, JsonSerializer.Serialize(session, JsonOptions), commandResult, outboxEventsJson]);
        return result == 1;
    }
}
