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
            INSERT INTO rooms (id, code, snapshot, created_at)
            VALUES (@id, @code, @snapshot, @created_at)
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", room.Id);
        command.Parameters.AddWithValue("code", room.Code.Trim().ToUpperInvariant());
        command.Parameters.Add(new NpgsqlParameter("snapshot", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(room.ToSnapshot(), JsonOptions)
        });
        command.Parameters.AddWithValue("created_at", room.CreatedAt);
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new InvalidOperationException("Room code collision; retry room creation.", ex);
        }
    }

    public async Task SaveAsync(Room room, CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE rooms SET snapshot = @snapshot WHERE id = @id
            """;
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("id", room.Id);
        command.Parameters.Add(new NpgsqlParameter("snapshot", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(room.ToSnapshot(), JsonOptions)
        });
        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
            throw new InvalidOperationException("Room does not exist.");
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
        GetAsync("SELECT snapshot FROM rooms WHERE id = @value", roomId, cancellationToken);

    public Task<Room?> GetByCodeAsync(string code, CancellationToken cancellationToken) =>
        GetAsync("SELECT snapshot FROM rooms WHERE code = @value", code.Trim().ToUpperInvariant(), cancellationToken);

    private async Task<Room?> GetAsync(string sql, string value, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("value", value);
        var json = await command.ExecuteScalarAsync(cancellationToken) as string;
        if (json is null) return null;
        var snapshot = JsonSerializer.Deserialize<RoomSnapshot>(json, JsonOptions)
            ?? throw new InvalidOperationException("Stored room snapshot is invalid.");
        return Room.FromSnapshot(snapshot);
    }
}
