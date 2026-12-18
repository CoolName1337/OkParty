using Xunit;
using OkParty.Api.Games;
using StackExchange.Redis;

namespace OkParty.Infrastructure.Tests;

public sealed class RedisGameTimerQueueTests
{
    [Fact]
    public async Task Timer_queue_schedules_returns_due_and_removes_room()
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Redis") ?? "localhost:6379,abortConnect=false";
        using var redis = await ConnectionMultiplexer.ConnectAsync(connectionString);
        var queue = new RedisGameTimerQueue(redis);
        var roomId = $"integration-{Guid.NewGuid():N}";
        await queue.ScheduleAsync(roomId, DateTimeOffset.UtcNow.AddSeconds(-1), CancellationToken.None);
        var dueRooms = await queue.GetDueRoomIdsAsync(DateTimeOffset.UtcNow, 100, CancellationToken.None);
        Assert.Contains(roomId, dueRooms);
        await queue.RemoveAsync(roomId, CancellationToken.None);
        var afterRemoval = await queue.GetDueRoomIdsAsync(DateTimeOffset.UtcNow.AddMinutes(1), 100, CancellationToken.None);
        Assert.DoesNotContain(roomId, afterRemoval);
    }
}
