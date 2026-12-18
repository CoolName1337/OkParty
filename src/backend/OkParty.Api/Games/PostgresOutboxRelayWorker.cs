using Microsoft.AspNetCore.SignalR;
using Npgsql;
using StackExchange.Redis;
using OkParty.Api.Rooms;

namespace OkParty.Api.Games;

/// <summary>Relays durable PostgreSQL outbox rows into Redis Streams for the existing SignalR/timer dispatcher.</summary>
public sealed class PostgresOutboxRelayWorker(
    NpgsqlDataSource dataSource,
    IConnectionMultiplexer redis,
    ILogger<PostgresOutboxRelayWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var database = redis.GetDatabase();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var dispatched = await DispatchBatchAsync(database, stoppingToken);
                if (!dispatched) await Task.Delay(TimeSpan.FromMilliseconds(400), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "PostgreSQL outbox relay failed; durable events will be retried.");
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }
    }

    private async Task<bool> DispatchBatchAsync(IDatabase redisDatabase, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        const string sql = """
            SELECT id, room_id, version, event_type, payload::text, is_private, recipient_member_id
            FROM outbox_events
            WHERE dispatched_at IS NULL
            ORDER BY id
            FOR UPDATE SKIP LOCKED
            LIMIT 32
            """;
        var rows = new List<(long Id, string RoomId, long Version, string EventType, string Payload, bool Private, string? Recipient)>();
        await using (var command = new NpgsqlCommand(sql, connection, transaction))
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                rows.Add((reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetString(3),
                    reader.GetString(4), reader.GetBoolean(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        if (rows.Count == 0)
        {
            await transaction.CommitAsync(ct);
            return false;
        }

        foreach (var row in rows)
        {
            await redisDatabase.StreamAddAsync("okparty:outbox:game-events",
            [
                new NameValueEntry("roomId", row.RoomId),
                new NameValueEntry("version", row.Version),
                new NameValueEntry("eventType", row.EventType),
                new NameValueEntry("payload", row.Payload),
                new NameValueEntry("isPrivate", row.Private ? "1" : "0"),
                new NameValueEntry("recipientMemberId", row.Recipient ?? "")
            ]);
            await using var mark = new NpgsqlCommand(
                "UPDATE outbox_events SET dispatched_at = now() WHERE id = @id", connection, transaction);
            mark.Parameters.AddWithValue("id", row.Id);
            await mark.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return true;
    }
}
