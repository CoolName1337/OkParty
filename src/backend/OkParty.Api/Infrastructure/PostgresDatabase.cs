using Npgsql;

namespace OkParty.Api.Infrastructure;

public static class PostgresDatabase
{
    private const long MigrationLockId = 726020261219;

    public static async Task InitializeAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken = default)
    {
        const string migrationSql = """
            CREATE TABLE rooms (
                id text PRIMARY KEY,
                code varchar(6) NOT NULL UNIQUE,
                snapshot jsonb NOT NULL,
                created_at timestamptz NOT NULL
            );
            CREATE TABLE game_sessions (
                room_id text PRIMARY KEY REFERENCES rooms(id) ON DELETE CASCADE,
                game_id text NOT NULL, version bigint NOT NULL, snapshot jsonb NOT NULL,
                updated_at timestamptz NOT NULL DEFAULT now()
            );
            CREATE TABLE game_commands (
                room_id text NOT NULL REFERENCES game_sessions(room_id) ON DELETE CASCADE,
                command_id varchar(256) NOT NULL, result jsonb NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                PRIMARY KEY (room_id, command_id)
            );
            CREATE TABLE outbox_events (
                id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                room_id text NOT NULL, version bigint NOT NULL, event_type text NOT NULL,
                payload jsonb NOT NULL, is_private boolean NOT NULL DEFAULT false,
                recipient_member_id text NULL, created_at timestamptz NOT NULL DEFAULT now(),
                dispatched_at timestamptz NULL
            );
            CREATE INDEX ix_outbox_events_pending ON outbox_events (id) WHERE dispatched_at IS NULL;
            """;
        const string guestIdentitySql = """
            CREATE TABLE guest_identities (
                id text PRIMARY KEY,
                created_at timestamptz NOT NULL DEFAULT now()
            );
            CREATE TABLE guest_sessions (
                token_hash char(64) PRIMARY KEY,
                identity_id text NOT NULL REFERENCES guest_identities(id) ON DELETE CASCADE,
                created_at timestamptz NOT NULL DEFAULT now(),
                expires_at timestamptz NOT NULL,
                revoked_at timestamptz NULL
            );
            CREATE INDEX ix_guest_sessions_identity ON guest_sessions (identity_id);
            """;
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var createHistory = new NpgsqlCommand("CREATE TABLE IF NOT EXISTS schema_migrations (version integer PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())", connection, transaction))
            await createHistory.ExecuteNonQueryAsync(cancellationToken);
        await using (var migrationLock = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@lock_id)", connection, transaction))
        { migrationLock.Parameters.AddWithValue("lock_id", MigrationLockId); await migrationLock.ExecuteNonQueryAsync(cancellationToken); }
        await using var check = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = 1)", connection, transaction);
        var applied = (bool)(await check.ExecuteScalarAsync(cancellationToken))!;
        if (!applied)
        {
            await using var migration = new NpgsqlCommand(migrationSql, connection, transaction);
            await migration.ExecuteNonQueryAsync(cancellationToken);
            await using var record = new NpgsqlCommand("INSERT INTO schema_migrations (version) VALUES (1)", connection, transaction);
            await record.ExecuteNonQueryAsync(cancellationToken);
        }
        await using var checkGuest = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = 2)", connection, transaction);
        var guestApplied = (bool)(await checkGuest.ExecuteScalarAsync(cancellationToken))!;
        if (!guestApplied)
        {
            await using var guestMigration = new NpgsqlCommand(guestIdentitySql, connection, transaction);
            await guestMigration.ExecuteNonQueryAsync(cancellationToken);
            await using var recordGuest = new NpgsqlCommand("INSERT INTO schema_migrations (version) VALUES (2)", connection, transaction);
            await recordGuest.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }
}
