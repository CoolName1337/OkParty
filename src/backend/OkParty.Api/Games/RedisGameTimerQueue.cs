using StackExchange.Redis;

namespace OkParty.Api.Games;

public interface IGameTimerQueue
{
    Task ScheduleAsync(string roomId, DateTimeOffset dueAt, CancellationToken cancellationToken);
    Task RemoveAsync(string roomId, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> GetDueRoomIdsAsync(DateTimeOffset now, int take, CancellationToken cancellationToken);
}

public sealed class RedisGameTimerQueue(IConnectionMultiplexer redis) : IGameTimerQueue
{
    private const string Key = "okparty:game-timers";
    private readonly IDatabase _db = redis.GetDatabase();

    public async Task ScheduleAsync(string roomId, DateTimeOffset dueAt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _db.SortedSetAddAsync(Key, roomId, dueAt.ToUnixTimeMilliseconds());
    }

    public async Task RemoveAsync(string roomId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _db.SortedSetRemoveAsync(Key, roomId);
    }

    public async Task<IReadOnlyList<string>> GetDueRoomIdsAsync(DateTimeOffset now, int take, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var values = await _db.SortedSetRangeByScoreAsync(Key, double.NegativeInfinity,
            now.ToUnixTimeMilliseconds(), Exclude.None, Order.Ascending, 0, take);
        return values.Select(x => x.ToString()).Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
    }
}
