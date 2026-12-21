using System.Text.Json;
using System.Diagnostics;
using Npgsql;
using NpgsqlTypes;

namespace OkParty.Api.Games;

/// <summary>PostgreSQL source of truth for game sessions, command idempotency, and durable outbox events.</summary>
public sealed class PostgresGameSessionRepository(NpgsqlDataSource dataSource) : IGameSessionRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task SaveAsync(GameSession session, CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO game_sessions (room_id, game_id, version, snapshot, updated_at)
            VALUES (@room_id, @game_id, @version, @snapshot, now())
            ON CONFLICT (room_id) DO UPDATE SET
                game_id = EXCLUDED.game_id,
                version = EXCLUDED.version,
                snapshot = EXCLUDED.snapshot,
                updated_at = now()
            """;
        await using var command = dataSource.CreateCommand(sql);
        AddSessionParameters(command, session);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<GameSession?> GetByRoomIdAsync(string roomId, CancellationToken cancellationToken)
    {
        const string sql = "SELECT snapshot FROM game_sessions WHERE room_id = @room_id";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("room_id", roomId);
        var json = await command.ExecuteScalarAsync(cancellationToken) as string;
        return json is null ? null : JsonSerializer.Deserialize<GameSession>(json, JsonOptions);
    }

    public async Task DeleteAsync(string roomId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var outbox = new NpgsqlCommand("DELETE FROM outbox_events WHERE room_id = @room_id", connection, transaction))
        {
            outbox.Parameters.AddWithValue("room_id", roomId);
            await outbox.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var session = new NpgsqlCommand("DELETE FROM game_sessions WHERE room_id = @room_id", connection, transaction))
        {
            session.Parameters.AddWithValue("room_id", roomId);
            await session.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<string?> GetCommandResultAsync(string roomId, string commandId, CancellationToken cancellationToken)
    {
        const string sql = "SELECT result::text FROM game_commands WHERE room_id = @room_id AND command_id = @command_id";
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("room_id", roomId);
        command.Parameters.AddWithValue("command_id", commandId);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    public async Task<bool> TryCommitCommandAsync(GameSession session, long expectedVersion, string commandId,
        string commandResult, string outboxEventsJson, CancellationToken cancellationToken)
    {
        var connectionStopwatch = Stopwatch.StartNew();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        GameCommandMetrics.PostgresConnectionOpenSeconds.Observe(connectionStopwatch.Elapsed.TotalSeconds);

        var transactionStopwatch = Stopwatch.StartNew();
        try
        {
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            const string updateSql = """
                UPDATE game_sessions
                SET game_id = @game_id, version = @version, snapshot = @snapshot, updated_at = now()
                WHERE room_id = @room_id AND version = @expected_version
                """;
            await using (var update = new NpgsqlCommand(updateSql, connection, transaction))
            {
                AddSessionParameters(update, session);
                update.Parameters.AddWithValue("expected_version", expectedVersion);
                if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return false;
                }
            }

            try
            {
                const string commandSql = """
                    INSERT INTO game_commands (room_id, command_id, result)
                    VALUES (@room_id, @command_id, @result)
                    """;
                await using (var insert = new NpgsqlCommand(commandSql, connection, transaction))
                {
                    insert.Parameters.AddWithValue("room_id", session.RoomId);
                    insert.Parameters.AddWithValue("command_id", commandId);
                    insert.Parameters.Add(new NpgsqlParameter("result", NpgsqlDbType.Jsonb) { Value = commandResult });
                    await insert.ExecuteNonQueryAsync(cancellationToken);
                }

                await InsertOutboxEventsAsync(connection, transaction, outboxEventsJson, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return true;
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }
        }
        finally
        {
            GameCommandMetrics.GameCommandTransactionSeconds.Observe(transactionStopwatch.Elapsed.TotalSeconds);
        }
    }

    internal static async Task InsertOutboxEventsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string eventsJson, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(eventsJson);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            const string sql = """
                INSERT INTO outbox_events
                    (room_id, version, event_type, payload, is_private, recipient_member_id)
                VALUES (@room_id, @version, @event_type, @payload, @is_private, @recipient)
                """;
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue("room_id", item.GetProperty("roomId").GetString()!);
            command.Parameters.AddWithValue("version", item.GetProperty("version").GetInt64());
            command.Parameters.AddWithValue("event_type", item.GetProperty("eventType").GetString()!);
            command.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb)
            {
                Value = item.GetProperty("payload").GetString() ?? "{}"
            });
            command.Parameters.AddWithValue("is_private", item.GetProperty("isPrivate").GetBoolean());
            var recipient = item.GetProperty("recipientMemberId");
            command.Parameters.AddWithValue("recipient", recipient.ValueKind == JsonValueKind.Null
                ? DBNull.Value : recipient.GetString() is { Length: > 0 } value ? value : DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    internal static void AddSessionParameters(NpgsqlCommand command, GameSession session)
    {
        command.Parameters.AddWithValue("room_id", session.RoomId);
        command.Parameters.AddWithValue("game_id", session.GameId);
        command.Parameters.AddWithValue("version", session.Version);
        command.Parameters.Add(new NpgsqlParameter("snapshot", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(session, JsonOptions)
        });
    }
}
