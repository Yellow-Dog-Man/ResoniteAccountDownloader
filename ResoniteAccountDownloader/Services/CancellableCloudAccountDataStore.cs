using Microsoft.Extensions.Logging;
using SkyFrost.Base;
using System.Threading;
using System.Threading.Tasks;

namespace ResoniteAccountDownloader.Services;

/// <summary>
/// A <see cref="CloudAccountDataStore"/> whose asset downloads can be stopped.
/// </summary>
/// <remarks>
/// <see cref="LocalAccountDataStore"/> downloads assets on its own background queue, which has no way to be cancelled.
/// That queue calls <see cref="DownloadAsset"/> on this store for each job, so once the token is cancelled every queued job
/// fails straight away and the queue drains quickly instead of downloading the rest of the account in the background.
/// </remarks>
public class CancellableCloudAccountDataStore : CloudAccountDataStore
{
    private readonly CancellationToken _token;

    public CancellableCloudAccountDataStore(SkyFrostInterface cloud, CancellationToken token, ILogger<CloudAccountDataStore>? logger = null)
        : base(cloud, logger)
    {
        _token = token;
    }

    public override Task DownloadAsset(string hash, string targetPath)
    {
        _token.ThrowIfCancellationRequested();
        return base.DownloadAsset(hash, targetPath);
    }
}
