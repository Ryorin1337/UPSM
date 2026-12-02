using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace UPSM.App.Views.Dialogs;

public sealed partial class BatchEditDialog : ContentDialog
{
    public BatchEditDialog(IReadOnlyCollection<string> filteredSongIds)
    {
        InitializeComponent();
        if (filteredSongIds.Count == 0)
            ((ComboBoxItem)ScopeBox.Items[1]).IsEnabled = false;

        PrimaryButtonClick += (_, _) =>
        {
            string scope = ((ComboBoxItem)ScopeBox.SelectedItem).Tag?.ToString() ?? "all";
            string diff = ((ComboBoxItem)DiffBox.SelectedItem).Tag?.ToString() ?? "ALL";
            string preset = ((ComboBoxItem)PresetBox.SelectedItem).Tag?.ToString() ?? "phi";

            int? cScore = null;
            float? cAcc = null;
            int? cFc = null;
            if (preset == "custom")
            {
                preset = "phi";
                cScore = (int)Math.Clamp(CustomScoreBox.Value, 0, 1_000_000);
                cAcc = (float)Math.Clamp(CustomAccBox.Value, 0, 100);
                cFc = (CustomFcBox.IsChecked == true || cScore == 1_000_000) ? 1 : 0;
            }

            IReadOnlyCollection<string>? targetIds = scope == "filtered" ? filteredSongIds : null;
            int count = App.Session.Workspace.BatchUpdateRecords(diff, preset, cScore, cAcc, cFc, targetIds);
            App.Session.NotifyDataMutated();
            App.Session.ShowToast($"批量修改完成，共更新 {count} 张谱面记录");
        };
    }

    private void PresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CustomGrid is null) return;
        string tag = (PresetBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "phi";
        CustomGrid.Visibility = tag == "custom" ? Visibility.Visible : Visibility.Collapsed;
    }
}
