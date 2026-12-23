using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using OkParty.Api.Billing;
using OkParty.Api.Rooms;
using OkParty.Api.Content;

namespace OkParty.Api.Media;

public sealed record MediaAssetResponse(Guid Id,string FileName,string ContentType,long SizeBytes,string Sha256,DateTimeOffset CreatedAt);
public sealed record MediaFileResult(Stream Content,string ContentType,string FileName,long SizeBytes);

public sealed class MediaService(
    NpgsqlDataSource dataSource, IMediaStorage storage, MediaAccessTokenService tokens, IRoomRepository rooms,
    EntitlementService entitlements)
{
    public const long MaxFileBytes = 100L * 1024 * 1024;
    private static readonly HashSet<string> SupportedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg","image/png","image/gif","image/webp","image/avif","image/bmp","video/mp4","video/webm","video/quicktime",
        "audio/mpeg","audio/wav","audio/ogg","audio/mp4","audio/flac"
    };

    public async Task<MediaAssetResponse> UploadAsync(Guid ownerUserId,IFormFile file,CancellationToken ct)
    {
        var entitlementSnapshot = await entitlements.ResolveAsync(ownerUserId, ct);
        var uploadLimit = ReadLimit(entitlementSnapshot, "media.max_upload_bytes", 10L * 1024 * 1024);
        var storageLimit = ReadLimit(entitlementSnapshot, "media.storage_bytes", 120L * 1024 * 1024);
        if(file.Length<=0||file.Length>Math.Min(MaxFileBytes, uploadLimit))
            throw new MediaValidationException("billing.media.upload_limit_exceeded");
        var fileName=Path.GetFileName(file.FileName);
        if(string.IsNullOrWhiteSpace(fileName)||fileName.Length>180)fileName="upload";
        await using var input=file.OpenReadStream();
        var header=new byte[16];
        var read=await input.ReadAsync(header.AsMemory(0,header.Length),ct);
        var contentType=DetectContentType(header.AsSpan(0,read));
        if(contentType is null||!SupportedTypes.Contains(contentType))throw new MediaValidationException("media.file_type_unsupported");
        input.Position=0;
        var hash=Convert.ToHexString(await SHA256.HashDataAsync(input,ct)).ToLowerInvariant();
        input.Position=0;
        var id=Guid.NewGuid();
        var storageKey=$"assets/{id:N}";
        var now=DateTimeOffset.UtcNow;
        await using var connection=await dataSource.OpenConnectionAsync(ct);
        await using var transaction=await connection.BeginTransactionAsync(ct);
        var storageWriteStarted = false;
        try
        {
            await using (var ownerLock = new NpgsqlCommand(
                "SELECT pg_advisory_xact_lock(hashtextextended(@owner_id::text, 0))", connection, transaction))
            {
                ownerLock.Parameters.AddWithValue("owner_id", ownerUserId);
                await ownerLock.ExecuteScalarAsync(ct);
            }
            await using (var usage = new NpgsqlCommand(
                "SELECT COALESCE(SUM(size_bytes), 0) FROM media_assets WHERE owner_user_id = @owner_id",
                connection, transaction))
            {
                usage.Parameters.AddWithValue("owner_id", ownerUserId);
                var usedBytes = Convert.ToInt64(await usage.ExecuteScalarAsync(ct));
                if (usedBytes > storageLimit || file.Length > storageLimit - usedBytes)
                    throw new MediaValidationException("billing.media.storage_limit_reached");
            }

            storageWriteStarted = true;
            await storage.SaveAsync(storageKey,input,ct);
            await using var command=new NpgsqlCommand("""
                INSERT INTO media_assets(id,owner_user_id,storage_key,original_file_name,content_type,size_bytes,sha256,created_at)
                VALUES(@id,@owner,@key,@name,@type,@size,@hash,@created)
                """, connection, transaction);
            command.Parameters.AddWithValue("id",id);
            command.Parameters.AddWithValue("owner",ownerUserId);
            command.Parameters.AddWithValue("key",storageKey);
            command.Parameters.AddWithValue("name",fileName);
            command.Parameters.AddWithValue("type",contentType);
            command.Parameters.AddWithValue("size",file.Length);
            command.Parameters.AddWithValue("hash",hash);
            command.Parameters.AddWithValue("created",now);
            await command.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch
        {
            if (storageWriteStarted)
                await storage.DeleteAsync(storageKey,CancellationToken.None);
            throw;
        }
        return new MediaAssetResponse(id,fileName,contentType,file.Length,hash,now);
    }

    public async Task<IReadOnlyList<MediaAssetResponse>> ListOwnedAsync(Guid ownerUserId,CancellationToken ct)
    {
        await using var command=dataSource.CreateCommand("""
            SELECT id,original_file_name,content_type,size_bytes,sha256,created_at
            FROM media_assets WHERE owner_user_id=@owner ORDER BY created_at DESC LIMIT 500
            """);
        command.Parameters.AddWithValue("owner",ownerUserId);
        await using var reader=await command.ExecuteReaderAsync(ct);
        var result=new List<MediaAssetResponse>();
        while(await reader.ReadAsync(ct))result.Add(Read(reader));
        return result;
    }

    public async Task<MediaAssetResponse?> GetOwnedAsync(Guid ownerUserId,Guid id,CancellationToken ct)
    {
        await using var command=dataSource.CreateCommand("""
            SELECT id,original_file_name,content_type,size_bytes,sha256,created_at
            FROM media_assets WHERE owner_user_id=@owner AND id=@id
            """);
        command.Parameters.AddWithValue("owner",ownerUserId);command.Parameters.AddWithValue("id",id);
        await using var reader=await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)?Read(reader):null;
    }

    public async Task<bool> DeleteOwnedAsync(Guid ownerUserId, Guid id, CancellationToken ct)
    {
        string? storageKey = null;
        await using (var connection = await dataSource.OpenConnectionAsync(ct))
        await using (var transaction = await connection.BeginTransactionAsync(ct))
        {
            await using (var find = new NpgsqlCommand("""
                SELECT storage_key FROM media_assets
                WHERE id = @id AND owner_user_id = @owner FOR UPDATE
                """, connection, transaction))
            {
                find.Parameters.AddWithValue("id", id);
                find.Parameters.AddWithValue("owner", ownerUserId);
                storageKey = await find.ExecuteScalarAsync(ct) as string;
            }
            if (storageKey is null) return false;

            await using (var references = new NpgsqlCommand("""
                SELECT
                    EXISTS (
                        SELECT 1 FROM content_items i
                        JOIN content_versions v ON v.content_id = i.id AND v.version = i.current_version
                        WHERE i.owner_user_id = @owner AND v.payload::text LIKE @needle
                    )
                    OR EXISTS (
                        SELECT 1 FROM rooms WHERE snapshot::text LIKE @needle
                    )
                """, connection, transaction))
            {
                references.Parameters.AddWithValue("owner", ownerUserId);
                references.Parameters.AddWithValue("needle", "%" + id.ToString() + "%");
                if ((bool)(await references.ExecuteScalarAsync(ct))!)
                    throw new MediaValidationException("media.asset_in_use");
            }

            await using (var delete = new NpgsqlCommand(
                "DELETE FROM media_assets WHERE id = @id AND owner_user_id = @owner", connection, transaction))
            {
                delete.Parameters.AddWithValue("id", id);
                delete.Parameters.AddWithValue("owner", ownerUserId);
                if (await delete.ExecuteNonQueryAsync(ct) != 1) return false;
            }
            await transaction.CommitAsync(ct);
        }

        // Metadata is removed only after all references are checked; the storage adapter
        // is idempotent, so a failed deletion can safely be retried by an operator.
        await storage.DeleteAsync(storageKey, ct);
        return true;
    }

    public string CreateSessionUrl(Guid assetId,string roomId,string memberId) =>
        $"/api/v1/media/{assetId}/file?token={Uri.EscapeDataString(tokens.Create(assetId,roomId,memberId))}";

    public async Task<MediaFileResult?> OpenAsync(Guid id,Guid? ownerUserId,string? token,CancellationToken ct)
    {
        string? storageKey=null;string? contentType=null;string? fileName=null;long size=0;
        await using(var command=dataSource.CreateCommand("""
            SELECT storage_key,original_file_name,content_type,size_bytes,owner_user_id
            FROM media_assets WHERE id=@id
            """))
        {
            command.Parameters.AddWithValue("id",id);
            await using var reader=await command.ExecuteReaderAsync(ct);
            if(!await reader.ReadAsync(ct))return null;
            var assetOwner=reader.GetGuid(4);
            var ownerAllowed=ownerUserId.HasValue&&ownerUserId.Value==assetOwner;
            var tokenAllowed=false;
            if(token is not null&&tokens.TryValidate(token,id,out var roomId,out var memberId))
                tokenAllowed=await IsRoomMemberAsync(roomId,memberId,ct);
            if(!ownerAllowed&&!tokenAllowed)return null;
            storageKey=reader.GetString(0);fileName=reader.GetString(1);contentType=reader.GetString(2);size=reader.GetInt64(3);
        }
        var stream=await storage.OpenReadAsync(storageKey,ct);
        return stream is null?null:new MediaFileResult(stream,contentType!,fileName!,size);
    }

    public async Task EnsureOwnedReferencesAsync(Guid ownerUserId,JsonElement payload,CancellationToken ct)
    {
        var ids=new HashSet<Guid>();
        CollectAssetIds(payload,ids);
        if(ids.Count==0)return;
        if(ids.Count>100)throw new MediaValidationException("media.too_many_references");
        foreach(var id in ids)
            if(await GetOwnedAsync(ownerUserId,id,ct) is null)
                throw new MediaValidationException("media.asset_not_owned");
    }

    private async Task<bool> IsRoomMemberAsync(string roomId,string memberId,CancellationToken ct)
    {
        var room=await rooms.GetByIdAsync(roomId,ct);
        return room is not null&&room.Status==OkParty.Domain.Rooms.RoomStatus.InGame&&room.Members.Any(x=>x.MemberId==memberId);
    }

    private static void CollectAssetIds(JsonElement element,HashSet<Guid> ids)
    {
        if(element.ValueKind==JsonValueKind.Object)
        {
            if(element.TryGetProperty("mediaAssetId",out var value))
            {
                if(value.ValueKind!=JsonValueKind.String||!Guid.TryParse(value.GetString(),out var id))
                    throw new MediaValidationException("media.asset_reference_invalid");
                ids.Add(id);
            }
            foreach(var property in element.EnumerateObject())CollectAssetIds(property.Value,ids);
        }
        else if(element.ValueKind==JsonValueKind.Array)foreach(var item in element.EnumerateArray())CollectAssetIds(item,ids);
    }

    private static string? DetectContentType(ReadOnlySpan<byte> b)
    {
        if(b.Length>=3&&b[0]==0xFF&&b[1]==0xD8&&b[2]==0xFF)return "image/jpeg";
        if(b.Length>=8&&b[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))return "image/png";
        if(b.Length>=6&&(Encoding.ASCII.GetString(b[..6])=="GIF87a"||Encoding.ASCII.GetString(b[..6])=="GIF89a"))return "image/gif";
        if(b.Length>=12&&Encoding.ASCII.GetString(b[..4])=="RIFF"&&Encoding.ASCII.GetString(b.Slice(8,4))=="WEBP")return "image/webp";
        if(b.Length>=12&&Encoding.ASCII.GetString(b.Slice(4,4))=="ftyp")
        {
            var brand=Encoding.ASCII.GetString(b.Slice(8,4));
            if(brand is "isom" or "iso2" or "mp41" or "mp42" or "avc1" or "M4V ")return "video/mp4";
            if(brand is "M4A " or "M4B ")return "audio/mp4";
            if(brand is "avif" or "avis")return "image/avif";
            if(brand is "qt  ")return "video/quicktime";
        }
        if(b.Length>=4&&b[0]==0x1A&&b[1]==0x45&&b[2]==0xDF&&b[3]==0xA3)return "video/webm";
        if(b.Length>=3&&Encoding.ASCII.GetString(b[..3])=="ID3")return "audio/mpeg";
        if(b.Length>=2&&b[0]==0xFF&&(b[1]&0xE0)==0xE0)return "audio/mpeg";
        if(b.Length>=12&&Encoding.ASCII.GetString(b[..4])=="RIFF"&&Encoding.ASCII.GetString(b.Slice(8,4))=="WAVE")return "audio/wav";
        if(b.Length>=4&&Encoding.ASCII.GetString(b[..4])=="OggS")return "audio/ogg";
        if(b.Length>=4&&Encoding.ASCII.GetString(b[..4])=="fLaC")return "audio/flac";
        if(b.Length>=2&&b[0]=='B'&&b[1]=='M')return "image/bmp";
        return null;
    }

    private static long ReadLimit(EntitlementSnapshot snapshot, string key, long fallback) =>
        snapshot.Entitlements.TryGetValue(key, out var value) && value.TryGetInt64(out var limit)
            ? Math.Max(0, limit)
            : fallback;

    private static MediaAssetResponse Read(NpgsqlDataReader reader)=>new(reader.GetGuid(0),reader.GetString(1),reader.GetString(2),reader.GetInt64(3),reader.GetString(4),reader.GetFieldValue<DateTimeOffset>(5));
}

public sealed class MediaValidationException(string errorCode):ContentValidationException(errorCode) { }
