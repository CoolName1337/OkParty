using OkParty.Api.Billing;
using Npgsql;
using Xunit;

namespace OkParty.Infrastructure.Tests;

public sealed class BillingEntitlementTests
{
    private static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
        ?? "Host=localhost;Port=5432;Database=okparty;Username=okparty;Password=okparty";

    private static async Task<(NpgsqlDataSource DataSource, Guid UserId)> CreateUserAsync()
    {
        var dataSource = NpgsqlDataSource.Create(ConnectionString);
        await OkParty.Api.Infrastructure.PostgresDatabase.InitializeAsync(dataSource);
        var userId = Guid.NewGuid();
        await using var command = dataSource.CreateCommand("""
            INSERT INTO users (id, email, display_name, created_at)
            VALUES (@id, @email, 'Billing Test', now())
            """);
        command.Parameters.AddWithValue("id", userId);
        command.Parameters.AddWithValue("email", $"billing-{userId:N}@example.test");
        await command.ExecuteNonQueryAsync();
        return (dataSource, userId);
    }

    private static async Task DeleteUserAsync(NpgsqlDataSource dataSource, Guid userId)
    {
        await using var command = dataSource.CreateCommand("DELETE FROM users WHERE id = @id");
        command.Parameters.AddWithValue("id", userId);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task New_account_resolves_to_free_entitlements()
    {
        var (dataSource, userId) = await CreateUserAsync();
        await using (dataSource)
        {
            try
            {
                var snapshot = await new EntitlementService(dataSource)
                    .ResolveAsync(userId, CancellationToken.None);

                Assert.Equal(6, snapshot.Entitlements["room.max_players"].GetInt32());
                Assert.Equal(125829120, snapshot.Entitlements["media.storage_bytes"].GetInt64());
                Assert.False(snapshot.Entitlements.ContainsKey("content.max_packs"));
                Assert.False(snapshot.Entitlements["ads.removal"].GetBoolean());
                Assert.Equal("standard", snapshot.Entitlements["media.download.quality"].GetString());
            }
            finally { await DeleteUserAsync(dataSource, userId); }
        }
    }

    [Fact]
    public async Task Temporary_pro_grants_upgrade_free_baseline_without_changing_plan()
    {
        var (dataSource, userId) = await CreateUserAsync();
        await using (dataSource)
        {
            try
            {
                await using var grant = dataSource.CreateCommand("""
                    INSERT INTO entitlement_grants
                        (id, user_id, entitlement_key, value, source_type, starts_at, expires_at)
                    VALUES
                        (@room_id, @user_id, 'room.max_players', '99', 'purchase', now() - interval '1 minute', now() + interval '23 hours'),
                        (@quality_id, @user_id, 'media.download.quality', '"original"', 'purchase', now() - interval '1 minute', now() + interval '23 hours'),
                        (@ads_id, @user_id, 'ads.removal', 'true', 'purchase', now() - interval '1 minute', now() + interval '23 hours')
                    """);
                grant.Parameters.AddWithValue("room_id", Guid.NewGuid());
                grant.Parameters.AddWithValue("quality_id", Guid.NewGuid());
                grant.Parameters.AddWithValue("ads_id", Guid.NewGuid());
                grant.Parameters.AddWithValue("user_id", userId);
                await grant.ExecuteNonQueryAsync();

                var snapshot = await new EntitlementService(dataSource)
                    .ResolveAsync(userId, CancellationToken.None);

                Assert.Equal(99, snapshot.Entitlements["room.max_players"].GetInt32());
                Assert.Equal("original", snapshot.Entitlements["media.download.quality"].GetString());
                Assert.True(snapshot.Entitlements["ads.removal"].GetBoolean());
                Assert.False(snapshot.Entitlements.ContainsKey("content.max_packs"));
            }
            finally { await DeleteUserAsync(dataSource, userId); }
        }
    }
}
