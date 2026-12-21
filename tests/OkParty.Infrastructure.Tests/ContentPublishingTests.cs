using System.Text.Json;
using Npgsql;
using OkParty.Api.Content;
using OkParty.Api.Infrastructure;
using OkParty.Contracts.Content;
using Xunit;

namespace OkParty.Infrastructure.Tests;

public sealed class ContentPublishingTests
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

    private static async Task CreateUserAsync(NpgsqlDataSource dataSource, Guid id)
    {
        await using var command = dataSource.CreateCommand(
            "INSERT INTO users (id, email, display_name) VALUES (@id, @email, @name)");
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("email", $"{id}@example.test");
        command.Parameters.AddWithValue("name", "Content user");
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Public_pack_is_discoverable_reportable_and_playable_without_an_account()
    {
        await using var dataSource = await CreateDatabaseAsync();
        var ownerId = Guid.NewGuid();
        var reporterId = Guid.NewGuid();
        await CreateUserAsync(dataSource, ownerId);
        await CreateUserAsync(dataSource, reporterId);

        var types = new ContentTypeRegistry([new AliasWordsContentType()]);
        var content = new ContentService(dataSource, types, new OkParty.Api.Billing.EntitlementService(dataSource));
        var publishing = new ContentPublishingService(dataSource, types);
        using var payload = JsonDocument.Parse("""{"words":[{"text":"Шрек"},{"text":"Космос"}]}""");
        var created = await content.CreateAsync(ownerId,
            new CreateContentRequest("alias.words", "Публичный Alias", "Открытый набор", payload.RootElement),
            CancellationToken.None);

        var published = await publishing.PublishAsync(ownerId, created.Id, "public", CancellationToken.None);
        Assert.NotNull(published);
        Assert.Equal("published", published.Status);
        Assert.Equal("public", published.Visibility);

        var discovered = await publishing.DiscoverAsync("alias.words", "публичный", 20, 0, CancellationToken.None);
        Assert.Contains(discovered, item => item.Id == created.Id);

        var publicDocument = await publishing.GetPublicAsync(created.Id, CancellationToken.None);
        Assert.NotNull(publicDocument);
        Assert.Equal(2, publicDocument.Payload.GetProperty("words").GetArrayLength());

        var playable = await publishing.GetPlayableSnapshotsAsync(null, [created.Id], CancellationToken.None);
        var snapshot = Assert.Single(playable);
        Assert.Equal(created.Id, snapshot.ContentId);
        Assert.Equal(1, snapshot.Version);

        Assert.True(await publishing.ReportAsync(reporterId, created.Id, "spam", "Проверить набор", CancellationToken.None));
        Assert.False(await publishing.ReportAsync(reporterId, created.Id, "spam", null, CancellationToken.None));

        var unpublished = await publishing.UnpublishAsync(ownerId, created.Id, CancellationToken.None);
        Assert.NotNull(unpublished);
        Assert.Equal("draft", unpublished.Status);
        Assert.Null(await publishing.GetPublicAsync(created.Id, CancellationToken.None));
        Assert.DoesNotContain(await publishing.DiscoverAsync(null, null, 50, 0, CancellationToken.None),
            item => item.Id == created.Id);
    }

    [Fact]
    public async Task Unlisted_pack_is_not_discoverable_but_can_be_opened_by_id_and_used_in_a_room()
    {
        await using var dataSource = await CreateDatabaseAsync();
        var ownerId = Guid.NewGuid();
        await CreateUserAsync(dataSource, ownerId);
        var types = new ContentTypeRegistry([new AliasWordsContentType()]);
        var content = new ContentService(dataSource, types, new OkParty.Api.Billing.EntitlementService(dataSource));
        var publishing = new ContentPublishingService(dataSource, types);
        using var payload = JsonDocument.Parse("""{"words":[{"text":"Тайный набор"}]}""");
        var created = await content.CreateAsync(ownerId,
            new CreateContentRequest("alias.words", "Unlisted Alias", null, payload.RootElement),
            CancellationToken.None);

        await publishing.PublishAsync(ownerId, created.Id, "unlisted", CancellationToken.None);

        Assert.DoesNotContain(await publishing.DiscoverAsync(null, null, 50, 0, CancellationToken.None),
            item => item.Id == created.Id);
        Assert.NotNull(await publishing.GetPublicAsync(created.Id, CancellationToken.None));
        var playable = await publishing.GetPlayableSnapshotsAsync(null, [created.Id], CancellationToken.None);
        Assert.Single(playable);
    }
}
