using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OkParty.Api.Media;

/// <summary>Short-lived, viewer- and room-scoped access grants for private media in live sessions.</summary>
public sealed class MediaAccessTokenService(IConfiguration configuration, IWebHostEnvironment environment)
{
    private readonly byte[] _key = LoadKey(configuration, environment);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string Create(Guid assetId, string roomId, string memberId, DateTimeOffset? expiresAt = null)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Grant(assetId, roomId, memberId,
            (expiresAt ?? DateTimeOffset.UtcNow.AddMinutes(15)).ToUnixTimeSeconds()), JsonOptions);
        var body = Base64Url(payload);
        var signature = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(body));
        return body + "." + Base64Url(signature);
    }

    public bool TryValidate(string token, Guid assetId, out string roomId, out string memberId)
    {
        roomId = "";
        memberId = "";
        var parts = token.Split('.', 2);
        if (parts.Length != 2) return false;
        byte[] supplied;
        byte[] payload;
        try { supplied = FromBase64Url(parts[1]); payload = FromBase64Url(parts[0]); }
        catch (FormatException) { return false; }
        var expected = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(parts[0]));
        if (!CryptographicOperations.FixedTimeEquals(expected, supplied)) return false;
        Grant? grant;
        try { grant = JsonSerializer.Deserialize<Grant>(payload, JsonOptions); }
        catch (JsonException) { return false; }
        if (grant is null || grant.AssetId != assetId || grant.ExpiresAt < DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            || string.IsNullOrWhiteSpace(grant.RoomId) || string.IsNullOrWhiteSpace(grant.MemberId)) return false;
        roomId = grant.RoomId;
        memberId = grant.MemberId;
        return true;
    }

    private static byte[] LoadKey(IConfiguration configuration, IWebHostEnvironment environment)
    {
        var configured = configuration["Media:AccessTokenKey"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var bytes = Encoding.UTF8.GetBytes(configured);
            if (bytes.Length < 32) throw new InvalidOperationException("Media:AccessTokenKey must contain at least 32 characters.");
            return SHA256.HashData(bytes);
        }
        if (environment.IsProduction())
            throw new InvalidOperationException("Media:AccessTokenKey must be configured in production.");
        return SHA256.HashData(Encoding.UTF8.GetBytes("okparty-local-development-media-token-key-change-before-production"));
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
    private static byte[] FromBase64Url(string value)
    {
        var normalized=value.Replace('-','+').Replace('_','/');
        normalized += new string('=',(4-normalized.Length%4)%4);
        return Convert.FromBase64String(normalized);
    }
    private sealed record Grant(Guid AssetId,string RoomId,string MemberId,long ExpiresAt);
}
