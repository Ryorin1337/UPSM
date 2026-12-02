using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using UPSM.Core.Data;

namespace UPSM.App.Views;

public sealed partial class UnlockPage : Page
{
    public sealed class UnlockRowVm
    {
        public UnlockItemRow Row { get; }
        public string DisplayName => Row.DisplayName;
        public string SubLabel => Row.KeyName != Row.DisplayName ? Row.KeyName : string.Empty;
        public string CountBadge => Row.MaxCount > 1 ? $"{Row.Count} / {Row.MaxCount}" : string.Empty;
        public bool IsUnlocked => Row.IsUnlocked;
        public bool IsLockedSwitch { get; }
        public double SwitchOpacity => IsLockedSwitch ? 0.55 : 1.0;

        public UnlockRowVm(UnlockItemRow row, bool isCloudSave)
        {
            Row = row;
            IsLockedSwitch = isCloudSave && row.Category != "grade" && row.BaseCount >= row.MaxCount;
        }
    }

    private string _category = "single";
    private bool _suppressToggle;

    public UnlockPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            App.Session.StateChanged += OnSessionChanged;
            RebuildList();
        };
        Unloaded += (_, _) =>
        {
            App.Session.StateChanged -= OnSessionChanged;
        };
    }

    private void OnSessionChanged() => DispatcherQueue.TryEnqueue(RebuildList);

    private void RebuildList()
    {
        _suppressToggle = true;
        try
        {
            var ws = App.Session.Workspace;
            bool isCloud = App.Session.Status.IsCloudSave;

            void UpdateTab(ToggleButton btn, string cat, string title)
            {
                var items = ws.GetUnlockItems(cat);
                int unlocked = items.Count(i => i.IsUnlocked);
                btn.Content = $"{title} {unlocked}/{items.Count}";
            }

            UpdateTab(TabSingle, "single", "单曲");
            UpdateTab(TabCollection, "collection", "收藏品");
            UpdateTab(TabIllustration, "illustration", "曲绘");
            UpdateTab(TabAvatar, "avatar", "头像");
            UpdateTab(TabGrade, "grade", "Grade");

            bool onlyLocked = OnlyLockedToggle.IsOn;

            var list = ws.GetUnlockItems(_category)
                .Where(u => !onlyLocked || !u.IsUnlocked)
                .Select(u => new UnlockRowVm(u, isCloud))
                .ToList();

            UnlocksList.ItemsSource = list;
            EmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _suppressToggle = false;
        }
    }

    private void CategoryTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb) return;
        _category = tb.Tag?.ToString() ?? "single";
        TabSingle.IsChecked = _category == "single";
        TabCollection.IsChecked = _category == "collection";
        TabIllustration.IsChecked = _category == "illustration";
        TabAvatar.IsChecked = _category == "avatar";
        TabGrade.IsChecked = _category == "grade";
        RebuildList();
    }

    private void OnlyLockedToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) RebuildList();
    }

    private void UnlockAllButton_Click(object sender, RoutedEventArgs e)
    {
        int changed = App.Session.Workspace.UnlockAllInCategory(_category);
        App.Session.NotifyDataMutated();
        App.Session.ShowToast(changed > 0 ? $"已解锁本分类 {changed} 项" : "本分类已全部解锁");
    }

    private void UnlockSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggle) return;
        if (sender is not ToggleSwitch ts || ts.Tag is not UnlockRowVm vm) return;

        int target = ts.IsOn ? vm.Row.MaxCount : 0;
        if (!App.Session.Workspace.SetUnlock(vm.Row.Category, vm.Row.KeyName, target, out string? err))
        {
            _suppressToggle = true;
            ts.IsOn = vm.IsUnlocked;
            _suppressToggle = false;
            App.Session.ShowToast(err ?? "已解锁项不能取消", isError: true);
            return;
        }

        App.Session.NotifyDataMutated();
    }
}
