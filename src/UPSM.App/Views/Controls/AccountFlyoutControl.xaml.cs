using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using UPSM.App.Services;
using UPSM.App.Views.Dialogs;
using UPSM.Core.Analytics;
using UPSM.Core.Data;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace UPSM.App.Views.Controls;

public sealed partial class AccountFlyoutControl : UserControl
{
    public sealed record SnapshotRow(long Id, string TimeDisplay, string Detail);

    private bool _loading;
    private bool _dialogOpen;

    public event Action? RequestCloseFlyout;

    public AccountFlyoutControl()
    {
        InitializeComponent();
    }

    public async void BindFromSession()
    {
        _loading = true;
        try
        {
            var ws = App.Session.Workspace;
            var status = App.Session.Status;
            var acct = App.Session.CurrentAccount;
            var catalog = App.Session.Catalog;
            var user = ws.GetCurrentUserProfile();
            var settings = ws.GetCurrentSettings();
            var gp = ws.GetCurrentGameProgress();
            var recs = ws.GetCurrentRecords();
            double rks = RksAnalyzer.ComputePlayerRks(recs, ws.GetDiffMap());

            NicknameText.Text = acct?.Nickname ?? "未登录";
            AvatarInitialText.Text = string.IsNullOrEmpty(NicknameText.Text) ? "?" : NicknameText.Text[..1];
            string intro = (user.SelfIntro ?? string.Empty).Trim();
            SelfIntroText.Text = string.IsNullOrEmpty(intro) ? "点击编辑个性签名…" : intro;
            ShowIdToggle.IsOn = user.ShowPlayerId != 0;

            var avImg = await App.Session.MediaCache.GetImageAsync(user.Avatar, "avatar");
            AvatarBrush.ImageSource = avImg;
            AvatarImageEllipse.Visibility = avImg is not null ? Visibility.Visible : Visibility.Collapsed;
            AvatarInitialText.Visibility = avImg is not null ? Visibility.Collapsed : Visibility.Visible;

            NamecardBgBrush.ImageSource = await App.Session.MediaCache.GetBlurredBackgroundAsync(user.Background);

            StatRksText.Text = $"{rks:F4}";
            int rank = gp?.ChallengeModeRank ?? (App.Session.SelectedRemoteSave?.ParsedSummary.Challenge ?? 0);
            StatChallengeText.Text = FormatChallengeRank(rank);
            StatSongsText.Text = $"{recs.Count} 首";

            int pending = status.PendingChangeCount;
            DiscardChangesButton.Visibility = (acct is not null && pending > 0)
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (acct is null)
            {
                SyncDot.Fill = (Brush)Application.Current.Resources["WarnAmberBrush"];
                SyncTitleText.Text = "未登录";
                SyncSubText.Text = "登录后可读取并同步 TapTap 云存档";
                SyncActionButton.Content = "登录";
                SyncActionButton.Style = Application.Current.Resources["AccentButtonStyle"] as Style;
            }
            else if (pending > 0)
            {
                SyncDot.Fill = (Brush)Application.Current.Resources["WarnAmberBrush"];
                SyncTitleText.Text = $"{pending} 项未同步";
                SyncSubText.Text = "上传前会自动备份云存档";
                SyncActionButton.Content = "同步到云端";
                SyncActionButton.Style = Application.Current.Resources["AccentButtonStyle"] as Style;
            }
            else
            {
                SyncDot.Fill = (Brush)Application.Current.Resources["OkGreenBrush"];
                SyncTitleText.Text = "已同步";
                SyncSubText.Text = "云端与编辑器一致";
                SyncActionButton.Content = "从云端刷新";
                SyncActionButton.Style = Application.Current.Resources["DefaultButtonStyle"] as Style;
            }

            CatalogButton.Content = catalog.HasCatalog ? $"更新曲库 · {catalog.TotalSongs} 首" : "导入曲库（必需）";
            VersionText.Text = $"当前版本 {AppSession.CurrentVersionDisplay}";
            AutoUpdateToggle.IsOn = ws.GetAutoCheckUpdates();

            // Game settings
            DeviceNameBox.Text = settings.DeviceName;
            ChordToggle.IsOn = settings.ChordSupport != 0;
            FcApToggle.IsOn = settings.FcApIndicator != 0;
            HitSoundToggle.IsOn = settings.EnableHitSound != 0;
            LowResToggle.IsOn = settings.LowResolutionMode != 0;

            BrightSlider.Value = settings.Bright;
            MusicVolSlider.Value = settings.MusicVolume;
            EffectVolSlider.Value = settings.EffectVolume;
            HitVolSlider.Value = settings.HitSoundVolume;
            NoteScaleBox.Value = settings.NoteScale;
            OffsetBox.Value = settings.SoundOffset;

            SnapshotsRepeater.ItemsSource = ws.ListSnapshots(12).Select(s =>
            {
                string t = DateTime.TryParse(s.CreatedAt, out var dt) ? dt.ToLocalTime().ToString("MM/dd HH:mm") : s.CreatedAt;
                return new SnapshotRow(s.Id, t, $"RKS {s.Rks:F4} · {s.Note}");
            }).ToList();

            AuthButton.Content = acct is not null ? "退出登录" : "登录 TapTap";
        }
        finally
        {
            _loading = false;
        }
    }

    private static string FormatChallengeRank(int rank)
    {
        if (rank <= 0) return "无";
        int tier = rank / 100;
        int lv = rank % 100;
        string name = tier switch
        {
            5 => "彩色",
            4 => "金色",
            3 => "橙色",
            2 => "蓝色",
            1 => "绿色",
            _ => $"档位{tier}",
        };
        return $"{name} {lv}";
    }

    private void SaveSettingsFromUi()
    {
        if (_loading) return;
        var ws = App.Session.Workspace;

        var s = ws.GetCurrentSettings();
        s.DeviceName = DeviceNameBox.Text;
        s.ChordSupport = ChordToggle.IsOn ? 1 : 0;
        s.FcApIndicator = FcApToggle.IsOn ? 1 : 0;
        s.EnableHitSound = HitSoundToggle.IsOn ? 1 : 0;
        s.LowResolutionMode = LowResToggle.IsOn ? 1 : 0;
        s.Bright = (float)BrightSlider.Value;
        s.MusicVolume = (float)MusicVolSlider.Value;
        s.EffectVolume = (float)EffectVolSlider.Value;
        s.HitSoundVolume = (float)HitVolSlider.Value;
        s.NoteScale = (float)NoteScaleBox.Value;
        s.SoundOffset = (float)OffsetBox.Value;
        ws.UpdateSettings(s);

        App.Session.NotifyDataMutated();
    }

    private void SettingsField_Changed(object sender, RoutedEventArgs e) => SaveSettingsFromUi();
    private void SettingsToggle_Toggled(object sender, RoutedEventArgs e) => SaveSettingsFromUi();
    private void Slider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e) => SaveSettingsFromUi();
    private void NumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) => SaveSettingsFromUi();

    private void DefocusInput()
    {
        FocusSink.IsTabStop = true;
        FocusSink.Focus(FocusState.Programmatic);
    }

    private void FocusSink_LostFocus(object sender, RoutedEventArgs e)
    {
        FocusSink.IsTabStop = false;
    }

    private void SettingsInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            SaveSettingsFromUi();
            DefocusInput();
        }
    }

    private void SettingsNumber_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                DefocusInput();
                SaveSettingsFromUi();
            });
        }
    }

    private async void PickAvatar_Click(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen || App.MainWindowInstance is null) return;
        _dialogOpen = true;
        try
        {
            var user = App.Session.Workspace.GetCurrentUserProfile();
            var dlg = new MediaPickerDialog(MediaPickerMode.Avatar, user.Avatar)
            {
                XamlRoot = App.MainWindowInstance.Content.XamlRoot,
            };
            await dlg.ShowAsync();
            if (!string.IsNullOrEmpty(dlg.SelectedKey))
            {
                user.Avatar = dlg.SelectedKey;
                App.Session.Workspace.UpdateUserProfile(user);
                App.Session.NotifyDataMutated();
                BindFromSession();
                App.Session.ShowToast($"头像已更换为 {dlg.SelectedKey}");
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async void PickBackground_Click(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen || App.MainWindowInstance is null) return;
        _dialogOpen = true;
        try
        {
            var user = App.Session.Workspace.GetCurrentUserProfile();
            var dlg = new MediaPickerDialog(MediaPickerMode.Background, user.Background)
            {
                XamlRoot = App.MainWindowInstance.Content.XamlRoot,
            };
            await dlg.ShowAsync();
            if (!string.IsNullOrEmpty(dlg.SelectedKey))
            {
                user.Background = dlg.SelectedKey;
                App.Session.Workspace.UpdateUserProfile(user);
                App.Session.NotifyDataMutated();
                BindFromSession();
                App.Session.ShowToast("名片背景已更换");
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async void EditNickname_Click(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen || App.MainWindowInstance is null) return;
        if (App.Session.CurrentAccount is null)
        {
            App.Session.OpenLogin();
            return;
        }
        _dialogOpen = true;
        try
        {
            var input = new TextBox
            {
                Text = App.Session.CurrentAccount.Nickname,
                PlaceholderText = "输入新昵称",
                MaxLength = 32,
            };
            input.SelectAll();
            var dlg = new ContentDialog
            {
                Title = "修改名字",
                Content = input,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                PrimaryButtonText = "保存",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = App.MainWindowInstance.Content.XamlRoot,
            };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

            await App.Session.UpdateNicknameAsync(input.Text);
            BindFromSession();
        }
        catch (Exception ex)
        {
            App.Session.ShowToast($"修改名字失败：{ex.Message}", isError: true);
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async void EditSelfIntro_Click(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen || App.MainWindowInstance is null) return;
        _dialogOpen = true;
        try
        {
            var user = App.Session.Workspace.GetCurrentUserProfile();
            var input = new TextBox
            {
                Text = user.SelfIntro,
                PlaceholderText = "输入个性签名",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Height = 88,
            };
            var dlg = new ContentDialog
            {
                Title = "修改个性签名",
                Content = input,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                PrimaryButtonText = "保存",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = App.MainWindowInstance.Content.XamlRoot,
            };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

            user.SelfIntro = input.Text.Trim();
            App.Session.Workspace.UpdateUserProfile(user);
            App.Session.NotifyDataMutated();
            BindFromSession();
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private void ShowIdToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var user = App.Session.Workspace.GetCurrentUserProfile();
        user.ShowPlayerId = ShowIdToggle.IsOn ? 1 : 0;
        App.Session.Workspace.UpdateUserProfile(user);
        App.Session.NotifyDataMutated();
    }

    private async void SyncActionButton_Click(object sender, RoutedEventArgs e)
    {
        RequestCloseFlyout?.Invoke();
        if (App.Session.CurrentAccount is null)
        {
            App.Session.OpenLogin();
            return;
        }
        var changes = App.Session.Workspace.GetPendingChanges();
        if (changes.Count > 0)
        {
            var dlg = new SyncDiffDialog(changes) { XamlRoot = App.MainWindowInstance!.Content.XamlRoot };
            await dlg.ShowAsync();
        }
        else
        {
            try
            {
                await App.Session.RefreshFromCloudAsync();
            }
            catch (Exception ex)
            {
                App.Session.ShowToast($"刷新失败：{ex.Message}", isError: true);
            }
        }
    }

    private async void DiscardChangesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen || App.MainWindowInstance is null) return;
        int pending = App.Session.Status.PendingChangeCount;
        if (pending <= 0) return;

        RequestCloseFlyout?.Invoke();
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
                XamlRoot = App.MainWindowInstance.Content.XamlRoot,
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

    private void CatalogButton_Click(object sender, RoutedEventArgs e)
    {
        RequestCloseFlyout?.Invoke();
        App.Session.OpenImportWizard();
    }

    private async void ImportCompareButton_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".save");
        picker.FileTypeFilter.Add(".xml");
        picker.FileTypeFilter.Add(".json");
        if (App.MainWindowInstance is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));

        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        RequestCloseFlyout?.Invoke();
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(file.Path);
            var diffs = App.Session.Workspace.CompareExternalSave(bytes, file.Name);
            if (diffs.Count == 0)
            {
                App.Session.ShowToast("没有发现比当前更高的成绩或新解锁项");
                return;
            }
            var dlg = new MergeCompareDialog(diffs) { XamlRoot = App.MainWindowInstance!.Content.XamlRoot };
            await dlg.ShowAsync();
        }
        catch (Exception ex)
        {
            App.Session.ShowToast($"对比失败：{ex.Message}", isError: true);
        }
    }

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        string kind = (sender as FrameworkElement)?.Tag?.ToString() ?? "save";
        var picker = new FileSavePicker();
        if (kind == "save")
        {
            picker.FileTypeChoices.Add("Phigros 云存档", new[] { ".save" });
            picker.SuggestedFileName = "com.PigeonGames.Phigros";
        }
        else if (kind == "xml")
        {
            picker.FileTypeChoices.Add("XML 存档", new[] { ".xml" });
            picker.SuggestedFileName = "com.PigeonGames.Phigros.v2.playerprefs";
        }
        else
        {
            picker.FileTypeChoices.Add("JSON 存档", new[] { ".json" });
            picker.SuggestedFileName = "phigros_decrypted_save";
        }

        if (App.MainWindowInstance is not null)
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));

        var file = await picker.PickSaveFileAsync();
        if (file is null) return;

        try
        {
            if (kind == "save")
                await File.WriteAllBytesAsync(file.Path, App.Session.Workspace.ExportCurrentAsSaveBytes());
            else if (kind == "xml")
                await File.WriteAllBytesAsync(file.Path, App.Session.Workspace.ExportCurrentAsXmlBytes());
            else
                await File.WriteAllTextAsync(file.Path, App.Session.Workspace.ExportCurrentAsJsonString());

            App.Session.ShowToast($"已导出到 {file.Name}");
        }
        catch (Exception ex)
        {
            App.Session.ShowToast($"导出失败：{ex.Message}", isError: true);
        }
    }

    private async void RestoreSnapshotButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not long id) return;
        RequestCloseFlyout?.Invoke();

        var confirm = new ContentDialog
        {
            Title = "恢复这份备份？",
            Content = "当前编辑器内容会被替换，云端不会改变，直到你再次同步。",
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            PrimaryButtonText = "恢复",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = App.MainWindowInstance!.Content.XamlRoot,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        try
        {
            App.Session.Workspace.RestoreSnapshotToWorking(id);
            App.Session.NotifyDataMutated();
            App.Session.ShowToast("已恢复到编辑器，确认后点击【同步到云端】");
        }
        catch (Exception ex)
        {
            App.Session.ShowToast($"恢复失败：{ex.Message}", isError: true);
        }
    }

    private async void DeleteSnapshotButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el || el.Tag is not long id) return;
        RequestCloseFlyout?.Invoke();

        var confirm = new ContentDialog
        {
            Title = "删除这份历史备份？",
            Content = "删除后无法找回，不会影响当前存档或云端数据。",
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = App.MainWindowInstance!.Content.XamlRoot,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        try
        {
            if (App.Session.Workspace.DeleteSnapshot(id))
            {
                BindFromSession();
                App.Session.ShowToast("已删除历史备份");
            }
        }
        catch (Exception ex)
        {
            App.Session.ShowToast($"删除失败：{ex.Message}", isError: true);
        }
    }

    private async void AuthButton_Click(object sender, RoutedEventArgs e)
    {
        RequestCloseFlyout?.Invoke();
        if (App.Session.CurrentAccount is null)
        {
            App.Session.OpenLogin();
            return;
        }

        var confirm = new ContentDialog
        {
            Title = "退出登录？",
            Content = "退出后将清除已登录的存档数据，下次需要重新扫码登录 TapTap（已导入的曲库会保留）。",
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            PrimaryButtonText = "退出",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = App.MainWindowInstance!.Content.XamlRoot,
        };
        if (await confirm.ShowAsync() == ContentDialogResult.Primary)
        {
            App.Session.Logout();
        }
    }

    private void AutoUpdateToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Session.Workspace.SetAutoCheckUpdates(AutoUpdateToggle.IsOn);
    }

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen || App.MainWindowInstance is null) return;
        CheckUpdateButton.IsEnabled = false;
        CheckUpdateButton.Content = "检查中…";
        try
        {
            var result = await App.Session.Updater.CheckForUpdateAsync(AppSession.CurrentAppVersion);
            if (result.HasUpdate)
            {
                RequestCloseFlyout?.Invoke();
                _dialogOpen = true;
                try
                {
                    var dlg = new UpdateDialog(result)
                    {
                        XamlRoot = App.MainWindowInstance.Content.XamlRoot,
                    };
                    await dlg.ShowAsync();
                }
                finally
                {
                    _dialogOpen = false;
                }
            }
            else
            {
                App.Session.ShowToast($"当前已是最新版本 ({AppSession.CurrentVersionDisplay})");
            }
        }
        catch (Exception ex)
        {
            App.Session.ShowToast($"检查更新失败：{ex.Message}", isError: true);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
            CheckUpdateButton.Content = "检查更新";
        }
    }
}
