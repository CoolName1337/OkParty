using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace OkParty.Api.Identity;

public sealed record GuestIdentity(string Id);

/// <summary>
/// Device-bound guest identity. The browser receives only a random opaque token;
/// PostgreSQL stores its SHA-256 hash, never the bearer token itself.
/// </summary>
public sealed class GuestIdentityService(NpgsqlDataSource dataSource, IHostEnvironment environment)
{
    public const string CookieName = "__Host-okparty_guest";
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);

    public async Task<GuestIdentity> GetOrCreateAsync(HttpContext http, CancellationToken ct)
    {
        var token = ReadToken(http);
        if (!string.IsNullOrWhiteSpace(token))
        {
            var existing = await FindAsync(token, ct);
            if (existing is not null) return existing;
        }

        return await CreateAsync(http, ct);
    }

    /// <summary>
    /// Revokes only the current browser session when it still points to the
    /// expected stale identity, then issues a new device-bound guest identity.
    /// The old identity and all of its data remain intact.
    /// </summary>
    public async Task<GuestIdentity> RotateAsync(HttpContext http, string expectedIdentityId, CancellationToken ct)
    {
        var token = ReadToken(http);
        if (!string.IsNullOrWhiteSpace(token) && token.Length is >= 40 and <= 128)
        {
            await using var revoke = dataSource.CreateCommand("""
                UPDATE guest_sessions
                SET revoked_at = now()
                WHERE token_hash = @hash
                  AND identity_id = @identity_id
                  AND revoked_at IS NULL
                """);
            revoke.Parameters.AddWithValue("hash", HashToken(token));
            revoke.Parameters.AddWithValue("identity_id", expectedIdentityId);
            await revoke.ExecuteNonQueryAsync(ct);
        }

        return await CreateAsync(http, ct);
    }

    public async Task<GuestIdentity?> ResolveAsync(HttpContext http, CancellationToken ct)
    {
        var token = ReadToken(http);
        if (string.IsNullOrWhiteSpace(token)) return null;
        return await FindAsync(token, ct);
    }

    private async Task<GuestIdentity> CreateAsync(HttpContext http, CancellationToken ct)
    {
        var identityId = Guid.NewGuid().ToString("N");
        var newToken = CreateToken();
        var tokenHash = HashToken(newToken);
        var expiresAt = DateTimeOffset.UtcNow.Add(SessionLifetime);

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var identity = new NpgsqlCommand(
            "INSERT INTO guest_identities (id, created_at) VALUES (@id, now())", connection, transaction))
        {
            identity.Parameters.AddWithValue("id", identityId);
            await identity.ExecuteNonQueryAsync(ct);
        }

        await using (var session = new NpgsqlCommand("""
            INSERT INTO guest_sessions (token_hash, identity_id, created_at, expires_at)
            VALUES (@hash, @identity_id, now(), @expires_at)
            """, connection, transaction))
        {
            session.Parameters.AddWithValue("hash", tokenHash);
            session.Parameters.AddWithValue("identity_id", identityId);
            session.Parameters.AddWithValue("expires_at", expiresAt);
            await session.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
        SetCookie(http, newToken, expiresAt);
        return new GuestIdentity(identityId);
    }

    private async Task<GuestIdentity?> FindAsync(string token, CancellationToken ct)
    {
        if (token.Length is < 40 or > 128) return null;
        var hash = HashToken(token);
        await using var command = dataSource.CreateCommand("""
            SELECT identity_id
            FROM guest_sessions
            WHERE token_hash = @hash AND revoked_at IS NULL AND expires_at > now()
            """);
        command.Parameters.AddWithValue("hash", hash);
        var id = await command.ExecuteScalarAsync(ct) as string;
        return id is null ? null : new GuestIdentity(id);
    }

    private string? ReadToken(HttpContext http) =>
        http.Request.Cookies[environment.IsDevelopment() ? "okparty_guest_dev" : CookieName];

    private void SetCookie(HttpContext http, string token, DateTimeOffset expiresAt)
    {
        var secure = !environment.IsDevelopment();
        var name = secure ? CookieName : "okparty_guest_dev";
        http.Response.Cookies.Append(name, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = secure,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = expiresAt,
            IsEssential = true
        });
    }

    private static string CreateToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
