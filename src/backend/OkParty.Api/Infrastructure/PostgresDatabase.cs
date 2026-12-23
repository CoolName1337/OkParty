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
        const string billingSql = """
            CREATE TABLE billing_plans (
                code varchar(32) PRIMARY KEY,
                display_name varchar(80) NOT NULL,
                is_active boolean NOT NULL DEFAULT true,
                created_at timestamptz NOT NULL DEFAULT now()
            );

            CREATE TABLE billing_prices (
                id uuid PRIMARY KEY,
                plan_code varchar(32) NULL REFERENCES billing_plans(code),
                product_code varchar(64) NULL,
                market_code varchar(32) NOT NULL DEFAULT 'global',
                country_code char(2) NULL,
                display_locale varchar(16) NOT NULL DEFAULT 'en',
                currency_code char(3) NOT NULL,
                amount_minor bigint NOT NULL CHECK (amount_minor >= 0),
                billing_interval varchar(16) NOT NULL CHECK (billing_interval IN ('month', 'year', 'one_time')),
                provider_code varchar(40) NOT NULL,
                provider_account_code varchar(80) NOT NULL DEFAULT 'pending',
                settlement_currency_code char(3) NULL,
                tax_behavior varchar(16) NOT NULL DEFAULT 'unspecified'
                    CHECK (tax_behavior IN ('unspecified', 'inclusive', 'exclusive')),
                provider_price_reference text NULL,
                valid_from timestamptz NOT NULL DEFAULT now(),
                valid_until timestamptz NULL,
                is_active boolean NOT NULL DEFAULT true,
                CHECK ((plan_code IS NOT NULL) <> (product_code IS NOT NULL))
            );
            CREATE INDEX ix_billing_prices_lookup
                ON billing_prices (plan_code, market_code, country_code, currency_code, valid_from DESC)
                WHERE is_active = true;

            CREATE TABLE billing_provider_accounts (
                provider_code varchar(40) NOT NULL,
                provider_account_code varchar(80) NOT NULL,
                merchant_country_code char(2) NOT NULL,
                settlement_currency_code char(3) NOT NULL,
                account_status varchar(16) NOT NULL DEFAULT 'pending'
                    CHECK (account_status IN ('pending', 'active', 'restricted', 'disabled')),
                capabilities jsonb NOT NULL DEFAULT '{}'::jsonb,
                created_at timestamptz NOT NULL DEFAULT now(),
                PRIMARY KEY (provider_code, provider_account_code)
            );

            CREATE TABLE billing_provider_routes (
                id uuid PRIMARY KEY,
                market_code varchar(32) NOT NULL,
                customer_country_code char(2) NULL,
                payment_method_code varchar(40) NOT NULL,
                provider_code varchar(40) NOT NULL,
                provider_account_code varchar(80) NOT NULL,
                priority integer NOT NULL DEFAULT 100,
                is_enabled boolean NOT NULL DEFAULT false,
                FOREIGN KEY (provider_code, provider_account_code)
                    REFERENCES billing_provider_accounts(provider_code, provider_account_code)
            );
            CREATE INDEX ix_billing_provider_routes_lookup
                ON billing_provider_routes (market_code, customer_country_code, payment_method_code, priority)
                WHERE is_enabled = true;

            CREATE TABLE billing_customers (
                id uuid PRIMARY KEY,
                user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                provider_code varchar(40) NOT NULL,
                provider_account_code varchar(80) NOT NULL DEFAULT 'default',
                provider_customer_id text NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                UNIQUE (provider_code, provider_account_code, provider_customer_id),
                UNIQUE (user_id, provider_code, provider_account_code)
            );

            CREATE TABLE subscriptions (
                id uuid PRIMARY KEY,
                user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                plan_code varchar(32) NOT NULL REFERENCES billing_plans(code),
                price_id uuid NOT NULL REFERENCES billing_prices(id),
                provider_code varchar(40) NOT NULL,
                provider_account_code varchar(80) NOT NULL DEFAULT 'default',
                provider_subscription_id text NOT NULL,
                status varchar(24) NOT NULL CHECK (status IN ('pending', 'trialing', 'active', 'grace_period', 'past_due', 'canceled', 'expired', 'incomplete')),
                current_period_start timestamptz NULL,
                current_period_end timestamptz NULL,
                cancel_at_period_end boolean NOT NULL DEFAULT false,
                created_at timestamptz NOT NULL DEFAULT now(),
                updated_at timestamptz NOT NULL DEFAULT now(),
                UNIQUE (provider_code, provider_account_code, provider_subscription_id)
            );
            CREATE INDEX ix_subscriptions_user_status
                ON subscriptions (user_id, status, current_period_end DESC);

            CREATE TABLE billing_purchases (
                id uuid PRIMARY KEY,
                user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                product_code varchar(64) NOT NULL,
                price_id uuid NOT NULL REFERENCES billing_prices(id),
                provider_code varchar(40) NOT NULL,
                provider_account_code varchar(80) NOT NULL DEFAULT 'default',
                provider_payment_id text NULL,
                status varchar(24) NOT NULL CHECK (status IN ('pending', 'paid', 'failed', 'refunded', 'disputed')),
                purchased_at timestamptz NULL,
                created_at timestamptz NOT NULL DEFAULT now(),
                UNIQUE (provider_code, provider_account_code, provider_payment_id)
            );

            CREATE TABLE entitlement_definitions (
                entitlement_key varchar(120) PRIMARY KEY,
                value_type varchar(16) NOT NULL CHECK (value_type IN ('boolean', 'integer', 'number', 'string')),
                description varchar(300) NOT NULL
            );

            CREATE TABLE plan_entitlements (
                plan_code varchar(32) NOT NULL REFERENCES billing_plans(code) ON DELETE CASCADE,
                entitlement_key varchar(120) NOT NULL REFERENCES entitlement_definitions(entitlement_key),
                value jsonb NOT NULL,
                PRIMARY KEY (plan_code, entitlement_key)
            );

            CREATE TABLE entitlement_grants (
                id uuid PRIMARY KEY,
                user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                entitlement_key varchar(120) NOT NULL REFERENCES entitlement_definitions(entitlement_key),
                value jsonb NOT NULL,
                source_type varchar(24) NOT NULL CHECK (source_type IN ('subscription', 'purchase', 'promotion', 'admin')),
                source_id uuid NULL,
                starts_at timestamptz NOT NULL,
                expires_at timestamptz NULL,
                revoked_at timestamptz NULL,
                created_at timestamptz NOT NULL DEFAULT now()
            );
            CREATE INDEX ix_entitlement_grants_user_active
                ON entitlement_grants (user_id, starts_at, expires_at)
                WHERE revoked_at IS NULL;

            CREATE TABLE usage_counters (
                user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                meter_key varchar(120) NOT NULL,
                period_start timestamptz NOT NULL,
                period_end timestamptz NOT NULL,
                quantity bigint NOT NULL DEFAULT 0 CHECK (quantity >= 0),
                updated_at timestamptz NOT NULL DEFAULT now(),
                PRIMARY KEY (user_id, meter_key, period_start)
            );

            CREATE UNIQUE INDEX ux_subscriptions_one_current_per_user
                ON subscriptions (user_id)
                WHERE status IN ('trialing', 'active', 'grace_period');

            CREATE TABLE billing_transactions (
                id uuid PRIMARY KEY,
                user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
                subscription_id uuid NULL REFERENCES subscriptions(id) ON DELETE SET NULL,
                purchase_id uuid NULL REFERENCES billing_purchases(id) ON DELETE SET NULL,
                provider_code varchar(40) NOT NULL,
                provider_account_code varchar(80) NOT NULL DEFAULT 'default',
                provider_transaction_id text NOT NULL,
                transaction_type varchar(16) NOT NULL
                    CHECK (transaction_type IN ('charge', 'refund', 'dispute', 'adjustment')),
                status varchar(16) NOT NULL
                    CHECK (status IN ('pending', 'succeeded', 'failed', 'reversed')),
                presentment_currency_code char(3) NOT NULL,
                gross_amount_minor bigint NOT NULL CHECK (gross_amount_minor >= 0),
                tax_amount_minor bigint NOT NULL DEFAULT 0 CHECK (tax_amount_minor >= 0),
                net_amount_minor bigint NOT NULL CHECK (net_amount_minor >= 0),
                settlement_currency_code char(3) NULL,
                settlement_amount_minor bigint NULL CHECK (settlement_amount_minor >= 0),
                fx_rate numeric(24, 12) NULL CHECK (fx_rate IS NULL OR fx_rate > 0),
                tax_country_code char(2) NULL,
                tax_behavior varchar(16) NOT NULL DEFAULT 'unspecified'
                    CHECK (tax_behavior IN ('unspecified', 'inclusive', 'exclusive')),
                invoice_reference text NULL,
                occurred_at timestamptz NOT NULL,
                recorded_at timestamptz NOT NULL DEFAULT now(),
                UNIQUE (provider_code, provider_account_code, provider_transaction_id),
                CHECK (gross_amount_minor >= tax_amount_minor),
                CHECK (net_amount_minor = gross_amount_minor - tax_amount_minor)
            );
            CREATE INDEX ix_billing_transactions_user_date
                ON billing_transactions (user_id, occurred_at DESC);

            CREATE TABLE billing_webhook_events (
                id uuid PRIMARY KEY,
                provider_code varchar(40) NOT NULL,
                provider_account_code varchar(80) NOT NULL DEFAULT 'default',
                provider_event_id text NOT NULL,
                payload_hash char(64) NOT NULL,
                event_type varchar(120) NOT NULL,
                processing_status varchar(16) NOT NULL DEFAULT 'received'
                    CHECK (processing_status IN ('received', 'processing', 'processed', 'failed', 'ignored')),
                received_at timestamptz NOT NULL DEFAULT now(),
                processed_at timestamptz NULL,
                last_error varchar(1000) NULL,
                UNIQUE (provider_code, provider_account_code, provider_event_id)
            );

            CREATE TABLE billing_price_books (
                id uuid PRIMARY KEY,
                market_code varchar(32) NOT NULL,
                country_code char(2) NULL,
                currency_code char(3) NOT NULL,
                display_locale varchar(16) NOT NULL,
                is_default boolean NOT NULL DEFAULT false,
                created_at timestamptz NOT NULL DEFAULT now(),
                UNIQUE (market_code, currency_code, display_locale)
            );

            INSERT INTO billing_plans (code, display_name) VALUES
                ('free', 'Free'), ('plus', 'Plus'), ('pro', 'Pro');

            INSERT INTO entitlement_definitions (entitlement_key, value_type, description) VALUES
                ('room.max_players', 'integer', 'Maximum human players in a room, before game-specific caps'),
                ('content.max_packs', 'integer', 'Maximum owned content packs'),
                ('media.storage_bytes', 'integer', 'Maximum media storage in bytes'),
                ('media.max_upload_bytes', 'integer', 'Maximum size of a single media upload in bytes'),
                ('media.download.quality', 'string', 'Maximum media download quality: standard, high, original'),
                ('room.theme.custom', 'boolean', 'Can use custom room backgrounds and themes'),
                ('room.theme.premium_catalog', 'boolean', 'Can use premium room theme catalog'),
                ('social.effects.extended', 'boolean', 'Can use extended player interaction effects'),
                ('social.host_tools.advanced', 'boolean', 'Can use advanced host controls'),
                ('ads.removal', 'boolean', 'Suppresses OkParty-served advertising placements'),
                ('big_screen.host_tools', 'boolean', 'Can use extended Big Screen host tools');

            INSERT INTO plan_entitlements (plan_code, entitlement_key, value) VALUES
                ('free', 'room.max_players', '6'),
                ('free', 'content.max_packs', '3'),
                ('free', 'media.storage_bytes', '125829120'),
                ('free', 'media.max_upload_bytes', '10485760'),
                ('free', 'media.download.quality', '"standard"'),
                ('free', 'room.theme.custom', 'false'),
                ('free', 'room.theme.premium_catalog', 'false'),
                ('free', 'social.effects.extended', 'false'),
                ('free', 'social.host_tools.advanced', 'false'),
                ('free', 'ads.removal', 'false'),
                ('free', 'big_screen.host_tools', 'false'),
                ('plus', 'room.max_players', '16'),
                ('plus', 'content.max_packs', '100'),
                ('plus', 'media.storage_bytes', '21474836480'),
                ('plus', 'media.max_upload_bytes', '104857600'),
                ('plus', 'media.download.quality', '"high"'),
                ('plus', 'room.theme.custom', 'true'),
                ('plus', 'room.theme.premium_catalog', 'true'),
                ('plus', 'social.effects.extended', 'true'),
                ('plus', 'social.host_tools.advanced', 'true'),
                ('plus', 'ads.removal', 'true'),
                ('plus', 'big_screen.host_tools', 'true'),
                ('pro', 'room.max_players', '99'),
                ('pro', 'content.max_packs', '500'),
                ('pro', 'media.storage_bytes', '107374182400'),
                ('pro', 'media.max_upload_bytes', '104857600'),
                ('pro', 'media.download.quality', '"original"'),
                ('pro', 'room.theme.custom', 'true'),
                ('pro', 'room.theme.premium_catalog', 'true'),
                ('pro', 'social.effects.extended', 'true'),
                ('pro', 'social.host_tools.advanced', 'true'),
                ('pro', 'ads.removal', 'true'),
                ('pro', 'big_screen.host_tools', 'true');

            -- USD is the initial reference market. Other currencies/markets are configured
            -- explicitly after provider and settlement onboarding; no FX is guessed here.
            INSERT INTO billing_prices
                (id, plan_code, market_code, country_code, display_locale, currency_code, amount_minor, billing_interval, provider_code, provider_account_code, settlement_currency_code)
            VALUES
                ('10000000-0000-0000-0000-000000000001', 'plus', 'north-america', 'US', 'en-US', 'USD', 499, 'month', 'unconfigured', 'pending', 'USD'),
                ('10000000-0000-0000-0000-000000000002', 'pro', 'north-america', 'US', 'en-US', 'USD', 999, 'month', 'unconfigured', 'pending', 'USD');
            INSERT INTO billing_prices
                (id, product_code, market_code, country_code, display_locale, currency_code, amount_minor, billing_interval, provider_code, provider_account_code, settlement_currency_code)
            VALUES
                ('10000000-0000-0000-0000-000000000003', 'holiday_pass', 'north-america', 'US', 'en-US', 'USD', 100, 'one_time', 'unconfigured', 'pending', 'USD')
            ON CONFLICT (id) DO NOTHING;
            """;
        await using var checkBilling = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = 6)", connection, transaction);
        var billingApplied = (bool)(await checkBilling.ExecuteScalarAsync(cancellationToken))!;
        if (!billingApplied)
        {
            await using var billingMigration = new NpgsqlCommand(billingSql, connection, transaction);
            await billingMigration.ExecuteNonQueryAsync(cancellationToken);
            await using var recordBilling = new NpgsqlCommand("INSERT INTO schema_migrations (version) VALUES (6)", connection, transaction);
            await recordBilling.ExecuteNonQueryAsync(cancellationToken);
        }
        const string billingLimitsSql = """
            DELETE FROM plan_entitlements WHERE entitlement_key = 'content.max_packs';
            UPDATE plan_entitlements SET value = '10737418240'
              WHERE plan_code = 'plus' AND entitlement_key = 'media.storage_bytes';
            UPDATE plan_entitlements SET value = '21474836480'
              WHERE plan_code = 'pro' AND entitlement_key = 'media.storage_bytes';
            UPDATE entitlement_definitions
              SET description = 'Maximum shared media storage in bytes across all owned packs'
              WHERE entitlement_key = 'media.storage_bytes';
            UPDATE entitlement_definitions
              SET description = 'Download access tier (standard, high, original); file quality processing is not implemented yet'
              WHERE entitlement_key = 'media.download.quality';
            """;
        await using var checkBillingLimits = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = 7)", connection, transaction);
        var billingLimitsApplied = (bool)(await checkBillingLimits.ExecuteScalarAsync(cancellationToken))!;
        if (!billingLimitsApplied)
        {
            await using var billingLimitsMigration = new NpgsqlCommand(billingLimitsSql, connection, transaction);
            await billingLimitsMigration.ExecuteNonQueryAsync(cancellationToken);
            await using var recordBillingLimits = new NpgsqlCommand("INSERT INTO schema_migrations (version) VALUES (7)", connection, transaction);
            await recordBillingLimits.ExecuteNonQueryAsync(cancellationToken);
        }
        const string dubbingSql = """
            CREATE TABLE dubbing_takes (
                id uuid PRIMARY KEY,
                room_id text NOT NULL REFERENCES rooms(id) ON DELETE CASCADE,
                member_id text NOT NULL,
                scene_index integer NOT NULL CHECK (scene_index >= 0),
                line_id varchar(120) NOT NULL,
                storage_key text NOT NULL UNIQUE,
                original_file_name varchar(180) NOT NULL,
                content_type varchar(120) NOT NULL,
                size_bytes bigint NOT NULL CHECK (size_bytes > 0),
                sha256 char(64) NOT NULL,
                duration_ms integer NOT NULL CHECK (duration_ms BETWEEN 100 AND 120000),
                created_at timestamptz NOT NULL
            );
            CREATE INDEX ix_dubbing_takes_room_member
                ON dubbing_takes (room_id, member_id, created_at DESC);
            CREATE INDEX ix_dubbing_takes_room_scene_line
                ON dubbing_takes (room_id, scene_index, line_id, created_at DESC);
            CREATE TABLE dubbing_renders (
                id uuid PRIMARY KEY,
                room_id text NOT NULL REFERENCES rooms(id) ON DELETE CASCADE,
                scene_index integer NOT NULL CHECK (scene_index >= 0),
                storage_key text NOT NULL UNIQUE,
                file_name varchar(180) NOT NULL,
                size_bytes bigint NOT NULL CHECK (size_bytes > 0),
                created_at timestamptz NOT NULL,
                UNIQUE (room_id, scene_index)
            );
            """;
        await using var checkDubbing = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = 8)", connection, transaction);
        var dubbingApplied = (bool)(await checkDubbing.ExecuteScalarAsync(cancellationToken))!;
        if (!dubbingApplied)
        {
            await using var dubbingMigration = new NpgsqlCommand(dubbingSql, connection, transaction);
            await dubbingMigration.ExecuteNonQueryAsync(cancellationToken);
            await using var recordDubbing = new NpgsqlCommand("INSERT INTO schema_migrations (version) VALUES (8)", connection, transaction);
            await recordDubbing.ExecuteNonQueryAsync(cancellationToken);
        }
        const string dubbingAsyncSql = """
            ALTER TABLE dubbing_takes ADD COLUMN submitted boolean NOT NULL DEFAULT true;
            ALTER TABLE dubbing_takes ALTER COLUMN submitted SET DEFAULT false;
            CREATE TABLE dubbing_render_jobs (
                id uuid PRIMARY KEY, room_id text NOT NULL REFERENCES rooms(id) ON DELETE CASCADE,
                room_code varchar(6) NOT NULL, scene_index integer NOT NULL CHECK (scene_index >= 0),
                status varchar(16) NOT NULL CHECK (status IN ('queued', 'processing', 'completed', 'failed')),
                error_code varchar(120) NULL, created_at timestamptz NOT NULL DEFAULT now(),
                updated_at timestamptz NOT NULL DEFAULT now(), completed_at timestamptz NULL
            );
            CREATE INDEX ix_dubbing_render_jobs_queue ON dubbing_render_jobs (status, created_at) WHERE status = 'queued';
            CREATE UNIQUE INDEX ux_dubbing_render_jobs_active ON dubbing_render_jobs (room_id, scene_index)
                WHERE status IN ('queued', 'processing');
            """;
        await using var checkDubbingAsync = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = 9)", connection, transaction);
        var dubbingAsyncApplied = (bool)(await checkDubbingAsync.ExecuteScalarAsync(cancellationToken))!;
        if (!dubbingAsyncApplied)
        {
            await using var dubbingAsyncMigration = new NpgsqlCommand(dubbingAsyncSql, connection, transaction);
            await dubbingAsyncMigration.ExecuteNonQueryAsync(cancellationToken);
            await using var recordDubbingAsync = new NpgsqlCommand("INSERT INTO schema_migrations (version) VALUES (9)", connection, transaction);
            await recordDubbingAsync.ExecuteNonQueryAsync(cancellationToken);
        }
        const string roomConcurrencySql = """
            ALTER TABLE rooms ADD COLUMN version bigint NOT NULL DEFAULT 0;
            """;
        await using var checkRoomConcurrency = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = 10)", connection, transaction);
        var roomConcurrencyApplied = (bool)(await checkRoomConcurrency.ExecuteScalarAsync(cancellationToken))!;
        if (!roomConcurrencyApplied)
        {
            await using var roomConcurrencyMigration = new NpgsqlCommand(roomConcurrencySql, connection, transaction);
            await roomConcurrencyMigration.ExecuteNonQueryAsync(cancellationToken);
            await using var recordRoomConcurrency = new NpgsqlCommand("INSERT INTO schema_migrations (version) VALUES (10)", connection, transaction);
            await recordRoomConcurrency.ExecuteNonQueryAsync(cancellationToken);
        }
        const string productionHardeningSql = """
            ALTER TABLE dubbing_render_jobs
                ADD COLUMN IF NOT EXISTS processing_started_at timestamptz NULL,
                ADD COLUMN IF NOT EXISTS lease_expires_at timestamptz NULL,
                ADD COLUMN IF NOT EXISTS lease_token uuid NULL,
                ADD COLUMN IF NOT EXISTS attempts integer NOT NULL DEFAULT 0,
                ADD COLUMN IF NOT EXISTS max_attempts integer NOT NULL DEFAULT 3;
            CREATE INDEX IF NOT EXISTS ix_dubbing_render_jobs_expired
                ON dubbing_render_jobs (lease_expires_at)
                WHERE status = 'processing';
            -- Recover processing jobs created before lease metadata existed.
            UPDATE dubbing_render_jobs
            SET processing_started_at = COALESCE(processing_started_at, updated_at),
                lease_expires_at = COALESCE(lease_expires_at, updated_at - interval '1 second')
            WHERE status = 'processing';
            CREATE TABLE IF NOT EXISTS dubbing_recording_attempts (
                id uuid PRIMARY KEY,
                room_id text NOT NULL REFERENCES rooms(id) ON DELETE CASCADE,
                member_id text NOT NULL,
                size_bytes bigint NOT NULL CHECK (size_bytes > 0),
                created_at timestamptz NOT NULL DEFAULT now()
            );
            CREATE INDEX IF NOT EXISTS ix_dubbing_recording_attempts_room_member
                ON dubbing_recording_attempts (room_id, member_id, created_at DESC);
            """;
        await using var checkProductionHardening = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = 11)", connection, transaction);
        var productionHardeningApplied = (bool)(await checkProductionHardening.ExecuteScalarAsync(cancellationToken))!;
        if (!productionHardeningApplied)
        {
            await using var productionHardeningMigration = new NpgsqlCommand(productionHardeningSql, connection, transaction);
            await productionHardeningMigration.ExecuteNonQueryAsync(cancellationToken);
            await using var recordProductionHardening = new NpgsqlCommand("INSERT INTO schema_migrations (version) VALUES (11)", connection, transaction);
            await recordProductionHardening.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }
}
