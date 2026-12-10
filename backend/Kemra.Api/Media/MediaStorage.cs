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
    /// <summary>Video upload ceiling (MP4/WebM), independent of the image limit above.</summary>
    public long MaxVideoBytes { get; set; } = 50 * 1024 * 1024;
}

/// <summary>
/// Local filesystem provider. Server-generated safe keys; writes are confined to <c>LocalRoot</c>;
/// no path traversal; atomic temp-then-move; bytes never stored in DB. Survives app restarts.
/// </summary>
public sealed class LocalFileMediaStorageProvider : IMediaStorageProvider
{
    private readonly string _root;
    public string Name => "local";
    /// <summary>Resolved absolute storage root (logged at startup; contains no secrets).</summary>
    public string RootPath => _root;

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
    public static IMediaStorageProvider Create(MediaStorageOptions options, IConfiguration configuration, string? environmentName = null)
    {
        switch ((options.StorageProvider ?? "local").Trim().ToLowerInvariant())
        {
            case "local":
                var isDevelopment = string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase);
                var configuredRoot = options.LocalRoot?.Trim();
                string root;
                if (string.IsNullOrWhiteSpace(configuredRoot))
                {
                    if (isDevelopment)
                    {
                        throw new InvalidOperationException(
                            "Media:LocalRoot must be configured in Development to a permanent absolute path "
                            + "(appsettings.Development.json Media:LocalRoot or Media__LocalRoot env var); "
                            + "the AppContext.BaseDirectory/bin fallback is disabled in Development.");
                    }
                    root = Path.Combine(AppContext.BaseDirectory, "App_Data", "media");
                }
                else
                {
                    if (isDevelopment && !Path.IsPathRooted(configuredRoot))
                    {
                        throw new InvalidOperationException(
                            $"Media:LocalRoot must be an absolute path in Development (was '{configuredRoot}').");
                    }
                    root = configuredRoot;
                }

                var provider = new LocalFileMediaStorageProvider(root);
                ValidateWritable(provider.RootPath);
                Console.WriteLine($"[MediaStorage] Local media root: {provider.RootPath}");
                return provider;
            default:
                throw new InvalidOperationException("Media:StorageProvider must be 'local'; no external cloud provider is configured.");
        }
    }

    private static void ValidateWritable(string root)
    {
        var probe = Path.Combine(root, ".kemra-write-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Media storage root '{root}' is not writable ({ex.GetType().Name}); fix Media:LocalRoot permissions.", ex);
        }
    }
}
