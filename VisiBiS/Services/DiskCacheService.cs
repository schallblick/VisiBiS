using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dalamud.Plugin.Services;

namespace VisiBiS.Services;

public sealed record DiskCacheEntry(string Content, DateTimeOffset SavedAtUtc, bool IsExpired);

/// <summary>
/// Thread-safe disk cache stored under the plugin's config directory to minimize requests
/// to community FFXIV sites and enable fast offline fallback.
/// </summary>
public sealed class DiskCacheService
{
    private readonly string cacheDirectory;
    private readonly IPluginLog log;
    private readonly Lock fileLock = new();

    private sealed record Envelope(DateTimeOffset SavedAtUtc, string Content);

    public DiskCacheService(string pluginConfigDirectory, IPluginLog log)
    {
        this.log = log;
        cacheDirectory = Path.Combine(pluginConfigDirectory, "cache");
        try
        {
            Directory.CreateDirectory(cacheDirectory);
        }
        catch (Exception ex)
        {
            this.log.Warning(ex, "Failed to create VisiBiS cache directory at {Dir}", cacheDirectory);
        }
    }

    public DiskCacheEntry? TryRead(string cacheKey, TimeSpan maxAge)
    {
        var path = GetPath(cacheKey);
        lock (fileLock)
        {
            try
            {
                if (!File.Exists(path))
                    return null;

                var raw = File.ReadAllText(path, Encoding.UTF8);
                var env = JsonSerializer.Deserialize<Envelope>(raw);
                if (env == null || string.IsNullOrEmpty(env.Content))
                    return null;

                var isExpired = (DateTimeOffset.UtcNow - env.SavedAtUtc) > maxAge;
                return new DiskCacheEntry(env.Content, env.SavedAtUtc, isExpired);
            }
            catch (Exception ex)
            {
                log.Debug(ex, "Cache read failed for key {Key}", cacheKey);
                return null;
            }
        }
    }

    public void Write(string cacheKey, string content)
    {
        var path = GetPath(cacheKey);
        lock (fileLock)
        {
            try
            {
                Directory.CreateDirectory(cacheDirectory);
                var env = new Envelope(DateTimeOffset.UtcNow, content);
                var json = JsonSerializer.Serialize(env);
                File.WriteAllText(path, json, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Cache write failed for key {Key}", cacheKey);
            }
        }
    }

    public int ClearAll()
    {
        var removed = 0;
        lock (fileLock)
        {
            try
            {
                if (!Directory.Exists(cacheDirectory))
                    return 0;

                foreach (var file in Directory.EnumerateFiles(cacheDirectory, "*.json"))
                {
                    try
                    {
                        File.Delete(file);
                        removed++;
                    }
                    catch (Exception ex)
                    {
                        log.Debug(ex, "Failed to delete cache file {File}", file);
                    }
                }
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Failed to clear cache directory");
            }
        }

        return removed;
    }

    /// <summary>
    /// Prunes stale cache files older than <paramref name="maxRetention"/> asynchronously off the main thread.
    /// </summary>
    public void PruneStaleAsync(TimeSpan maxRetention)
    {
        _ = Task.Run(() =>
        {
            var cutoff = DateTime.UtcNow - maxRetention;
            var pruned = 0;
            lock (fileLock)
            {
                try
                {
                    if (!Directory.Exists(cacheDirectory))
                        return;

                    foreach (var file in Directory.EnumerateFiles(cacheDirectory, "*.json"))
                    {
                        try
                        {
                            if (File.GetLastWriteTimeUtc(file) < cutoff)
                            {
                                File.Delete(file);
                                pruned++;
                            }
                        }
                        catch
                        {
                            // Ignore transient lock on individual cache file
                        }
                    }
                }
                catch (Exception ex)
                {
                    log.Debug(ex, "Cache pruning encountered an error");
                }
            }

            if (pruned > 0)
                log.Debug("Pruned {Count} stale VisiBiS cache file(s).", pruned);
        });
    }

    public int GetCachedFileCount()
    {
        try
        {
            return Directory.Exists(cacheDirectory)
                ? Directory.EnumerateFiles(cacheDirectory, "*.json").Count()
                : 0;
        }
        catch
        {
            return 0;
        }
    }

    private string GetPath(string cacheKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(cacheKey));
        var name = Convert.ToHexString(hash).ToLowerInvariant();
        return Path.Combine(cacheDirectory, $"{name}.json");
    }
}
