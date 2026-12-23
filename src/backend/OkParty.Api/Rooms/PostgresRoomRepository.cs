using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using OkParty.Domain.Rooms;

namespace OkParty.Api.Rooms;

public sealed class PostgresRoomRepository(NpgsqlDataSource dataSource) : IRoomRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task AddAsync(Room room, CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO rooms (id, code, snapshot, created_at, version)
            VALUES (@id, @code, @snapshot, @created_at, @version)
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", room.Id);
        command.Parameters.AddWithValue("code", room.Code.Trim().ToUpperInvariant());
        command.Parameters.Add(new NpgsqlParameter("snapshot", NpgsqlDbType.Jsonb)
        { Value = JsonSerializer.Serialize(room.ToSnapshot(), JsonOptions) });
        command.Parameters.AddWithValue("created_at", room.CreatedAt);
        command.Parameters.AddWithValue("version", room.Version);
        try { await command.ExecuteNonQueryAsync(cancellationToken); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        { throw new InvalidOperationException("Room code collision; retry room creation.", ex); }
    }

    public async Task SaveAsync(Room room, CancellationToken cancellationToken)
    {
        var expectedVersion = room.Version;
        var nextVersion = checked(expectedVersion + 1);
        room.SetVersion(nextVersion);
        const string sql = """
            UPDATE rooms SET snapshot = @snapshot, version = @next_version
            WHERE id = @id AND version = @expected_version
            """;
        try
        {
            await using var command = dataSource.CreateCommand(sql);
            command.Parameters.AddWithValue("id", room.Id);
            command.Parameters.AddWithValue("expected_version", expectedVersion);
            command.Parameters.AddWithValue("next_version", nextVersion);
            command.Parameters.Add(new NpgsqlParameter("snapshot", NpgsqlDbType.Jsonb)
            { Value = JsonSerializer.Serialize(room.ToSnapshot(), JsonOptions) });
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new InvalidOperationException("room.version_conflict");
        }
        catch
        {
            room.SetVersion(expectedVersion);
            throw;
        }
    }

    public async Task DeleteAsync(Room room, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("DELETE FROM rooms WHERE id = @id AND version = @version");
        command.Parameters.AddWithValue("id", room.Id);
        command.Parameters.AddWithValue("version", room.Version);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("room.version_conflict");
    }

    public Task<Room?> GetByIdAsync(string roomId, CancellationToken cancellationToken) =>
        GetAsync("SELECT snapshot, version FROM rooms WHERE id = @value", roomId, cancellationToken);

    public Task<Room?> GetByCodeAsync(string code, CancellationToken cancellationToken) =>
        GetAsync("SELECT snapshot, version FROM rooms WHERE code = @value", code.Trim().ToUpperInvariant(), cancellationToken);

    private async Task<Room?> GetAsync(string sql, string value, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("value", value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var json = reader.GetString(0);
        var version = reader.GetInt64(1);
        var snapshot = JsonSerializer.Deserialize<RoomSnapshot>(json, JsonOptions)
            ?? throw new InvalidOperationException("Stored room snapshot is invalid.");
        return Room.FromSnapshot(snapshot with { Version = version });
    }
}
