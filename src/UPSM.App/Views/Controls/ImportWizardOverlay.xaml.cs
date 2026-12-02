using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UPSM.Core.Apk;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace UPSM.App.Views.Controls;

public sealed partial class ImportWizardOverlay : Grid
{
    private int _step = 1;
    private bool _isImporting;
    private bool _importSucceeded;
    private bool _importFailed;
    private string? _lastApkPath;
    private CancellationTokenSource? _importCts;

    public event Action? Closed;

    public ImportWizardOverlay()
    {
        InitializeComponent();
    }

    public void Open(string? droppedApkPath = null)
    {
        _importSucceeded = false;
        _importFailed = false;
        Step2ErrorBar.IsOpen = false;
        Step3ErrorBar.IsOpen = false;

        if (!string.IsNullOrEmpty(droppedApkPath))
        {
            HandleFilePath(droppedApkPath);
        }
        else
        {
            SetStep(App.Session.Catalog.HasCatalog ? 2 : 1);
        }
    }

    private void SetStep(int step)
    {
        _step = step;
        Step1Panel.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = step == 3 ? Visibility.Visible : Visibility.Collapsed;

        Step1Label.Text = step > 1 ? "✓ 获取安装包" : "1 获取安装包";
        Step2Label.Text = step > 2 ? "✓ 选择文件" : "2 选择文件";
        Step3Label.Text = "3 导入曲库";

        Step1Label.FontWeight = step == 1 ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        Step2Label.FontWeight = step == 2 ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        Step3Label.FontWeight = step == 3 ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;

        bool canCancel = App.Session.Catalog.HasCatalog;

        if (step == 1)
        {
            PrimaryBtn.Content = "我已经有 APK";
            PrimaryBtn.IsEnabled = true;
            SecondaryBtn.Content = "打开 TapTap";
            SecondaryBtn.Visibility = Visibility.Visible;
            SecondaryBtn.IsEnabled = true;
            CloseBtn.Content = "取消";
            CloseBtn.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
        }
        else if (step == 2)
        {
            PrimaryBtn.Content = "选择 APK 文件";
            PrimaryBtn.IsEnabled = true;
            SecondaryBtn.Content = "上一步";
            SecondaryBtn.Visibility = Visibility.Visible;
            SecondaryBtn.IsEnabled = true;
            CloseBtn.Content = "取消";
            CloseBtn.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            UpdateStep3Buttons();
        }
    }

    private void UpdateStep3Buttons()
    {
        if (_isImporting)
        {
            PrimaryBtn.Content = "导入中…";
            PrimaryBtn.IsEnabled = false;
            SecondaryBtn.Visibility = Visibility.Collapsed;
            CloseBtn.Content = "中止";
            CloseBtn.Visibility = Visibility.Visible;
        }
        else if (_importSucceeded)
        {
            PrimaryBtn.Content = "完成";
            PrimaryBtn.IsEnabled = true;
            SecondaryBtn.Visibility = Visibility.Collapsed;
            CloseBtn.Visibility = Visibility.Collapsed;
        }
        else if (_importFailed)
        {
            PrimaryBtn.Content = "重试";
            PrimaryBtn.IsEnabled = !string.IsNullOrEmpty(_lastApkPath);
            SecondaryBtn.Content = "返回重选";
            SecondaryBtn.Visibility = Visibility.Visible;
            SecondaryBtn.IsEnabled = true;
            CloseBtn.Content = "取消";
            CloseBtn.Visibility = App.Session.Catalog.HasCatalog ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async void PrimaryBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_step == 1)
        {
            SetStep(2);
        }
        else if (_step == 2)
        {
            await PickApkFileAsync();
        }
        else if (_step == 3)
        {
            if (_importSucceeded)
            {
                Closed?.Invoke();
            }
            else if (_importFailed && !string.IsNullOrEmpty(_lastApkPath))
            {
                _ = RunImportAsync(_lastApkPath);
            }
        }
    }

    private async void SecondaryBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_step == 1)
        {
            await Launcher.LaunchUriAsync(new Uri("https://www.taptap.cn/app/165287"));
            App.Session.ShowToast("已在浏览器中打开 TapTap 上的 Phigros 页面");
        }
        else if (_step == 2)
        {
            SetStep(1);
        }
        else if (_step == 3 && _importFailed)
        {
            _importFailed = false;
            Step3ErrorBar.IsOpen = false;
            SetStep(2);
        }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_step == 3 && _isImporting)
        {
            _importCts?.Cancel();
            return;
        }
        if (App.Session.Catalog.HasCatalog)
        {
            Closed?.Invoke();
        }
    }

    private async Task PickApkFileAsync()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".apk");
        if (App.MainWindowInstance is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));

        var file = await picker.PickSingleFileAsync();
        if (file is not null)
            HandleFilePath(file.Path);
    }

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = e.DataView.Contains(StandardDataFormats.StorageItems)
            ? DataPackageOperation.Copy
            : DataPackageOperation.None;
    }

    private async void DropZone_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        if (items.FirstOrDefault() is StorageFile file)
            HandleFilePath(file.Path);
    }

    private async void DropZone_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) =>
        await PickApkFileAsync();

    public void HandleFilePath(string path)
    {
        if (!path.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
        {
            SetStep(2);
            Step2ErrorBar.Message = $"这不是 Phigros 的安装包：需要 .apk 文件，而不是 {Path.GetFileName(path)}";
            Step2ErrorBar.IsOpen = true;
            return;
        }

        Step2ErrorBar.IsOpen = false;
        _ = RunImportAsync(path);
    }

    private async Task RunImportAsync(string apkPath)
    {
        _lastApkPath = apkPath;
        _isImporting = true;
        _importSucceeded = false;
        _importFailed = false;
        Step3ErrorBar.IsOpen = false;
        ImportProgressBar.Value = 0;
        ProgressStageText.Text = "正在校验安装包…";
        ProgressDetailText.Text = Path.GetFileName(apkPath);
        SetStep(3);

        _importCts?.Cancel();
        _importCts = new CancellationTokenSource();

        var progress = new Progress<ApkImportProgress>(p =>
        {
            ImportProgressBar.Value = p.Percent;
            ProgressStageText.Text = p.StageName;
            ProgressDetailText.Text = p.Detail;
        });

        try
        {
            var result = await App.Session.ApkImporter.ImportAsync(apkPath, progress, _importCts.Token);
            App.Session.MediaCache.Clear();
            App.Session.RefreshLocalState();

            _isImporting = false;
            _importSucceeded = true;
            ImportProgressBar.Value = 100;
            ProgressStageText.Text = $"已导入 {result.SongsCount} 首曲目";
            ProgressDetailText.Text =
                $"已导入曲绘 {result.DecodedCoversCount} 张、头像 {result.DecodedAvatarsCount} 个、收藏品 {result.CollectionsCount} 项。";
            UpdateStep3Buttons();
            App.Session.ShowToast($"已导入 {result.SongsCount} 首曲目");
        }
        catch (OperationCanceledException)
        {
            _isImporting = false;
            _importFailed = false;
            SetStep(2);
            Step2ErrorBar.Message = "已取消导入，可重新选择 APK";
            Step2ErrorBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            _isImporting = false;
            _importFailed = true;
            ProgressStageText.Text = "解析失败";
            Step3ErrorBar.Message = ex.Message;
            Step3ErrorBar.IsOpen = true;
            UpdateStep3Buttons();
        }
    }
}
