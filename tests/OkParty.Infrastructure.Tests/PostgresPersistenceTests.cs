using Xunit;
using System.Text.Json;
using Npgsql;
using OkParty.Api.Games;
using OkParty.Api.Infrastructure;
using OkParty.Api.Rooms;
using OkParty.Contracts.Games;
using OkParty.Domain.Rooms;

namespace OkParty.Infrastructure.Tests;

public sealed class PostgresPersistenceTests
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
        ?? "Host=localhost;Port=5432;Database=okparty;Username=okparty;Password=okparty";

    private static async Task<NpgsqlDataSource> CreateDatabaseAsync()
    {
        var dataSource = NpgsqlDataSource.Create(ConnectionString);
        await PostgresDatabase.InitializeAsync(dataSource);
        return dataSource;
    }

    private static Room CreateRoom(string? id = null)
    {
        using var settings = JsonDocument.Parse("{\"mode\":\"test\"}");
        var room = new Room(
            id ?? Guid.NewGuid().ToString("N"),
            Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            Guid.NewGuid().ToString("N"),
            "Host",
            new RoomGameSetup("alias", 1, 8, true, settings.RootElement.Clone()),
            DateTimeOffset.UtcNow);
        return room;
    }

    private static GameSession CreateSession(Room room, long version = 0)
    {
        using var state = JsonDocument.Parse("{\"turn\":1}");
        return new GameSession(room.Id, "alias", 1, version, DateTimeOffset.UtcNow,
            state.RootElement.Clone(), Array.Empty<GameEvent>());
    }

    [Fact]
    public async Task Room_repository_round_trips_snapshot_and_code_index()
    {
        await using var dataSource = await CreateDatabaseAsync();
        var repository = new PostgresRoomRepository(dataSource);
        var room = CreateRoom();

        await repository.AddAsync(room, CancellationToken.None);

        var byId = await repository.GetByIdAsync(room.Id, CancellationToken.None);
        var byCode = await repository.GetByCodeAsync(room.Code.ToLowerInvariant(), CancellationToken.None);

        Assert.NotNull(byId);
        Assert.NotNull(byCode);
        Assert.Equal(room.Id, byId.Id);
        Assert.Equal(room.HostMemberId, byCode.HostMemberId);
        Assert.Equal(room.Members, byCode.Members);
    }

    [Fact]
    public async Task Room_repository_rejects_stale_snapshot_updates()
    {
        await using var dataSource = await CreateDatabaseAsync();
        var repository = new PostgresRoomRepository(dataSource);
        var room = CreateRoom();
        await repository.AddAsync(room, CancellationToken.None);

        var first = await repository.GetByIdAsync(room.Id, CancellationToken.None);
        var stale = await repository.GetByIdAsync(room.Id, CancellationToken.None);
        first!.SetConnection(first.HostMemberId, false);
        await repository.SaveAsync(first, CancellationToken.None);

        stale!.SetConnection(stale.HostMemberId, false);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => repository.SaveAsync(stale, CancellationToken.None));

        Assert.Equal("room.version_conflict", exception.Message);
        var persisted = await repository.GetByIdAsync(room.Id, CancellationToken.None);
        Assert.Equal(1, persisted!.Version);
        Assert.False(persisted.Members.Single(x => x.MemberId == room.HostMemberId).IsConnected);
    }

    [Fact]
    public async Task Launch_commit_persists_room_session_and_outbox_as_one_transaction()
    {
        await using var dataSource = await CreateDatabaseAsync();
        var rooms = new PostgresRoomRepository(dataSource);
        var room = CreateRoom();
        await rooms.AddAsync(room, CancellationToken.None);
        room.Start(room.HostMemberId);

        var session = CreateSession(room);
        var committer = new PostgresRoomLaunchCommitter(dataSource);
        await committer.CommitAsync(room, session, DateTimeOffset.UtcNow,
            [new GameEvent("alias.started", JsonSerializer.SerializeToElement(new { round = 1 }))],
            null, CancellationToken.None);

        var persistedRoom = await rooms.GetByIdAsync(room.Id, CancellationToken.None);
        var sessions = new PostgresGameSessionRepository(dataSource);
        var persistedSession = await sessions.GetByRoomIdAsync(room.Id, CancellationToken.None);
        await using var countCommand = dataSource.CreateCommand(
            "SELECT count(*) FROM outbox_events WHERE room_id = @room_id AND dispatched_at IS NULL");
        countCommand.Parameters.AddWithValue("room_id", room.Id);
        var pendingEvents = (long)(await countCommand.ExecuteScalarAsync())!;

        Assert.Equal(RoomStatus.InGame, persistedRoom!.Status);
        Assert.Equal(1, persistedRoom.Version);
        Assert.Equal(session.Version, persistedSession!.Version);
        Assert.Equal(4L, pendingEvents);
    }

    [Fact]
    public async Task Concurrent_commands_only_commit_one_version_and_its_outbox()
    {
        await using var dataSource = await CreateDatabaseAsync();
        var rooms = new PostgresRoomRepository(dataSource);
        var room = CreateRoom();
        await rooms.AddAsync(room, CancellationToken.None);
        var repository = new PostgresGameSessionRepository(dataSource);
        var initial = CreateSession(room);
        await repository.SaveAsync(initial, CancellationToken.None);

        var first = initial with { Version = 1 };
        var second = initial with { Version = 1 };
        var firstTask = repository.TryCommitCommandAsync(first, 0, "member-a:command-a",
            "{\"accepted\":true}", CreateOutbox(room.Id, "command.a"), CancellationToken.None);
        var secondTask = repository.TryCommitCommandAsync(second, 0, "member-b:command-b",
            "{\"accepted\":true}", CreateOutbox(room.Id, "command.b"), CancellationToken.None);

        var results = await Task.WhenAll(firstTask, secondTask);
        var persisted = await repository.GetByRoomIdAsync(room.Id, CancellationToken.None);
        await using var countCommand = dataSource.CreateCommand(
            "SELECT count(*) FROM outbox_events WHERE room_id = @room_id");
        countCommand.Parameters.AddWithValue("room_id", room.Id);
        var outboxCount = (long)(await countCommand.ExecuteScalarAsync())!;

        Assert.Single(results.Where(x => x));
        Assert.Single(results.Where(x => !x));
        Assert.Equal(1L, persisted!.Version);
        Assert.Equal(1L, outboxCount);
    }

    [Fact]
    public async Task Duplicate_command_id_does_not_advance_session_twice()
    {
        await using var dataSource = await CreateDatabaseAsync();
        var rooms = new PostgresRoomRepository(dataSource);
        var room = CreateRoom();
        await rooms.AddAsync(room, CancellationToken.None);
        var repository = new PostgresGameSessionRepository(dataSource);
        var initial = CreateSession(room);
        await repository.SaveAsync(initial, CancellationToken.None);

        var next = initial with { Version = 1 };
        Assert.True(await repository.TryCommitCommandAsync(next, 0, "member-a:stable-command",
            "{\"accepted\":true}", CreateOutbox(room.Id, "command.once"), CancellationToken.None));

        var duplicate = next with { Version = 2 };
        Assert.False(await repository.TryCommitCommandAsync(duplicate, 1, "member-a:stable-command",
            "{\"accepted\":true}", CreateOutbox(room.Id, "command.twice"), CancellationToken.None));

        var persisted = await repository.GetByRoomIdAsync(room.Id, CancellationToken.None);
        Assert.Equal(1, persisted!.Version);
        var replayJson = await repository.GetCommandResultAsync(room.Id, "member-a:stable-command", CancellationToken.None);
        Assert.True(JsonDocument.Parse(replayJson!).RootElement.GetProperty("accepted").GetBoolean());
    }

    [Fact]
    public async Task Failed_launch_rolls_back_room_transition_and_outbox()
    {
        await using var dataSource = await CreateDatabaseAsync();
        var rooms = new PostgresRoomRepository(dataSource);
        var room = CreateRoom();
        await rooms.AddAsync(room, CancellationToken.None);
        var committer = new PostgresRoomLaunchCommitter(dataSource);
        room.Start(room.HostMemberId);
        var session = CreateSession(room);

        await committer.CommitAsync(room, session, DateTimeOffset.UtcNow, [],
            null, CancellationToken.None);

        var retryRoom = await rooms.GetByIdAsync(room.Id, CancellationToken.None);
        Assert.NotNull(retryRoom);
        // The session primary key makes a second launch fail after the room UPDATE; transaction rollback must preserve data.
        await Assert.ThrowsAsync<PostgresException>(() => committer.CommitAsync(retryRoom, session,
            DateTimeOffset.UtcNow, [], null, CancellationToken.None));

        var persistedRoom = await rooms.GetByIdAsync(room.Id, CancellationToken.None);
        Assert.Equal(RoomStatus.InGame, persistedRoom!.Status);
        await using var countCommand = dataSource.CreateCommand(
            "SELECT count(*) FROM outbox_events WHERE room_id = @room_id");
        countCommand.Parameters.AddWithValue("room_id", room.Id);
        Assert.Equal(3L, (long)(await countCommand.ExecuteScalarAsync())!);
    }

    private static string CreateOutbox(string roomId, string eventType) =>
        JsonSerializer.Serialize(new[]
        {
            new
            {
                roomId,
                version = 1L,
                eventType,
                payload = "{}",
                isPrivate = false,
                recipientMemberId = (string?)null
            }
        });
}
