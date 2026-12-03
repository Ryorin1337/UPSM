using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using UPSM.App.Services;
using UPSM.App.Views;
using UPSM.App.Views.Dialogs;
using UPSM.Core.Analytics;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.System;
using WinRT.Interop;

namespace UPSM.App;

public sealed partial class MainWindow : Window
{
    private const int LogicalDefaultWidth = 1320;
    private const int LogicalDefaultHeight = 860;
    private const int LogicalMinWidth = 1040;
    private const int LogicalMinHeight = 680;
    private const uint WM_GETMINMAXINFO = 0x0024;
    private const nuint SubclassId = 1001;

    private delegate nint SubclassProc(nint hWnd, uint uMsg, nint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint uMsg, nint wParam, nint lParam);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    private readonly SubclassProc _subclassProc;
    private readonly nint _hwnd;
    private DispatcherTimer? _toastTimer;
    private string _currentPage = "scores";
    private bool _dialogOpen;

    public static bool IsMicaSupported => MicaController.IsSupported();

    public MainWindow()
    {
        InitializeComponent();

        // Backdrop: Mica first, fallback to DesktopAcrylic ONLY when Mica is unsupported
        if (IsMicaSupported)
        {
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
            AccountCenterCard.Background = Application.Current.Resources["SolidBackgroundFillColorTertiaryBrush"] as Brush
                ?? Application.Current.Resources["SolidBackgroundFillColorBaseBrush"] as Brush;
        }
        else
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
            AccountCenterCard.Background = Application.Current.Resources["AcrylicInAppFillColorDefaultBrush"] as Brush
                ?? Application.Current.Resources["SolidBackgroundFillColorTertiaryBrush"] as Brush
                ?? Application.Current.Resources["SolidBackgroundFillColorBaseBrush"] as Brush;
        }

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBarDragRegion);

        _hwnd = WindowNative.GetWindowHandle(this);
        _subclassProc = WindowSubclassCallback;
        SetWindowSubclass(_hwnd, _subclassProc, SubclassId, 0);
        ConfigureInitialWindowSizeAndCenter();

        Closed += (_, _) => RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);

        AccountCenterControl.RequestCloseFlyout += () => AccountCenterOverlay.Visibility = Visibility.Collapsed;

        LoginOverlayControl.LoginCompleted += () =>
        {
            LoginOverlayControl.Visibility = Visibility.Collapsed;
            UpdateChrome();
            EnforceMandatoryGates();
        };

        ImportOverlay.Closed += () =>
        {
            ImportOverlay.Visibility = Visibility.Collapsed;
            UpdateChrome();
            EnforceMandatoryGates();
        };

        App.Session.StateChanged += () => DispatcherQueue.TryEnqueue(UpdateChrome);
        App.Session.ToastRequested += (msg, err) => DispatcherQueue.TryEnqueue(() => ShowToast(msg, err));
        App.Session.LoginRequested += () => DispatcherQueue.TryEnqueue(ShowLoginOverlay);
        App.Session.ImportWizardRequested += path => DispatcherQueue.TryEnqueue(() => ShowImportOverlay(path));

        NavView.SelectedItem = NavView.MenuItems[0];
        ContentFrame.Navigate(typeof(ScoresPage));
        UpdateAccountTileForPaneState(NavView.IsPaneOpen);

        RootGrid.Loaded += async (_, _) =>
        {
            UpdateChrome();
            await App.Session.InitializeStartupAsync();
            EnforceMandatoryGates();
            _ = CheckForUpdatesOnStartupAsync();
        };
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        try
        {
            if (!App.Session.Workspace.GetAutoCheckUpdates()) return;
            await Task.Delay(2000);

            if (ImportOverlay.Visibility == Visibility.Visible ||
                LoginOverlayControl.Visibility == Visibility.Visible ||
                _dialogOpen)
            {
                return;
            }

            var result = await App.Session.Updater.CheckForUpdateAsync(AppSession.CurrentAppVersion);
            if (!result.HasUpdate) return;

            if (ImportOverlay.Visibility == Visibility.Visible ||
                LoginOverlayControl.Visibility == Visibility.Visible ||
                _dialogOpen)
            {
                return;
            }

            _dialogOpen = true;
            try
            {
                var dlg = new UpdateDialog(result) { XamlRoot = RootGrid.XamlRoot };
                await dlg.ShowAsync();
            }
            finally
            {
                _dialogOpen = false;
            }
        }
        catch
        {
            // Silent on startup when offline or manifest unavailable
        }
    }

    private void ConfigureInitialWindowSizeAndCenter()
    {
        double scale = Math.Max(1.0, GetDpiForWindow(_hwnd) / 96.0);
        var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = displayArea.WorkArea;

        int targetW = Math.Min((int)(LogicalDefaultWidth * scale), (int)(work.Width * 0.92));
        int targetH = Math.Min((int)(LogicalDefaultHeight * scale), (int)(work.Height * 0.92));
        int minW = Math.Min((int)(LogicalMinWidth * scale), work.Width);
        int minH = Math.Min((int)(LogicalMinHeight * scale), work.Height);

        targetW = Math.Max(targetW, minW);
        targetH = Math.Max(targetH, minH);

        int x = work.X + (work.Width - targetW) / 2;
        int y = work.Y + (work.Height - targetH) / 2;
        AppWindow.MoveAndResize(new RectInt32(x, y, targetW, targetH));
    }

    private nint WindowSubclassCallback(nint hWnd, uint uMsg, nint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (uMsg == WM_GETMINMAXINFO && lParam != 0)
        {
            double scale = Math.Max(1.0, GetDpiForWindow(hWnd) / 96.0);
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            mmi.ptMinTrackSize.X = (int)(LogicalMinWidth * scale);
            mmi.ptMinTrackSize.Y = (int)(LogicalMinHeight * scale);
            Marshal.StructureToPtr(mmi, lParam, false);
        }
        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private void EnforceMandatoryGates()
    {
        if (!App.Session.Catalog.HasCatalog)
        {
            AccountCenterOverlay.Visibility = Visibility.Collapsed;
            LoginOverlayControl.CancelPolling();
            LoginOverlayControl.Visibility = Visibility.Collapsed;
            if (ImportOverlay.Visibility != Visibility.Visible)
                ShowImportOverlay(null);
            return;
        }

        if (App.Session.CurrentAccount is null)
        {
            AccountCenterOverlay.Visibility = Visibility.Collapsed;
            ImportOverlay.Visibility = Visibility.Collapsed;
            if (LoginOverlayControl.Visibility != Visibility.Visible)
                ShowLoginOverlay();
            return;
        }

        if (LoginOverlayControl.Visibility == Visibility.Visible)
            LoginOverlayControl.Visibility = Visibility.Collapsed;
    }

    private void NavView_PaneOpening(NavigationView sender, object args) => UpdateAccountTileForPaneState(true);
    private void NavView_PaneClosing(NavigationView sender, NavigationViewPaneClosingEventArgs args) => UpdateAccountTileForPaneState(false);
    private void NavView_DisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args) =>
        UpdateAccountTileForPaneState(sender.IsPaneOpen);

    private void UpdateAccountTileForPaneState(bool isOpen)
    {
        if (isOpen)
        {
            TileCol1.Width = new GridLength(1, GridUnitType.Star);
            TileCol2.Width = GridLength.Auto;
            TileTextPanel.Visibility = Visibility.Visible;
            TileDot.Visibility = App.Session.CurrentAccount is not null ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            TileCol1.Width = new GridLength(0);
            TileCol2.Width = new GridLength(0);
            TileTextPanel.Visibility = Visibility.Collapsed;
            TileDot.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowLoginOverlay()
    {
        AccountCenterOverlay.Visibility = Visibility.Collapsed;
        ImportOverlay.Visibility = Visibility.Collapsed;
        LoginOverlayControl.Visibility = Visibility.Visible;
        LoginOverlayControl.Start();
    }

    private void ShowImportOverlay(string? droppedApkPath)
    {
        AccountCenterOverlay.Visibility = Visibility.Collapsed;
        LoginOverlayControl.CancelPolling();
        LoginOverlayControl.Visibility = Visibility.Collapsed;
        ImportOverlay.Visibility = Visibility.Visible;
        ImportOverlay.Open(droppedApkPath);
    }

    private async void UpdateChrome()
    {
        var acct = App.Session.CurrentAccount;
        var status = App.Session.Status;
        var ws = App.Session.Workspace;

        SyncButton.Visibility = (acct is not null && status.HasLoadedSave) ? Visibility.Visible : Visibility.Collapsed;
        int pending = status.PendingChangeCount;
        DiscardButton.Visibility = (acct is not null && status.HasLoadedSave && pending > 0)
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (pending > 0)
        {
            SyncButton.Style = Application.Current.Resources["AccentButtonStyle"] as Style;
            SyncStatusDot.Visibility = Visibility.Collapsed;
            SyncButtonText.Text = $"同步到云端 · {pending} 项";
        }
        else
        {
            SyncButton.Style = Application.Current.Resources["DefaultButtonStyle"] as Style;
            SyncStatusDot.Visibility = Visibility.Visible;
            SyncButtonText.Text = "已同步";
        }

        if (acct is not null)
        {
            double rks = RksAnalyzer.ComputePlayerRks(ws.GetCurrentRecords(), ws.GetDiffMap());
            TileNameText.Text = acct.Nickname;
            TileSubText.Text = $"RKS {rks:F4}";
            TileInitialText.Text = string.IsNullOrEmpty(acct.Nickname) ? "U" : acct.Nickname[..1];
            TileDot.Visibility = NavView.IsPaneOpen ? Visibility.Visible : Visibility.Collapsed;
            TileDot.Fill = (Brush)Application.Current.Resources[pending > 0 ? "WarnAmberBrush" : "OkGreenBrush"];

            var user = ws.GetCurrentUserProfile();
            var avImg = await App.Session.MediaCache.GetImageAsync(user.Avatar, "avatar");
            TileAvatarBrush.ImageSource = avImg;
            TileAvatarEllipse.Visibility = avImg is not null ? Visibility.Visible : Visibility.Collapsed;
            TileInitialText.Visibility = avImg is not null ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            TileNameText.Text = "未登录";
            TileSubText.Text = "点击登录";
            TileInitialText.Text = "?";
            TileInitialText.Visibility = Visibility.Visible;
            TileAvatarBrush.ImageSource = null;
            TileAvatarEllipse.Visibility = Visibility.Collapsed;
            TileDot.Visibility = Visibility.Collapsed;
        }
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item) return;
        string tag = item.Tag?.ToString() ?? "scores";
        _currentPage = tag;
        Type pageType = tag switch
        {
            "analysis" => typeof(AnalysisPage),
            "unlock" => typeof(UnlockPage),
            "story" => typeof(StoryPage),
            _ => typeof(ScoresPage),
        };
        if (ContentFrame.CurrentSourcePageType != pageType)
            ContentFrame.Navigate(pageType);
        UpdateChrome();
    }

    private async void SyncButton_Click(object sender, RoutedEventArgs e)
    {
        if (App.Session.CurrentAccount is null)
        {
            ShowLoginOverlay();
            return;
        }

        var changes = App.Session.Workspace.GetPendingChanges();
        if (changes.Count == 0)
        {
            ShowToast("云端已是最新");
            return;
        }

        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            var dlg = new SyncDiffDialog(changes) { XamlRoot = RootGrid.XamlRoot };
            await dlg.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async void DiscardButton_Click(object sender, RoutedEventArgs e)
    {
        if (App.Session.CurrentAccount is null)
        {
            ShowLoginOverlay();
            return;
        }

        int pending = App.Session.Status.PendingChangeCount;
        if (pending <= 0 || _dialogOpen) return;

        _dialogOpen = true;
        try
        {
            var confirm = new ContentDialog
            {
                Title = "撤销所有未同步更改？",
                Content = $"将丢弃当前 {pending} 项未同步改动（包括成绩、解锁、名片、设置与剧情修改），恢复为上次同步时的状态。此操作无法撤销。",
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                PrimaryButtonText = "撤销更改",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = RootGrid.XamlRoot,
            };
            if (await confirm.ShowAsync() == ContentDialogResult.Primary)
            {
                App.Session.DiscardPendingChanges();
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private void AccountTileButton_Click(object sender, RoutedEventArgs e)
    {
        if (!App.Session.Catalog.HasCatalog)
        {
            ShowImportOverlay(null);
            return;
        }

        if (App.Session.CurrentAccount is null)
        {
            ShowLoginOverlay();
            return;
        }

        if (AccountCenterOverlay.Visibility == Visibility.Visible)
        {
            AccountCenterOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        AccountCenterControl.BindFromSession();
        AccountCenterOverlay.Visibility = Visibility.Visible;
    }

    private void AccountBackdrop_Tapped(object sender, TappedRoutedEventArgs e)
    {
        AccountCenterOverlay.Visibility = Visibility.Collapsed;
    }

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && AccountCenterOverlay.Visibility == Visibility.Visible)
        {
            AccountCenterOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
    }

    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        e.AcceptedOperation = e.DataView.Contains(StandardDataFormats.StorageItems)
            ? DataPackageOperation.Copy
            : DataPackageOperation.None;
    }

    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
        if (App.Session.Catalog.HasCatalog &&
            ImportOverlay.Visibility != Visibility.Visible &&
            App.Session.CurrentAccount is null)
        {
            ShowToast("请先登录 TapTap 账号", isError: true);
            return;
        }

        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        if (items.FirstOrDefault() is not StorageFile file) return;

        ShowImportOverlay(file.Path);
    }

    private void ShowToast(string message, bool isError = false)
    {
        ToastBar.Message = message;
        ToastBar.Severity = isError ? InfoBarSeverity.Error : InfoBarSeverity.Success;
        ToastBar.IsOpen = true;

        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBar.IsOpen = false;
        };
        _toastTimer.Start();
    }
}
