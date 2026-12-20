namespace OkParty.Api.Media;

public interface IMediaStorage
{
    Task SaveAsync(string storageKey, Stream content, CancellationToken ct);
    Task<Stream?> OpenReadAsync(string storageKey, CancellationToken ct);
    Task DeleteAsync(string storageKey, CancellationToken ct);
}

/// <summary>Local development storage. Production can replace this provider with S3-compatible object storage.</summary>
public sealed class LocalMediaStorage(IConfiguration configuration, IWebHostEnvironment environment) : IMediaStorage
{
    private readonly string _root = Path.GetFullPath(
        string.IsNullOrWhiteSpace(configuration["Media:LocalRoot"])
            ? Path.Combine(environment.ContentRootPath, "data", "media")
            : Path.IsPathRooted(configuration["Media:LocalRoot"]!)
                ? configuration["Media:LocalRoot"]!
                : Path.Combine(environment.ContentRootPath, configuration["Media:LocalRoot"]!));

    public async Task SaveAsync(string storageKey, Stream content, CancellationToken ct)
    {
        var path = Resolve(storageKey);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous);
        await content.CopyToAsync(output, ct);
    }

    public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = Resolve(storageKey);
        if (!File.Exists(path)) return Task.FromResult<Stream?>(null);
        Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Task.FromResult<Stream?>(stream);
    }

    public Task DeleteAsync(string storageKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = Resolve(storageKey);
        if (File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    private string Resolve(string storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey) || storageKey.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(storageKey))
            throw new InvalidOperationException("media.storage_key_invalid");
        var path = Path.GetFullPath(Path.Combine(_root, storageKey.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("media.storage_path_invalid");
        return path;
    }
}
