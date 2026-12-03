using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UPSM.App.Services;
using UPSM.Core.Cloud;

namespace UPSM.App.Views.Dialogs;

public sealed partial class UpdateDialog : ContentDialog
{
    private readonly UpdateCheckResult _check;
    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading;

    public UpdateDialog(UpdateCheckResult check)
    {
        InitializeComponent();
        _check = check;

        string currentStr = $"v{check.CurrentVersion.Major}.{check.CurrentVersion.Minor}.{Math.Max(0, check.CurrentVersion.Build)}";
        string remoteStr = !string.IsNullOrWhiteSpace(check.Manifest.Tag)
            ? check.Manifest.Tag!
            : $"v{check.RemoteVersion.Major}.{check.RemoteVersion.Minor}.{Math.Max(0, check.RemoteVersion.Build)}";

        VersionSummaryText.Text = $"{currentStr}  →  {remoteStr}";
        if (DateTimeOffset.TryParse(check.Manifest.PublishedAt, out var dt))
            PublishedAtText.Text = $"发布时间：{dt.LocalDateTime:yyyy-MM-dd HH:mm}";
        else
            PublishedAtText.Visibility = Visibility.Collapsed;

        NotesText.Text = string.IsNullOrWhiteSpace(check.Manifest.Notes)
            ? "包含体验优化与问题修复。"
            : check.Manifest.Notes;

        IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(check.Manifest.DownloadUrl);
        if (string.IsNullOrWhiteSpace(check.Manifest.ReleaseUrl))
            SecondaryButtonText = string.Empty;

        PrimaryButtonClick += OnPrimaryButtonClick;
        SecondaryButtonClick += OnSecondaryButtonClick;
        Closed += (_, _) => _downloadCts?.Cancel();
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_isDownloading)
        {
            args.Cancel = true;
            return;
        }

        var deferral = args.GetDeferral();
        _isDownloading = true;
        _downloadCts = new CancellationTokenSource();

        ErrorBar.IsOpen = false;
        ProgressPanel.Visibility = Visibility.Visible;
        DownloadProgressBar.IsIndeterminate = true;
        ProgressStatusText.Text = "正在连接下载服务器…";
        IsPrimaryButtonEnabled = false;
        IsSecondaryButtonEnabled = false;
        CloseButtonText = "取消下载";

        try
        {
            var progress = new Progress<UpdateDownloadProgress>(p =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (p.Percent > 0)
                    {
                        DownloadProgressBar.IsIndeterminate = false;
                        DownloadProgressBar.Value = p.Percent;
                    }
                    else
                    {
                        DownloadProgressBar.IsIndeterminate = true;
                    }
                    ProgressStatusText.Text = p.StatusText;
                });
            });

            string payloadDir = await App.Session.Updater.DownloadAndPrepareUpdateAsync(
                _check.Manifest, progress, _downloadCts.Token);

            string appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            int pid = Environment.ProcessId;
            App.Session.Updater.LaunchSelfUpdate(payloadDir, appDir, pid);

            deferral.Complete();
            Application.Current.Exit();
        }
        catch (OperationCanceledException)
        {
            args.Cancel = true;
            ResetUiAfterFailure(null);
            deferral.Complete();
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            ResetUiAfterFailure($"更新失败：{ex.Message}");
            deferral.Complete();
        }
        finally
        {
            _isDownloading = false;
        }
    }

    private void OnSecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        string? url = _check.Manifest.ReleaseUrl;
        if (!string.IsNullOrWhiteSpace(url))
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                args.Cancel = true;
                ErrorBar.Message = $"无法打开浏览器：{ex.Message}";
                ErrorBar.IsOpen = true;
            }
        }
    }

    private void ResetUiAfterFailure(string? errorMsg)
    {
        ProgressPanel.Visibility = Visibility.Collapsed;
        IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(_check.Manifest.DownloadUrl);
        IsSecondaryButtonEnabled = !string.IsNullOrWhiteSpace(_check.Manifest.ReleaseUrl);
        CloseButtonText = "稍后提醒";
        if (!string.IsNullOrEmpty(errorMsg))
        {
            ErrorBar.Message = errorMsg;
            ErrorBar.IsOpen = true;
        }
    }
}
