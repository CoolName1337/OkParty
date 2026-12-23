using StackExchange.Redis;
using System.Diagnostics;
using OkParty.Api.Games;

namespace OkParty.Api.Rooms;

/// <summary>Renewable Redis lease. PostgreSQL room versions fence stale writers if a lease is ever lost.</summary>
public sealed class RedisRoomLock(IConnectionMultiplexer redis) : IRoomLock
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromSeconds(30);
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
                if (await _db.StringSetAsync(key, token, LeaseDuration, When.NotExists))
                    return new Lease(_db, key, token);
                await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
            }
            throw new TimeoutException("Could not acquire the room lock within 10 seconds.");
        }
        finally { GameCommandMetrics.RoomLockWaitSeconds.Observe(stopwatch.Elapsed.TotalSeconds); }
    }

    private sealed class Lease : IAsyncDisposable
    {
        private const string RenewScript = """
            if redis.call('GET', KEYS[1]) == ARGV[1] then
                return redis.call('PEXPIRE', KEYS[1], ARGV[2])
            end
            return 0
            """;
        private const string ReleaseScript = """
            if redis.call('GET', KEYS[1]) == ARGV[1] then
                return redis.call('DEL', KEYS[1])
            end
            return 0
            """;

        private readonly IDatabase _db;
        private readonly RedisKey _key;
        private readonly RedisValue _token;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task<bool> _renewal;

        public Lease(IDatabase db, RedisKey key, RedisValue token)
        {
            _db = db; _key = key; _token = token;
            _renewal = RenewLoopAsync();
        }

        private async Task<bool> RenewLoopAsync()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
            try
            {
                while (await timer.WaitForNextTickAsync(_stop.Token))
                {
                    var result = (long)await _db.ScriptEvaluateAsync(
                        RenewScript, [_key], [_token, (long)LeaseDuration.TotalMilliseconds]);
                    if (result != 1) return false;
                }
                return true;
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return true; }
            catch { return false; }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            var leaseWasHeld = await _renewal;
            try
            {
                var released = (long)await _db.ScriptEvaluateAsync(ReleaseScript, [_key], [_token]);
                leaseWasHeld = leaseWasHeld && released == 1;
            }
            finally
            {
                _stop.Dispose();
            }
            if (!leaseWasHeld)
                throw new InvalidOperationException("room.lease_lost");
        }
    }
}
