using System.Security.Claims;
using Npgsql;

namespace OkParty.Api.Identity;

public sealed record AccountProfile(Guid UserId, string Email, string DisplayName, bool GuestIdentityLinked);

public sealed class AccountService(NpgsqlDataSource dataSource)
{
    public async Task<AccountProfile> SignInWithGoogleAsync(string providerSubject, string email, string displayName, string? guestIdentityId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(providerSubject) || string.IsNullOrWhiteSpace(email))
            throw new ArgumentException("identity.google_profile_incomplete");

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        Guid userId;
        await using (var find = new NpgsqlCommand("SELECT user_id FROM external_logins WHERE provider = 'google' AND provider_subject = @subject", connection, transaction))
        {
            find.Parameters.AddWithValue("subject", providerSubject);
            var existing = await find.ExecuteScalarAsync(ct);
            if (existing is Guid existingId)
            {
                userId = existingId;
                await using var update = new NpgsqlCommand("UPDATE users SET email = @email, display_name = @display_name WHERE id = @user_id", connection, transaction);
                update.Parameters.AddWithValue("email", email);
                update.Parameters.AddWithValue("display_name", displayName);
                update.Parameters.AddWithValue("user_id", userId);
                await update.ExecuteNonQueryAsync(ct);
            }
            else
            {
                userId = Guid.NewGuid();
                await using (var createUser = new NpgsqlCommand("INSERT INTO users (id, email, display_name, created_at) VALUES (@id, @email, @display_name, now())", connection, transaction))
                {
                    createUser.Parameters.AddWithValue("id", userId);
                    createUser.Parameters.AddWithValue("email", email);
                    createUser.Parameters.AddWithValue("display_name", displayName);
                    await createUser.ExecuteNonQueryAsync(ct);
                }
                await using var createLogin = new NpgsqlCommand("INSERT INTO external_logins (provider, provider_subject, user_id, created_at) VALUES ('google', @subject, @user_id, now())", connection, transaction);
                createLogin.Parameters.AddWithValue("subject", providerSubject);
                createLogin.Parameters.AddWithValue("user_id", userId);
                await createLogin.ExecuteNonQueryAsync(ct);
            }
        }

        // A stale device cookie must never prevent account authentication. Link only
        // unclaimed identities (or an identity already linked to this same account).
        // If another account owns it, leave that association untouched and let the
        // callback rotate this browser to a fresh guest identity after commit.
        var guestIdentityLinked = string.IsNullOrWhiteSpace(guestIdentityId);
        if (!string.IsNullOrWhiteSpace(guestIdentityId))
        {
            await using var link = new NpgsqlCommand(
                "UPDATE guest_identities SET user_id = @user_id WHERE id = @guest_id AND (user_id IS NULL OR user_id = @user_id)",
                connection, transaction);
            link.Parameters.AddWithValue("user_id", userId);
            link.Parameters.AddWithValue("guest_id", guestIdentityId);
            guestIdentityLinked = await link.ExecuteNonQueryAsync(ct) == 1;
        }

        await transaction.CommitAsync(ct);
        return new AccountProfile(userId, email, displayName, guestIdentityLinked);
    }

    public static Guid? GetUserId(ClaimsPrincipal principal)
    {
        var value = principal.FindFirst("okparty_user_id")?.Value;
        return Guid.TryParse(value, out var userId) ? userId : null;
    }
}
