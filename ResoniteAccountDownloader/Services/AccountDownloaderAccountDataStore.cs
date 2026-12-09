using Microsoft.Extensions.Logging;
using ResoniteAccountDownloader.Models;
using SkyFrost.Base;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ResoniteAccountDownloader.Services;

/// <summary>
/// Adapts <see cref="CloudAccountDataStore"/> to the Account Downloader's needs: asset downloads can be stopped,
/// and assets are counted for the progress screen.
/// </summary>
/// <remarks>
/// <see cref="LocalAccountDataStore"/> downloads assets on its own background queue, which has no way to be cancelled.
/// That queue calls <see cref="DownloadAsset"/> on this store for each job, so once the token is cancelled every queued job
/// fails straight away and the queue drains quickly instead of downloading the rest of the account in the background.
///
/// Every record the local store saves comes from this store first, so its asset manifest is counted here as it passes through.
/// </remarks>
public class AccountDownloaderAccountDataStore : CloudAccountDataStore
{
    private readonly CancellationToken _token;
    private readonly AssetDownloadCounter _assets;

    public AccountDownloaderAccountDataStore(SkyFrostInterface cloud, CancellationToken token, AssetDownloadCounter assets, ILogger<CloudAccountDataStore>? logger = null)
        : base(cloud, logger)
    {
        _token = token;
        _assets = assets;
    }

    public override async Task DownloadAsset(string hash, string targetPath)
    {
        _token.ThrowIfCancellationRequested();
        try
        {
            await base.DownloadAsset(hash, targetPath).ConfigureAwait(false);
            _assets.AssetDownloaded();
        }
        catch (Exception) when (!_token.IsCancellationRequested)
        {
            _assets.AssetFailed();
            throw;
        }
    }

    public override async Task<Record> GetRecord(string ownerId, string recordId)
    {
        var record = await base.GetRecord(ownerId, recordId).ConfigureAwait(false);
        CountAssets(record);
        return record;
    }

    public override async IAsyncEnumerable<Record> GetRecords(string ownerId, DateTime? from, Action<string>? searchProgressReport = null)
    {
        await foreach (var record in base.GetRecords(ownerId, from, searchProgressReport!).ConfigureAwait(false))
        {
            CountAssets(record);
            yield return record;
        }
    }

    private void CountAssets(Record? record)
    {
        if (record?.AssetManifest == null)
            return;

        foreach (var asset in record.AssetManifest)
            _assets.AssetFound(asset.Hash);
    }
}
