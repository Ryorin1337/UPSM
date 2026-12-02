using Microsoft.UI.Xaml.Controls;
using UPSM.Core.Data;

namespace UPSM.App.Views.Dialogs;

public sealed partial class MergeCompareDialog : ContentDialog
{
    public sealed class MergeRow
    {
        public MergeComparisonItem Item { get; }
        public string Title => Item.Title;
        public string Detail => Item.Detail;
        public bool IsSelected { get; set; }

        public MergeRow(MergeComparisonItem item)
        {
            Item = item;
            IsSelected = item.DefaultSelected;
        }
    }

    private readonly List<MergeRow> _rows;

    public MergeCompareDialog(IReadOnlyList<MergeComparisonItem> items)
    {
        InitializeComponent();
        _rows = items.Select(i => new MergeRow(i)).ToList();
        MergeList.ItemsSource = _rows;

        PrimaryButtonClick += (_, _) =>
        {
            var selected = _rows.Where(r => r.IsSelected).Select(r => r.Item).ToList();
            int count = App.Session.Workspace.ApplyMergeItems(selected);
            App.Session.NotifyDataMutated();
            App.Session.ShowToast($"已合并 {count} 项到编辑器，确认后点击同步到云端");
        };
    }
}
