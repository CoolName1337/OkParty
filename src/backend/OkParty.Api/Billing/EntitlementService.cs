using System.Text.Json;
using Npgsql;

namespace OkParty.Api.Billing;

public sealed record EntitlementSnapshot(
    Guid? UserId,
    IReadOnlyDictionary<string, JsonElement> Entitlements,
    DateTimeOffset ResolvedAt);

public sealed class EntitlementService(NpgsqlDataSource dataSource)
{
    private const string ResolveSql = """
        WITH active_subscription AS (
            SELECT s.plan_code
            FROM subscriptions s
            WHERE s.user_id = @user_id
              AND s.status IN ('active', 'trialing', 'grace_period')
              AND (s.current_period_end IS NULL OR s.current_period_end > now())
            ORDER BY
              CASE s.status WHEN 'active' THEN 0 WHEN 'trialing' THEN 1 ELSE 2 END,
              s.current_period_end DESC NULLS LAST
            LIMIT 1
        ),
        plan_values AS (
            SELECT pe.entitlement_key, pe.value
            FROM plan_entitlements pe
            JOIN active_subscription active ON active.plan_code = pe.plan_code
            UNION ALL
            SELECT pe.entitlement_key, pe.value
            FROM plan_entitlements pe
            WHERE pe.plan_code = 'free'
              AND NOT EXISTS (SELECT 1 FROM active_subscription)
        ),
        grant_values AS (
            SELECT eg.entitlement_key, eg.value
            FROM entitlement_grants eg
            WHERE eg.user_id = @user_id
              AND eg.starts_at <= now()
              AND (eg.expires_at IS NULL OR eg.expires_at > now())
              AND eg.revoked_at IS NULL
        )
        SELECT entitlement_key, value::text
        FROM (
            SELECT entitlement_key, value FROM plan_values
            UNION ALL
            SELECT entitlement_key, value FROM grant_values
        ) resolved
        ORDER BY entitlement_key;
        """;

    public Task<EntitlementSnapshot> ResolveAsync(Guid userId, CancellationToken ct) => ResolveCoreAsync(userId, ct);

    public async Task<EntitlementSnapshot> ResolveForIdentityAsync(string identityId, CancellationToken ct)
    {
        await using var lookup = dataSource.CreateCommand("SELECT user_id FROM guest_identities WHERE id = @identity_id");
        lookup.Parameters.AddWithValue("identity_id", identityId);
        var linkedUser = await lookup.ExecuteScalarAsync(ct);
        return await ResolveCoreAsync(linkedUser is Guid userId ? userId : null, ct);
    }

    private async Task<EntitlementSnapshot> ResolveCoreAsync(Guid? userId, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(ResolveSql);
        command.Parameters.AddWithValue("user_id", userId is Guid value ? value : DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);

        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        while (await reader.ReadAsync(ct))
        {
            var key = reader.GetString(0);
            using var document = JsonDocument.Parse(reader.GetString(1));
            var incoming = document.RootElement.Clone();
            values[key] = values.TryGetValue(key, out var current)
                ? Merge(key, current, incoming)
                : incoming;
        }

        return new EntitlementSnapshot(userId, values, DateTimeOffset.UtcNow);
    }

    private static JsonElement Merge(string key, JsonElement current, JsonElement incoming)
    {
        if (current.ValueKind == JsonValueKind.True || current.ValueKind == JsonValueKind.False)
            return JsonDocument.Parse(current.GetBoolean() || incoming.GetBoolean() ? "true" : "false")
                .RootElement.Clone();

        if (current.ValueKind == JsonValueKind.Number && incoming.ValueKind == JsonValueKind.Number)
        {
            var maximum = Math.Max(current.GetDecimal(), incoming.GetDecimal());
            return JsonDocument.Parse(maximum.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .RootElement.Clone();
        }

        if (current.ValueKind == JsonValueKind.String && incoming.ValueKind == JsonValueKind.String
            && key == "media.download.quality")
        {
            static int Rank(string? value) => value switch
            {
                "standard" => 0,
                "high" => 1,
                "original" => 2,
                _ => -1
            };
            var selected = Rank(incoming.GetString()) > Rank(current.GetString()) ? incoming : current;
            return selected.Clone();
        }

        // For unknown or non-monotonic entitlement types, keep the existing value.
        // New merge semantics must be explicitly defined before adding such types.
        return current.Clone();
    }
}
