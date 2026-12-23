using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using OkParty.Api.Rooms;
using StackExchange.Redis;

namespace OkParty.Api.Games;

/// <summary>
/// Delivers committed game events from Redis Streams. Entries are acknowledged only after
/// SignalR accepts the send; a crash before acknowledgement causes at-least-once redelivery.
/// </summary>
public sealed class GameEventOutboxWorker(
    IConnectionMultiplexer redis,
    IHubContext<RoomHub> hub,
    IGameTimerQueue timers,
    IRoomRepository rooms,
    IGameSessionRepository sessions,
    ILogger<GameEventOutboxWorker> logger) : BackgroundService
{
    private static readonly RedisKey StreamKey = "okparty:outbox:game-events";
    private static readonly RedisKey DeadLetterStreamKey = "okparty:outbox:game-events:dead-letter";
    private static readonly RedisValue GroupName = "signalr-delivery";
    private readonly RedisValue _consumerName = Environment.GetEnvironmentVariable("OKPARTY_INSTANCE_ID") ?? Environment.MachineName;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var db = redis.GetDatabase();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                try
                {
                    await db.StreamCreateConsumerGroupAsync(StreamKey, GroupName, "0-0", createStream: true);
                }
                catch (RedisException ex) when (ex.Message.Contains("BUSYGROUP", StringComparison.OrdinalIgnoreCase))
                {
                    // The consumer group already exists.
                }

                // Observe the entire consumer-group backlog and reclaim entries abandoned by dead instances.
                var pendingInfo = await db.StreamPendingAsync(StreamKey, GroupName);
                GameCommandMetrics.GameOutboxPendingEntries.Set(pendingInfo.PendingMessageCount);

                var idlePending = await db.StreamPendingMessagesAsync(StreamKey, GroupName, 32, RedisValue.Null);
                var idleForRetry = idlePending.Where(item => item.IdleTimeInMilliseconds >= 30_000).ToArray();
                foreach (var exhausted in idleForRetry.Where(item => item.DeliveredCount >= 5))
                {
                    var original = await db.StreamRangeAsync(StreamKey, exhausted.MessageId, exhausted.MessageId, 1);
                    if (original.Length > 0)
                    {
                        var deadLetterFields = original[0].Values
                            .Append(new NameValueEntry("originalEntryId", exhausted.MessageId))
                            .Append(new NameValueEntry("deadLetterReason", "delivery_attempts_exhausted"))
                            .ToArray();
                        await db.StreamAddAsync(DeadLetterStreamKey, deadLetterFields);
                        await db.StreamTrimAsync(DeadLetterStreamKey, 10_000, useApproximateMaxLength: true);
                    }
                    logger.LogError("Game event {EntryId} exceeded the delivery retry limit and was moved to the dead-letter stream.", exhausted.MessageId);
                    await AcknowledgeAndDeleteAsync(db, exhausted.MessageId);
                }

                var reclaimIds = idleForRetry
                    .Where(item => item.DeliveredCount < 5)
                    .Select(item => item.MessageId)
                    .ToArray();
                if (reclaimIds.Length > 0)
                {
                    var reclaimed = await db.StreamClaimAsync(
                        StreamKey, GroupName, _consumerName, 30_000, reclaimIds);
                    if (reclaimed.Length > 0)
                    {
                        await DeliverBatchAsync(db, reclaimed, stoppingToken);
                        continue;
                    }
                }

                var entries = await db.StreamReadGroupAsync(StreamKey, GroupName, _consumerName, ">", 32);
                if (entries.Length == 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(400), stoppingToken);
                    continue;
                }

                await DeliverBatchAsync(db, entries, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Game event outbox polling failed; entries remain pending for retry.");
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }
    }

    private async Task DeliverBatchAsync(IDatabase db, StreamEntry[] entries, CancellationToken ct)
    {
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var fields = entry.Values.ToDictionary(x => x.Name.ToString(), x => x.Value.ToString(), StringComparer.Ordinal);
            var roomId = fields.GetValueOrDefault("roomId");
            var eventType = fields.GetValueOrDefault("eventType");
            var payload = fields.GetValueOrDefault("payload") ?? "{}";
            var version = long.TryParse(fields.GetValueOrDefault("version"), out var parsedVersion) ? parsedVersion : 0;
            var isPrivate = fields.GetValueOrDefault("isPrivate") == "1";
            var recipient = fields.GetValueOrDefault("recipientMemberId");

            if (string.IsNullOrWhiteSpace(roomId) || string.IsNullOrWhiteSpace(eventType))
            {
                logger.LogWarning("Discarding malformed outbox entry {EntryId}.", entry.Id);
                await AcknowledgeAndDeleteAsync(db, entry.Id);
                continue;
            }

            var room = await rooms.GetByIdAsync(roomId, ct);
            var session = await sessions.GetByRoomIdAsync(roomId, ct);
            if (room is null || room.Status != OkParty.Domain.Rooms.RoomStatus.InGame || session is null)
            {
                await AcknowledgeAndDeleteAsync(db, entry.Id);
                continue;
            }

            if (eventType == "platform.timer_scheduled")
            {
                using var document = JsonDocument.Parse(payload);
                var dueAt = document.RootElement.GetProperty("dueAtUnixMs").GetInt64();
                await timers.ScheduleAsync(roomId, DateTimeOffset.FromUnixTimeMilliseconds(dueAt), ct);
            }
            else if (eventType == "platform.timer_cancelled")
            {
                await timers.RemoveAsync(roomId, ct);
            }
            else if (eventType == "platform.room_started")
            {
                using var document = JsonDocument.Parse(payload);
                await hub.Clients.Group($"room:{roomId}").SendAsync("RoomGameStarted",
                    new { roomId, version, payload = document.RootElement.Clone() }, ct);
            }
            else if (eventType == "platform.version_advanced")
            {
                await hub.Clients.Group($"room:{roomId}").SendAsync("GameVersionAdvanced",
                    new { roomId, version }, ct);
            }
            else if (isPrivate)
            {
                if (!string.IsNullOrWhiteSpace(recipient))
                {
                    using var document = JsonDocument.Parse(payload);
                    await hub.Clients.Group($"member:{recipient}").SendAsync("GameEvent",
                        new { roomId, version, type = eventType, payload = document.RootElement.Clone() }, ct);
                }
            }
            else
            {
                using var document = JsonDocument.Parse(payload);
                await hub.Clients.Group($"room:{roomId}").SendAsync("GameEvent",
                    new { roomId, version, type = eventType, payload = document.RootElement.Clone() }, ct);
            }

            await AcknowledgeAndDeleteAsync(db, entry.Id);
        }
    }

    private static async Task AcknowledgeAndDeleteAsync(IDatabase db, RedisValue entryId)
    {
        await db.StreamAcknowledgeAsync(StreamKey, GroupName, entryId);
        await db.StreamDeleteAsync(StreamKey, [entryId]);
    }
}
