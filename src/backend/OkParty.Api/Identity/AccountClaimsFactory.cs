using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace OkParty.Api.Identity;

/// <summary>
/// Claim names carried only by the short-lived Google external-authentication ticket.
/// </summary>
public static class ExternalGoogleClaims
{
    public const string Subject = "okparty_google_subject";
    public const string Email = "okparty_google_email";
    public const string DisplayName = "okparty_google_display_name";
    public const string EmailVerified = "okparty_google_email_verified";
}

/// <summary>
/// Creates the application's own authenticated principal. External provider claims
/// are deliberately not reused as the application's session identity.
/// </summary>
public static class AccountClaimsFactory
{
    public static ClaimsPrincipal Create(AccountProfile account)
    {
        var identity = new ClaimsIdentity(
            new[]
            {
                new Claim("okparty_user_id", account.UserId.ToString("D")),
                new Claim(ClaimTypes.NameIdentifier, account.UserId.ToString("D")),
                new Claim(ClaimTypes.Name, account.DisplayName),
                new Claim(ClaimTypes.Email, account.Email)
            },
            CookieAuthenticationDefaults.AuthenticationScheme,
            ClaimTypes.Name,
            ClaimTypes.Role);

        return new ClaimsPrincipal(identity);
    }
}
