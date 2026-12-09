using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace ResoniteAccountDownloader.Models;

/// <summary>
/// Counts asset downloads for the progress screen.
/// </summary>
/// <remarks>
/// SkyFrost's <c>LocalAccountDataStore</c> queues each unique asset once, skips assets already on disk, and never reports
/// either to the migration status. This mirrors that queue so the app can show real numbers.
/// </remarks>
public class AssetDownloadCounter
{
    private readonly string _assetsPath;
    private readonly HashSet<string> _seen = new();

    private int _total;
    private int _completed;
    private int _failed;

    public AssetDownloadCounter(string assetsPath)
    {
        _assetsPath = assetsPath;
    }

    /// <summary>Unique assets found in downloaded records so far.</summary>
    public int Total => Volatile.Read(ref _total);

    /// <summary>Assets downloaded, or already present from an earlier download.</summary>
    public int Completed => Volatile.Read(ref _completed);

    /// <summary>Assets that failed to download.</summary>
    public int Failed => Volatile.Read(ref _failed);

    public void AssetFound(string hash)
    {
        lock (_seen)
        {
            if (!_seen.Add(hash))
                return;
        }

        Interlocked.Increment(ref _total);

        // The local store skips these without downloading them, so they will never reach DownloadAsset.
        if (File.Exists(Path.Combine(_assetsPath, hash)))
            Interlocked.Increment(ref _completed);
    }

    public void AssetDownloaded() => Interlocked.Increment(ref _completed);

    public void AssetFailed() => Interlocked.Increment(ref _failed);
}
