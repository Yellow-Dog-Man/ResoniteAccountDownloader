using ResoniteAccountDownloader.Services;
using ResoniteAccountDownloader.Utilities;
using ResoniteAccountDownloader.Views;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;
using System;
using System.Reactive;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AccountOperationUtilities.Interfaces;
using Microsoft.Extensions.Logging;
using ResoniteAccountDownloader.Models;

namespace ResoniteAccountDownloader.ViewModels;

public class ProgressViewModel : ViewModelBase
{
    public enum DownloadCancelResult
    {
        CancelationNotPossible = 0,
        CancellationCancelled,
        Cancelled,
    }

    [Reactive]
    public string ProgressText { get; set; } = string.Empty;

    [Reactive]
    public string? ProgressPhase { get; set; } = string.Empty;

    [Reactive]
    public bool ShouldShowPhase { get; set; } = false;
    public IAccountDownloadStatus? Status => Downloader.Status;

    [Reactive]
    public IAccountDownloadConfig Config { get; private set; }

    [Reactive]
    public UserProfileViewModel ProfileViewModel { get; set; }

    public ReactiveCommand<Unit, DownloadCancelResult> Cancel { get; }

    [Reactive]
    public bool IsRunning { get; set; } = false;

    public ProgressStatisticsViewModel ProgressStatistics { get; }

    // Non-UI Stuff
    private IAppCloudService CloudService { get; }
    private IAccountDownloader Downloader { get; }
    private ILogger Logger { get; }

    // Released when the download ends, so a finished download no longer handles the main window closing.
    private readonly IDisposable _windowCloseHandler;

    public ProgressViewModel(IScreen hostScreen, IViewModelFactory viewModels, IAppCloudService cloudService, IAccountDownloader downloader, IAccountDownloadConfig config, ILogger<ProgressViewModel> logger)
        : base(hostScreen, viewModels)
    {
        Logger = logger;
        CloudService = cloudService;
        Downloader = downloader;

        ProfileViewModel = new UserProfileViewModel(CloudService.Profile);

        Downloader.ProgressMessageHandler += SetProgressText;


        this.WhenAnyValue(x => x.ProgressPhase).Subscribe(x => ShouldShowPhase = x != null);

        Cancel = ReactiveCommand.CreateFromTask(() => CancelDownload());
        Config = config;

        _windowCloseHandler = GlobalInteractions.OnMainWindowClose.RegisterHandler(async input =>
        {
            // If the user closes the window and we're running a download
            // Ask the user if they want to cancel the download
            var result = await CancelDownload();

            // If the result is CancellationCancelled, then
            // they do not want to cancel the download
            // In these cases, prevent the window from closing by setting output to "True"
            if (result == DownloadCancelResult.CancellationCancelled)
                input.SetOutput(true);
        });

        _ = StartDownload(config);

        ProgressStatistics = new ProgressStatisticsViewModel(config, Downloader.Status!);
    }

    private async Task StartDownload(IAccountDownloadConfig config)
    {
        IsRunning = true;
        IDownloadResult res;
        try
        {
            res = await Downloader.Start(config);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Download failed with an unexpected exception");
            res = new ResoniteIDownloadResult { Result = DownloadResultType.Error, Error = ex.Message, Exception = ex };
        }

        try
        {
            await DownloadComplete(res);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error while handling the end of the download");
        }
    }

    private async Task DownloadComplete(IDownloadResult result)
    {
        IsRunning = false;
        _windowCloseHandler.Dispose();
        switch(result.Result)
        {
            case DownloadResultType.Sucessful:
                await HandleSucces();
                break;
            case DownloadResultType.Cancelled:
                await HandleCancel();
                break;
            case DownloadResultType.Error:
            default:
                await HandleFailure(result);
                break;
        }
    }

    private async Task HandleCancel()
    {
        await GlobalInteractions.ShowMessageBox.Handle(new MessageBoxRequest(Res.Errors_DownloadCancelled));
        await Navigate<GettingStartedViewModel>();
    }

    private async Task HandleFailure(IDownloadResult result)
    {
        await GlobalInteractions.ShowMessageBox.Handle(new MessageBoxRequest(string.Format(Res.Errors_DownloadFailure, string.IsNullOrWhiteSpace(result.Error) ? Res.Errors_UnknownError : result.Error)));
        await Navigate<GettingStartedViewModel>();
    }

    private async Task HandleSucces()
    {

        await GlobalInteractions.ShowMessageBox.Handle(new MessageBoxRequest(Res.DownloadComplete));

        await Navigate<CompleteViewModel>(Config, Status!);
    }

    private void SetProgressText(string text)
    {
        ProgressPhase = Downloader.DownloadPhase;
        ProgressText = text;
    }

    private async Task<DownloadCancelResult> CancelDownload()
    {

        if (!IsRunning)
            return DownloadCancelResult.CancelationNotPossible;

        var result = await GlobalInteractions.ShowYesNoBox.Handle(new MessageBoxRequest(Res.AreYouSureDownloadCancel));

        if (result.Result == YesNo.No)
            return DownloadCancelResult.CancellationCancelled;

        Downloader.Cancel();
        IsRunning = false;

        return DownloadCancelResult.Cancelled;
    }
}
