

using AccountOperationUtilities.Interfaces;
using Avalonia.Threading;
using Elements.Core;
using Microsoft.Extensions.Logging;
using ResoniteAccountDownloader.Models;
using SkyFrost.Base;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ResoniteAccountDownloader.Services;
public class ResoniteAccountDownloadManager : IAccountDownloader
{
    private SkyFrostInterface Interface { get; }

    private AccountTransferController? Controller { get; set; }
    public Action<string>? ProgressMessageHandler { get; set; } = null;

    public string? DownloadPhase => Controller?.Status.Phase;

    private ResoniteDownloadStatus? _Status { get; set; } = null;
    // TODO
    public IAccountDownloadStatus? Status => _Status;

    private CancellationTokenSource? CancelTokenSource = null;

    private readonly ILogger Logger;
    private readonly ILoggerFactory LogFactory;
    private readonly IIdService IdGen;

    private readonly DispatcherTimer StatsTimer = new();

    public ResoniteAccountDownloadManager(SkyFrostInterface cloudInterface, ILogger<ResoniteAccountDownloadManager> logger, ILoggerFactory loggerFactory, IIdService idGen)
    {
        Logger = logger;
        LogFactory = loggerFactory;
        Interface = cloudInterface;
        StatsTimer.Interval = TimeSpan.FromSeconds(1);
        StatsTimer.Tick += StatsTimer_Tick;
        IdGen = idGen;
    }

    private void StatsTimer_Tick(object? sender, EventArgs e)
    {
        if (Controller == null)
            return;
        Controller.Status?.UpdateStats();
        _Status?.UpdateStats();
    }

    // Here we're just hiding the implementation from consumers of ResoniteAccountDownloader, it seems messy but Interfaces make this easier to develop
    // and easier to swap stuff in and out.
    private void SurfaceProgressMessage(string message)
    {
        // SkyFrost only checks for cancellation between some phases. Others, such as the record audit log, run to the end
        // regardless. Every phase posts progress messages, so stop the transfer here instead: the controller catches this
        // and returns false. Thrown from the asset queue, it ends the queue and drops the jobs still waiting.
        if (CancelTokenSource?.IsCancellationRequested == true)
            throw new OperationCanceledException(CancelTokenSource.Token);

        Logger.LogInformation("Progress Message:{phase} - {message}", Controller?.Status.Phase ?? "Pending", message);

        ProgressMessageHandler?.Invoke(message);
    }

    public string LatestProgressMessage => Controller?.ProgressMessage ?? string.Empty;

    public void Cancel()
    {
        this.Logger.LogInformation("Cancelling download for {user}", Interface.CurrentUser.Username);
        if (CancelTokenSource != null && CancelTokenSource.Token.CanBeCanceled)
        {
            StatsTimer.Stop();
            CancelTokenSource.Cancel();
        }
    }

    public async Task<IDownloadResult> Start(IAccountDownloadConfig config)
    {
        this.Logger.LogInformation("Starting download for {user}", Interface.CurrentUser.Username);
        this.Logger.LogInformation("Saving output to {filePath}", config.FilePath);
        this.Logger.LogInformation("With config {config}", config);
        CancelTokenSource = new CancellationTokenSource();

        LocalAccountDataStore? local = null;
        try
        {
            var libraryConfig = CreateConfigFromIAccountDownloadConfig(config);

            // We do not include the user's username here as Resonite Account Downloader takes care of this.
            // It'll store items owned by a user in a folder based on their User ID.
            local = new LocalAccountDataStore(Interface.Platform, Interface.CurrentUser.Id, config.FilePath, config.FilePath + "/Assets");
            var assets = new AssetDownloadCounter(local.AssetsPath);
            var cloud = new AccountDownloaderAccountDataStore(Interface, CancelTokenSource.Token, assets, LogFactory.CreateLogger<CloudAccountDataStore>());
            Controller = new AccountTransferController(cloud, local, IdGen.CreateId(), libraryConfig)
            {
                // SkyFrost.Base leaves this null, and Transfer() reads it for every group it downloads.
                GroupsCompleted = new HashSet<string>(),
            };
            Controller.ProgressMessagePosted += SurfaceProgressMessage;

            // Wrap the Status Model.
            _Status = new ResoniteDownloadStatus(Controller.Status, assets);

            StatsTimer.Start();

            var res = await StartDownload(local);

            // Log a status report
            if (Status != null)
                Logger.LogInformation(Status.GenerateReport());

            return res;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Download failed with an unexpected exception");
            if (local != null)
                await StopBackgroundDownloads(local);

            return new ResoniteIDownloadResult
            {
                Result = DownloadResultType.Error,
                Error = ex.Message,
                Exception = ex,
            };
        }
        finally
        {
            StatsTimer.Stop();
        }
    }

    private async Task<IDownloadResult> StartDownload(LocalAccountDataStore local)
    {
        var result = await Controller!.Transfer(CancelTokenSource!.Token);
        this.Logger.LogInformation("Download Finished with result: {result}", result);

        StatsTimer.Stop();

        // Read this before stopping the background downloads, which cancels the token itself.
        var wasCancelled = CancelTokenSource.IsCancellationRequested;

        if (result)
            return new ResoniteIDownloadResult { Result = DownloadResultType.Sucessful };

        // On success the controller finishes the asset queue itself. On failure or cancellation it does not,
        // so stop it here or it keeps downloading after we report the result.
        await StopBackgroundDownloads(local);

        if (wasCancelled)
            return new ResoniteIDownloadResult { Result = DownloadResultType.Cancelled };

        var error = Controller.Status?.Error;
        this.Logger.LogError("Download failed: {error}", error);

        return new ResoniteIDownloadResult
        {
            Result = DownloadResultType.Error,
            Error = SummariseError(error),
        };
    }

    private async Task StopBackgroundDownloads(LocalAccountDataStore local)
    {
        if (Controller != null)
            Controller.ProgressMessagePosted -= SurfaceProgressMessage;

        if (CancelTokenSource != null && !CancelTokenSource.IsCancellationRequested)
            CancelTokenSource.Cancel();

        Logger.LogInformation("Stopping queued asset downloads");
        try
        {
            // Every queued job now fails at once, so this only waits for downloads that were already in progress.
            await local.Complete().ConfigureAwait(false);
        }
        catch (Exception ex) when (CancelTokenSource?.IsCancellationRequested == true && ex is OperationCanceledException or AggregateException { InnerException: OperationCanceledException })
        {
            // Expected: SurfaceProgressMessage ends the queue this way after a cancel.
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Error while stopping queued asset downloads");
        }
        Logger.LogInformation("Queued asset downloads stopped");
    }

    // The controller stores the whole exception text, stack trace included. Show only its first line to the user;
    // the full text is in the log.
    private static string SummariseError(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
            return Res.Errors_UnknownError;

        var firstLine = error.Split('\n', 2)[0].Trim();
        return string.IsNullOrEmpty(firstLine) ? Res.Errors_UnknownError : firstLine;
    }

    private static AccountMigrationConfig CreateConfigFromIAccountDownloadConfig(IAccountDownloadConfig config)
    {
        var downloadConfig = new AccountMigrationConfig
        {
            MigrateCloudVariableDefinitions = config.DownloadCloudVariableDefinitions,
            MigrateCloudVariables = config.DownloadCloudVariables,
            MigrateUserProfile = config.DownloadUserMetadata,
            MigrateContacts = config.DownloadContacts,
            MigrateMessageHistory = config.DownloadMessageHistory,
            MigrateUserRecords = config.DownloadUserRecords,
            MigrateFundingEvents = config.DownloadFundingEvents,
            MigrateRecordAuditLog = config.DownloadRecordAuditLog,
            MigrateExitMessages = config.DownloadExitMessages,

            // Prevent download of groups that haven't been selected
            MigrateGroups = config.DownloadGroups.Any(),
            GroupsToMigrate = new HashSet<string>(config.GroupsToDownload),
        };

        return downloadConfig;
    }
}
