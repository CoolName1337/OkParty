using Npgsql;

namespace OkParty.Api.Infrastructure;

public static class PostgresDatabase
{
    public static async Task InitializeAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken = default)
    {
        const string sql = """
            CREATE TABLE IF NOT EXISTS rooms (
                id text PRIMARY KEY,
                code varchar(6) NOT NULL UNIQUE,
                snapshot jsonb NOT NULL,
                created_at timestamptz NOT NULL
            );

            CREATE TABLE IF NOT EXISTS game_sessions (
                room_id text PRIMARY KEY REFERENCES rooms(id) ON DELETE CASCADE,
                game_id text NOT NULL,
                version bigint NOT NULL,
                snapshot jsonb NOT NULL,
                updated_at timestamptz NOT NULL DEFAULT now()
            );

            CREATE TABLE IF NOT EXISTS game_commands (
                room_id text NOT NULL REFERENCES game_sessions(room_id) ON DELETE CASCADE,
                command_id varchar(256) NOT NULL,
                result jsonb NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                PRIMARY KEY (room_id, command_id)
            );

            CREATE TABLE IF NOT EXISTS outbox_events (
                id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                room_id text NOT NULL,
                version bigint NOT NULL,
                event_type text NOT NULL,
                payload jsonb NOT NULL,
                is_private boolean NOT NULL DEFAULT false,
                recipient_member_id text NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                dispatched_at timestamptz NULL
            );

            CREATE INDEX IF NOT EXISTS ix_outbox_events_pending
                ON outbox_events (id) WHERE dispatched_at IS NULL;
            """;

        await using var command = dataSource.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
