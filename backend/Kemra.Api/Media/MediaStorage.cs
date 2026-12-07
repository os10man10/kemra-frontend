namespace Kemra.Api.Media;

/// <summary>Result of persisting binary media outside the database.</summary>
public sealed record StoredMediaObject(string StorageProvider, string StorageKey, long Bytes, string ChecksumSha256);

/// <summary>
/// Persistent binary storage provider. Database stores metadata only; bytes live outside SQL.
/// Implementations must never allow caller-controlled paths; keys are server-generated.
/// </summary>
public interface IMediaStorageProvider
{
    string Name { get; }
    Task<StoredMediaObject> SaveAsync(string safeKey, byte[] content, string contentType, CancellationToken cancellationToken);
    Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken);
    Task<bool> DeleteAsync(string storageKey, CancellationToken cancellationToken);
}

/// <summary>Configuration-driven provider selection. No external cloud provider is assumed.</summary>
public sealed class MediaStorageOptions
{
    public const string Section = "Media";
    /// <summary>"local" (working dev/prod-friendly default) or "external-url" (no binary upload).</summary>
    public string StorageProvider { get; set; } = "local";
    /// <summary>Root directory for the local provider. Must be absolute; created if missing. No secrets.</summary>
    public string LocalRoot { get; set; } = "";
    public long MaxUploadBytes { get; set; } = 10 * 1024 * 1024;
}

/// <summary>
/// Local filesystem provider. Server-generated safe keys; writes are confined to <c>LocalRoot</c>;
/// no path traversal; atomic temp-then-move; bytes never stored in DB. Survives app restarts.
/// </summary>
public sealed class LocalFileMediaStorageProvider : IMediaStorageProvider
{
    private readonly string _root;
    public string Name => "local";

    public LocalFileMediaStorageProvider(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Media:LocalRoot is required for local storage.");
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
    }

    private string ResolveSafe(string key)
    {
        // Server-generated keys only: reject separators, rooted, '..', '.'; confine to _root.
        if (string.IsNullOrWhiteSpace(key)
            || key.IndexOfAny(new[] { '/', '\\' }) >= 0
            || key.Contains("..", StringComparison.Ordinal)
            || key.Contains(':', StringComparison.Ordinal)
            || Path.IsPathRooted(key))
        {
            throw new InvalidOperationException("unsafe media key");
        }
        var combined = Path.GetFullPath(Path.Combine(_root, key));
        if (!combined.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(combined, _root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("path traversal blocked");
        }
        return combined;
    }

    public async Task<StoredMediaObject> SaveAsync(string safeKey, byte[] content, string contentType, CancellationToken cancellationToken)
    {
        var target = ResolveSafe(safeKey);
        var tmp = ResolveSafe(safeKey + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllBytesAsync(tmp, content, cancellationToken);
            File.Move(tmp, target, overwrite: true);
        }
        catch { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } throw; }

        var checksum = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(content)).ToLowerInvariant();
        return new StoredMediaObject(Name, safeKey, content.LongLength, checksum);
    }

    public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken)
    {
        try
        {
            var path = ResolveSafe(storageKey);
            if (!File.Exists(path)) return Task.FromResult<Stream?>(null);
            return Task.FromResult<Stream?>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan));
        }
        catch { return Task.FromResult<Stream?>(null); }
    }

    public Task<bool> DeleteAsync(string storageKey, CancellationToken cancellationToken)
    {
        try
        {
            var path = ResolveSafe(storageKey);
            if (File.Exists(path)) File.Delete(path);
            return Task.FromResult(true);
        }
        catch { return Task.FromResult(false); }
    }
}

public static class MediaStorageProviderFactory
{
    public static IMediaStorageProvider Create(MediaStorageOptions options, IConfiguration configuration)
    {
        switch ((options.StorageProvider ?? "local").Trim().ToLowerInvariant())
        {
            case "local":
                var root = string.IsNullOrWhiteSpace(options.LocalRoot)
                    ? Path.Combine(AppContext.BaseDirectory, "App_Data", "media")
                    : options.LocalRoot;
                return new LocalFileMediaStorageProvider(root);
            default:
                throw new InvalidOperationException("Media:StorageProvider must be 'local'; no external cloud provider is configured.");
        }
    }
}
