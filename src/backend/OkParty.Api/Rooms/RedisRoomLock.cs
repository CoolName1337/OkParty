using StackExchange.Redis;
using System.Diagnostics;
using OkParty.Api.Games;

namespace OkParty.Api.Rooms;

/// <summary>Redis lease used to serialize room aggregate mutations across API instances.</summary>
public sealed class RedisRoomLock(IConnectionMultiplexer redis) : IRoomLock
{
    private readonly IDatabase _db = redis.GetDatabase();

    public async Task<IAsyncDisposable> AcquireAsync(string roomId, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var key = (RedisKey)$"okparty:room-lock:{roomId}";
            var token = Guid.NewGuid().ToString("N");
            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await _db.StringSetAsync(key, token, TimeSpan.FromSeconds(30), When.NotExists))
                    return new Lease(_db, key, token);
                await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
            }
            throw new TimeoutException("Could not acquire the room lock within 10 seconds.");
        }
        finally
        {
            GameCommandMetrics.RoomLockWaitSeconds.Observe(stopwatch.Elapsed.TotalSeconds);
        }
    }

    private sealed class Lease(IDatabase db, RedisKey key, RedisValue token) : IAsyncDisposable
    {
        private const string ReleaseScript = """
            if redis.call('GET', KEYS[1]) == ARGV[1] then
                return redis.call('DEL', KEYS[1])
            end
            return 0
            """;

        public async ValueTask DisposeAsync()
        {
            await db.ScriptEvaluateAsync(ReleaseScript, [key], [token]);
        }
    }
}
