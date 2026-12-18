using System.Text.Json;
using OkParty.Api.Games;
using OkParty.Contracts.Games;
using OkParty.Domain.Rooms;
using StackExchange.Redis;

namespace OkParty.Api.Rooms;

public interface IRoomLaunchCommitter
{
    Task CommitAsync(Room room, GameSession session, DateTimeOffset startedAt,
        IReadOnlyList<GameEvent> startEvents, DateTimeOffset? nextDeadline, CancellationToken cancellationToken);
}

/// <summary>Atomically persists the room transition, initial game session, and launch outbox entries.</summary>
public sealed class RedisRoomLaunchCommitter(IConnectionMultiplexer redis) : IRoomLaunchCommitter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IDatabase _db = redis.GetDatabase();

    public async Task CommitAsync(Room room, GameSession session, DateTimeOffset startedAt,
        IReadOnlyList<GameEvent> startEvents, DateTimeOffset? nextDeadline, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var events = new[]
            {
                new GameEvent("platform.room_started",
                    JsonSerializer.SerializeToElement(new { session.GameId, startedAt }))
            }
            .Concat(startEvents)
            .Append(nextDeadline is null
                ? new GameEvent("platform.timer_cancelled", JsonSerializer.SerializeToElement(new { }))
                : new GameEvent("platform.timer_scheduled", JsonSerializer.SerializeToElement(new { dueAtUnixMs = nextDeadline.Value.ToUnixTimeMilliseconds() })))
            .Append(new GameEvent("platform.version_advanced", JsonSerializer.SerializeToElement(new { })))
            .Select(gameEvent => new
            {
                roomId = room.Id,
                version = session.Version,
                eventType = gameEvent.EventType,
                payload = gameEvent.Payload.GetRawText(),
                isPrivate = gameEvent.IsPrivate,
                recipientMemberId = gameEvent.RecipientMemberId
            }).ToArray();

        const string script = """
            if redis.call('EXISTS', KEYS[1]) == 0 then return -1 end
            if redis.call('EXISTS', KEYS[2]) == 1 then return 0 end
            redis.call('SET', KEYS[1], ARGV[1])
            redis.call('SET', KEYS[2], ARGV[2])
            local events = cjson.decode(ARGV[3])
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
            [$"okparty:room:{room.Id}", $"okparty:game-session:{room.Id}", "okparty:outbox:game-events"],
            [JsonSerializer.Serialize(room.ToSnapshot(), JsonOptions),
             JsonSerializer.Serialize(session, JsonOptions),
             JsonSerializer.Serialize(events)]);
        if (result != 1)
            throw new InvalidOperationException(result == 0
                ? "A game session already exists for this room."
                : "The room disappeared before the game launch could be committed.");
    }
}
