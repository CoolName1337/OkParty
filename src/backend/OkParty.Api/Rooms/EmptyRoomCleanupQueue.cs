using OkParty.Api.Games;
using StackExchange.Redis;

namespace OkParty.Api.Rooms;

public interface IEmptyRoomCleanupQueue
{
    Task ScheduleAsync(string roomId, DateTimeOffset dueAt, CancellationToken cancellationToken);
    Task RemoveAsync(string roomId, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> GetDueRoomIdsAsync(DateTimeOffset now, int take, CancellationToken cancellationToken);
}

/// <summary>Durable Redis schedule for deleting rooms after every member has disconnected.</summary>
public sealed class RedisEmptyRoomCleanupQueue(IConnectionMultiplexer redis) : IEmptyRoomCleanupQueue
{
    private const string Key = "okparty:empty-room-cleanup";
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
        var values = await _db.SortedSetRangeByScoreAsync(
            Key, double.NegativeInfinity, now.ToUnixTimeMilliseconds(),
            Exclude.None, Order.Ascending, 0, take);
        return values.Select(value => value.ToString())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();
    }
}

/// <summary>
/// Deletes a room only after rechecking its presence under the distributed room lock.
/// A reconnect removes the scheduled item, and the locked recheck prevents a stale timer
/// from deleting a room that became active again.
/// </summary>
public sealed class EmptyRoomCleanupWorker(
    IEmptyRoomCleanupQueue cleanup,
    IRoomRepository rooms,
    IRoomLock roomLock,
    IGameSessionRepository sessions,
    IGameTimerQueue gameTimers,
    ILogger<EmptyRoomCleanupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var dueRooms = await cleanup.GetDueRoomIdsAsync(DateTimeOffset.UtcNow, 50, stoppingToken);
                foreach (var roomId in dueRooms)
                {
                    stoppingToken.ThrowIfCancellationRequested();
                    try
                    {
                        await using var lease = await roomLock.AcquireAsync(roomId, stoppingToken);
                        var room = await rooms.GetByIdAsync(roomId, stoppingToken);
                        if (room is null || room.Members.All(member => !member.IsConnected))
                        {
                            await sessions.DeleteAsync(roomId, stoppingToken);
                            await gameTimers.RemoveAsync(roomId, stoppingToken);
                            if (room is not null)
                                await rooms.DeleteAsync(room, stoppingToken);
                            await cleanup.RemoveAsync(roomId, stoppingToken);
                            logger.LogInformation("Deleted empty room {RoomId} after its inactivity grace period.", roomId);
                        }
                        else
                        {
                            await cleanup.RemoveAsync(roomId, stoppingToken);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogError(ex, "Failed to clean up empty room {RoomId}.", roomId);
                    }
                }

                await Task.Delay(dueRooms.Count == 0
                    ? TimeSpan.FromMilliseconds(500)
                    : TimeSpan.FromMilliseconds(100), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Empty-room cleanup polling failed.");
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }
    }
}
