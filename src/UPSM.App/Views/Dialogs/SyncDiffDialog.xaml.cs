using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using UPSM.Core.Data;

namespace UPSM.App.Views.Dialogs;

public sealed partial class SyncDiffDialog : ContentDialog
{
    public SyncDiffDialog(IReadOnlyList<PendingChangeItem> changes)
    {
        InitializeComponent();
        HeaderText.Text = $"将上传 {changes.Count} 项改动，上传前会自动拉取并备份当前云端存档。";
        ChangesList.ItemsSource = changes;

        PrimaryButtonClick += async (_, e) =>
        {
            e.Cancel = true;
            IsPrimaryButtonEnabled = false;
            IsSecondaryButtonEnabled = false;
            BusyPanel.Visibility = Visibility.Visible;
            ErrorBar.IsOpen = false;
            try
            {
                await App.Session.SyncToCloudAsync();
                Hide();
            }
            catch (Exception ex)
            {
                BusyPanel.Visibility = Visibility.Collapsed;
                IsPrimaryButtonEnabled = true;
                ErrorBar.Message = $"同步失败：{ex.Message}";
                ErrorBar.IsOpen = true;
            }
        };
    }
}
