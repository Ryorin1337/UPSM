using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using UPSM.Core.Cloud;
using Windows.Storage.Streams;

namespace UPSM.App.Views.Controls;

public sealed partial class LoginOverlay : Grid
{
    private CancellationTokenSource? _pollCts;
    private TapTapQrSession? _session;

    public event Action? LoginCompleted;

    public LoginOverlay()
    {
        InitializeComponent();
    }

    public void Start()
    {
        _ = StartQrFlowAsync();
    }

    public void CancelPolling()
    {
        _pollCts?.Cancel();
    }

    private async Task StartQrFlowAsync()
    {
        _pollCts?.Cancel();
        _pollCts = new CancellationTokenSource();
        var ct = _pollCts.Token;

        ErrorBar.IsOpen = false;
        StatusRing.IsActive = true;
        StatusText.Text = "正在获取二维码…";
        RefreshBtn.IsEnabled = false;

        try
        {
            _session = await App.Session.TapTapAuth.RequestQrCodeAsync(ct);

            var bmp = new BitmapImage();
            using (var ms = new InMemoryRandomAccessStream())
            {
                await ms.WriteAsync(_session.QrPngBytes.AsBuffer());
                ms.Seek(0);
                await bmp.SetSourceAsync(ms);
            }
            QrImage.Source = bmp;
            StatusText.Text = "等待扫码…";
            RefreshBtn.IsEnabled = true;

            int intervalMs = Math.Max(2, _session.IntervalSeconds) * 1000;
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(intervalMs, ct);
                var poll = await App.Session.TapTapAuth.PollQrCodeAsync(_session, ct);
                if (poll.State == QrPollState.Pending)
                {
                    if (!string.IsNullOrEmpty(poll.Message))
                        StatusText.Text = poll.Message;
                    continue;
                }

                if (poll.State == QrPollState.Denied || poll.State == QrPollState.Expired)
                {
                    StatusRing.IsActive = false;
                    StatusText.Text = poll.Message ?? "二维码已失效，请刷新";
                    return;
                }

                if (poll.State == QrPollState.Approved && poll.TokenData is not null)
                {
                    StatusText.Text = "已授权，正在拉取云存档…";
                    var login = await App.Session.TapTapAuth.CompleteLoginAsync(poll.TokenData, ct);
                    await App.Session.CompleteTapTapLoginAsync(login);
                    LoginCompleted?.Invoke();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on dismiss or refresh
        }
        catch (Exception ex)
        {
            StatusRing.IsActive = false;
            RefreshBtn.IsEnabled = true;
            StatusText.Text = "获取或登录失败";
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
        }
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e) => _ = StartQrFlowAsync();
}
