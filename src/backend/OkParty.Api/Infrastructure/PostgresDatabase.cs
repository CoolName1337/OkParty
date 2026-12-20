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
        // Acquire the transaction-scoped lock before even bootstrapping the migration table.
        // Otherwise parallel first-start requests can race while PostgreSQL creates its table type.
        await using (var migrationLock = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@lock_id)", connection, transaction))
        { migrationLock.Parameters.AddWithValue("lock_id", MigrationLockId); await migrationLock.ExecuteNonQueryAsync(cancellationToken); }
        await using (var createHistory = new NpgsqlCommand("CREATE TABLE IF NOT EXISTS schema_migrations (version integer PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())", connection, transaction))
            await createHistory.ExecuteNonQueryAsync(cancellationToken);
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
        const string accountAndContentSql = """
            CREATE TABLE users (
                id uuid PRIMARY KEY,
                email text NOT NULL,
                display_name text NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now()
            );
            CREATE TABLE external_logins (
                provider text NOT NULL,
                provider_subject text NOT NULL,
                user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                created_at timestamptz NOT NULL DEFAULT now(),
                PRIMARY KEY (provider, provider_subject)
            );
            ALTER TABLE guest_identities
                ADD COLUMN user_id uuid NULL REFERENCES users(id) ON DELETE SET NULL;
            CREATE INDEX ix_guest_identities_user ON guest_identities (user_id) WHERE user_id IS NOT NULL;

            CREATE TABLE content_items (
                id uuid PRIMARY KEY,
                owner_user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                content_type_id varchar(120) NOT NULL,
                title varchar(100) NOT NULL,
                description varchar(1000) NULL,
                visibility varchar(16) NOT NULL DEFAULT 'private'
                    CHECK (visibility IN ('private', 'unlisted', 'public')),
                status varchar(16) NOT NULL DEFAULT 'draft'
                    CHECK (status IN ('draft', 'published', 'archived')),
                current_version integer NOT NULL CHECK (current_version > 0),
                created_at timestamptz NOT NULL,
                updated_at timestamptz NOT NULL
            );
            CREATE INDEX ix_content_items_owner_updated ON content_items (owner_user_id, updated_at DESC);

            CREATE TABLE content_versions (
                content_id uuid NOT NULL REFERENCES content_items(id) ON DELETE CASCADE,
                version integer NOT NULL CHECK (version > 0),
                schema_version integer NOT NULL CHECK (schema_version > 0),
                payload jsonb NOT NULL,
                created_by_user_id uuid NOT NULL REFERENCES users(id),
                created_at timestamptz NOT NULL,
                PRIMARY KEY (content_id, version)
            );
            CREATE TABLE content_access (
                content_id uuid NOT NULL REFERENCES content_items(id) ON DELETE CASCADE,
                user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                permission varchar(16) NOT NULL CHECK (permission IN ('read', 'edit')),
                created_at timestamptz NOT NULL DEFAULT now(),
                PRIMARY KEY (content_id, user_id)
            );
            """;
        await using var checkAccounts = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = 3)", connection, transaction);
        var accountsApplied = (bool)(await checkAccounts.ExecuteScalarAsync(cancellationToken))!;
        if (!accountsApplied)
        {
            await using var accountMigration = new NpgsqlCommand(accountAndContentSql, connection, transaction);
            await accountMigration.ExecuteNonQueryAsync(cancellationToken);
            await using var recordAccounts = new NpgsqlCommand("INSERT INTO schema_migrations (version) VALUES (3)", connection, transaction);
            await recordAccounts.ExecuteNonQueryAsync(cancellationToken);
        }
        const string mediaSql = """
            CREATE TABLE media_assets (
                id uuid PRIMARY KEY,
                owner_user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                storage_key text NOT NULL UNIQUE,
                original_file_name varchar(180) NOT NULL,
                content_type varchar(120) NOT NULL,
                size_bytes bigint NOT NULL CHECK (size_bytes > 0),
                sha256 char(64) NOT NULL,
                created_at timestamptz NOT NULL
            );
            CREATE INDEX ix_media_assets_owner_created ON media_assets(owner_user_id, created_at DESC);
            """;
        await using var checkMedia = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = 4)", connection, transaction);
        var mediaApplied = (bool)(await checkMedia.ExecuteScalarAsync(cancellationToken))!;
        if (!mediaApplied)
        {
            await using var mediaMigration = new NpgsqlCommand(mediaSql, connection, transaction);
            await mediaMigration.ExecuteNonQueryAsync(cancellationToken);
            await using var recordMedia = new NpgsqlCommand("INSERT INTO schema_migrations (version) VALUES (4)", connection, transaction);
            await recordMedia.ExecuteNonQueryAsync(cancellationToken);
        }
        const string publishingSql = """
            ALTER TABLE content_items
                ADD COLUMN published_at timestamptz NULL,
                ADD COLUMN moderation_state varchar(24) NOT NULL DEFAULT 'clear'
                    CHECK (moderation_state IN ('clear', 'under_review', 'restricted', 'removed')),
                ADD COLUMN moderation_reason varchar(500) NULL;
            CREATE INDEX ix_content_public_discovery
                ON content_items (content_type_id, published_at DESC)
                WHERE status = 'published' AND visibility = 'public' AND moderation_state = 'clear';

            CREATE TABLE content_reports (
                id uuid PRIMARY KEY,
                content_id uuid NOT NULL REFERENCES content_items(id) ON DELETE CASCADE,
                reporter_user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                reason varchar(32) NOT NULL,
                details varchar(1000) NULL,
                status varchar(16) NOT NULL DEFAULT 'open'
                    CHECK (status IN ('open', 'reviewed', 'dismissed', 'actioned')),
                created_at timestamptz NOT NULL,
                resolved_at timestamptz NULL,
                resolved_by_user_id uuid NULL REFERENCES users(id),
                UNIQUE (content_id, reporter_user_id)
            );
            CREATE INDEX ix_content_reports_queue ON content_reports (status, created_at);

            CREATE TABLE content_moderation_events (
                id uuid PRIMARY KEY,
                content_id uuid NOT NULL REFERENCES content_items(id) ON DELETE CASCADE,
                actor_user_id uuid NULL REFERENCES users(id),
                action varchar(32) NOT NULL,
                reason varchar(1000) NULL,
                previous_state varchar(24) NULL,
                new_state varchar(24) NULL,
                created_at timestamptz NOT NULL
            );
            CREATE INDEX ix_content_moderation_events_content
                ON content_moderation_events (content_id, created_at DESC);
            """;
        await using var checkPublishing = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = 5)", connection, transaction);
        var publishingApplied = (bool)(await checkPublishing.ExecuteScalarAsync(cancellationToken))!;
        if (!publishingApplied)
        {
            await using var publishingMigration = new NpgsqlCommand(publishingSql, connection, transaction);
            await publishingMigration.ExecuteNonQueryAsync(cancellationToken);
            await using var recordPublishing = new NpgsqlCommand("INSERT INTO schema_migrations (version) VALUES (5)", connection, transaction);
            await recordPublishing.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }
}
