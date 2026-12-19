using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace OkParty.Api.Identity;

public sealed record GuestIdentity(string Id);

/// <summary>
/// Device-bound guest identity. The browser receives only a random opaque token;
/// PostgreSQL stores its SHA-256 hash, never the bearer token itself.
/// </summary>
public sealed class GuestIdentityService(NpgsqlDataSource dataSource, IConfiguration configuration)
{
    public const string CookieName = "__Host-okparty_guest";
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);

    public async Task<GuestIdentity> GetOrCreateAsync(HttpContext http, CancellationToken ct)
    {
        var token = http.Request.Cookies[CookieName];
        if (!string.IsNullOrWhiteSpace(token))
        {
            var existing = await FindAsync(token, ct);
            if (existing is not null)
            {
                RefreshCookie(http, token);
                return existing;
            }
        }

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

    public async Task<GuestIdentity?> ResolveAsync(HttpContext http, CancellationToken ct)
    {
        var token = http.Request.Cookies[CookieName];
        if (string.IsNullOrWhiteSpace(token)) return null;

        var identity = await FindAsync(token, ct);
        if (identity is not null) RefreshCookie(http, token);
        return identity;
    }

    private async Task<GuestIdentity?> FindAsync(string token, CancellationToken ct)
    {
        // Reject malformed/oversized cookie values before touching the database.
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

    private void RefreshCookie(HttpContext http, string token) =>
        SetCookie(http, token, DateTimeOffset.UtcNow.Add(SessionLifetime));

    private static void SetCookie(HttpContext http, string token, DateTimeOffset expiresAt)
    {
        // __Host- cookies require Secure, Path=/ and no Domain attribute.
        // On local HTTP development use a non-prefixed cookie; production always uses Secure.
        var secure = http.Request.IsHttps;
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
