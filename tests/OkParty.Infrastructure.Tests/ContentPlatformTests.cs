using System.Text.Json;
using Npgsql;
using OkParty.Api.Content;
using OkParty.Api.Infrastructure;
using OkParty.Contracts.Content;
using Xunit;

namespace OkParty.Infrastructure.Tests;

public sealed class ContentPlatformTests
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

    [Fact]
    public async Task Owner_can_create_and_append_immutable_private_draft_versions()
    {
        await using var dataSource = await CreateDatabaseAsync();
        var ownerId = Guid.NewGuid();
        await using (var user = dataSource.CreateCommand(
            "INSERT INTO users (id, email, display_name) VALUES (@id, @email, @name)"))
        {
            user.Parameters.AddWithValue("id", ownerId);
            user.Parameters.AddWithValue("email", $"{ownerId}@example.test");
            user.Parameters.AddWithValue("name", "Pack author");
            await user.ExecuteNonQueryAsync();
        }

        var service = new ContentService(dataSource, new ContentTypeRegistry([new AliasWordsContentType()]), new OkParty.Api.Billing.EntitlementService(dataSource));
        using var firstPayload = JsonDocument.Parse("""
            {"words":[{"text":"Банан","difficulty":"easy","category":"Еда"},{"text":"Шрек"}]}
            """);
        var created = await service.CreateAsync(ownerId,
            new CreateContentRequest("alias.words", "Мой пак", "Личные слова", firstPayload.RootElement),
            CancellationToken.None);

        Assert.Equal("Private", created.Visibility);
        Assert.Equal("Draft", created.Status);
        Assert.Equal(1, created.CurrentVersion);

        using var secondPayload = JsonDocument.Parse("""
            {"words":[{"text":"Банан"},{"text":"Шрек"},{"text":"Космос"}]}
            """);
        var updated = await service.UpdateAsync(ownerId, created.Id,
            new UpdateContentRequest("Мой пак 2", "Обновлённый", secondPayload.RootElement, 1),
            CancellationToken.None);

        Assert.NotNull(updated);
        Assert.Equal(2, updated.CurrentVersion);
        var document = await service.GetOwnedAsync(ownerId, created.Id, CancellationToken.None);
        Assert.NotNull(document);
        Assert.Equal(2, document.Item.CurrentVersion);
        Assert.Equal(3, document.Payload.GetProperty("words").GetArrayLength());

        var pinned = await service.GetOwnedPackSnapshotsAsync(ownerId, [created.Id], CancellationToken.None);
        var pinnedPack = Assert.Single(pinned);
        Assert.Equal("alias.words", pinnedPack.ContentTypeId);
        Assert.Equal(1, pinnedPack.SchemaVersion);
        Assert.Equal(3, pinnedPack.Payload.GetProperty("words").GetArrayLength());

        var anotherUser = await service.GetOwnedAsync(Guid.NewGuid(), created.Id, CancellationToken.None);
        Assert.Null(anotherUser);
    }

    [Fact]
    public async Task Free_plan_cannot_create_more_than_three_content_packs()
    {
        await using var dataSource = await CreateDatabaseAsync();
        var ownerId = Guid.NewGuid();
        await using (var user = dataSource.CreateCommand(
            "INSERT INTO users (id, email, display_name) VALUES (@id, @email, @name)"))
        {
            user.Parameters.AddWithValue("id", ownerId);
            user.Parameters.AddWithValue("email", $"{ownerId}@example.test");
            user.Parameters.AddWithValue("name", "Pack author");
            await user.ExecuteNonQueryAsync();
        }

        var service = new ContentService(dataSource, new ContentTypeRegistry([new AliasWordsContentType()]),
            new OkParty.Api.Billing.EntitlementService(dataSource));
        using var payload = JsonDocument.Parse("""{"words":[{"text":"Космос"}]}""");
        for (var index = 1; index <= 3; index++)
        {
            await service.CreateAsync(ownerId,
                new CreateContentRequest("alias.words", $"Пак {index}", null, payload.RootElement),
                CancellationToken.None);
        }

        var error = await Assert.ThrowsAsync<ContentValidationException>(() =>
            service.CreateAsync(ownerId,
                new CreateContentRequest("alias.words", "Четвёртый пак", null, payload.RootElement),
                CancellationToken.None));
        Assert.Equal("billing.content.pack_limit_reached", error.ErrorCode);
    }

    [Fact]
    public async Task Alias_content_rejects_duplicate_words_and_stale_version_updates()
    {
        await using var dataSource = await CreateDatabaseAsync();
        var ownerId = Guid.NewGuid();
        await using (var user = dataSource.CreateCommand(
            "INSERT INTO users (id, email, display_name) VALUES (@id, @email, @name)"))
        {
            user.Parameters.AddWithValue("id", ownerId);
            user.Parameters.AddWithValue("email", $"{ownerId}@example.test");
            user.Parameters.AddWithValue("name", "Pack author");
            await user.ExecuteNonQueryAsync();
        }

        var service = new ContentService(dataSource, new ContentTypeRegistry([new AliasWordsContentType()]), new OkParty.Api.Billing.EntitlementService(dataSource));
        using var duplicatePayload = JsonDocument.Parse("""
            {"words":[{"text":"Банан"},{"text":" банан "}]}
            """);
        var error = await Assert.ThrowsAsync<ContentValidationException>(() =>
            service.CreateAsync(ownerId, new CreateContentRequest("alias.words", "Дубликаты", null,
                duplicatePayload.RootElement), CancellationToken.None));
        Assert.Equal("content.alias.duplicate_word", error.ErrorCode);

        using var validPayload = JsonDocument.Parse("""{"words":[{"text":"Космос"}]}""");
        var created = await service.CreateAsync(ownerId,
            new CreateContentRequest("alias.words", "Пак", null, validPayload.RootElement), CancellationToken.None);
        await Assert.ThrowsAsync<ContentConflictException>(() =>
            service.UpdateAsync(ownerId, created.Id,
                new UpdateContentRequest("Пак", null, validPayload.RootElement, 0), CancellationToken.None));
    }
}
