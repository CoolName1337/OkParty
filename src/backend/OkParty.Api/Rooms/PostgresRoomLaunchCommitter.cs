using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using OkParty.Api.Games;
using OkParty.Contracts.Games;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Rooms;

/// <summary>Commits the room transition, initial session, and durable launch events in one PostgreSQL transaction.</summary>
public sealed class PostgresRoomLaunchCommitter(NpgsqlDataSource dataSource) : IRoomLaunchCommitter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task CommitAsync(Room room, GameSession session, DateTimeOffset startedAt,
        IReadOnlyList<GameEvent> startEvents, DateTimeOffset? nextDeadline, CancellationToken cancellationToken)
    {
        var events = new[] { new GameEvent("platform.room_started",
                JsonSerializer.SerializeToElement(new { session.GameId, startedAt })) }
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

        var expectedRoomVersion = room.Version;
        var nextRoomVersion = checked(expectedRoomVersion + 1);
        room.SetVersion(nextRoomVersion);
        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            const string roomSql = """
                UPDATE rooms SET snapshot = @snapshot, version = @next_version
                WHERE id = @id AND version = @expected_version
                """;
            await using (var updateRoom = new NpgsqlCommand(roomSql, connection, transaction))
            {
                updateRoom.Parameters.AddWithValue("id", room.Id);
                updateRoom.Parameters.AddWithValue("expected_version", expectedRoomVersion);
                updateRoom.Parameters.AddWithValue("next_version", nextRoomVersion);
                updateRoom.Parameters.Add(new NpgsqlParameter("snapshot", NpgsqlDbType.Jsonb)
                { Value = JsonSerializer.Serialize(room.ToSnapshot(), JsonOptions) });
                if (await updateRoom.ExecuteNonQueryAsync(cancellationToken) != 1)
                    throw new InvalidOperationException("room.version_conflict");
            }

            const string sessionSql = """
                INSERT INTO game_sessions (room_id, game_id, version, snapshot)
                VALUES (@room_id, @game_id, @version, @snapshot)
                """;
            await using (var insertSession = new NpgsqlCommand(sessionSql, connection, transaction))
            {
                PostgresGameSessionRepository.AddSessionParameters(insertSession, session);
                await insertSession.ExecuteNonQueryAsync(cancellationToken);
            }

            await PostgresGameSessionRepository.InsertOutboxEventsAsync(connection, transaction,
                JsonSerializer.Serialize(events), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            room.SetVersion(expectedRoomVersion);
            throw;
        }
    }
}
