using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using UPSM.App.Services;

namespace UPSM.App.Views.Dialogs;

public enum MediaPickerMode
{
    Avatar,
    Background,
}

public sealed partial class MediaPickerDialog : ContentDialog
{
    public sealed class PickerItemVm : INotifyPropertyChanged
    {
        public string Key { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public string MediaKey { get; init; } = string.Empty;
        public string Initial { get; init; } = "?";
        public Brush FallbackBrush { get; init; } = new SolidColorBrush(Microsoft.UI.Colors.SlateGray);

        private BitmapImage? _thumbnail;
        public BitmapImage? Thumbnail
        {
            get => _thumbnail;
            set
            {
                _thumbnail = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ImageVisibility));
                OnPropertyChanged(nameof(FallbackVisibility));
            }
        }

        public Visibility ImageVisibility => _thumbnail is not null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FallbackVisibility => _thumbnail is null ? Visibility.Visible : Visibility.Collapsed;

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? n = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    private readonly MediaPickerMode _mode;
    private readonly List<PickerItemVm> _allItems;
    private readonly CancellationTokenSource _loadCts = new();
    private GridView ActiveGrid => _mode == MediaPickerMode.Avatar ? AvatarGrid : BackgroundGrid;

    public string? SelectedKey { get; private set; }

    public MediaPickerDialog(MediaPickerMode mode, string? currentKey)
    {
        InitializeComponent();
        _mode = mode;

        var ws = App.Session.Workspace;
        if (mode == MediaPickerMode.Avatar)
        {
            Title = "更换头像";
            AvatarGrid.Visibility = Visibility.Visible;

            var names = ws.GetUnlockedAvatarNames();
            if (!string.IsNullOrEmpty(currentKey) && !names.Contains(currentKey, StringComparer.OrdinalIgnoreCase))
                names.Insert(0, currentKey);

            _allItems = names.Select(n => new PickerItemVm
            {
                Key = n,
                DisplayName = n,
                MediaKey = n,
                Initial = string.IsNullOrEmpty(n) ? "?" : n[..1].ToUpperInvariant(),
                FallbackBrush = MediaCacheService.GetPlaceholderBrush(n),
            }).ToList();
        }
        else
        {
            Title = "更换名片背景";
            BackgroundGrid.Visibility = Visibility.Visible;

            var entries = ws.GetUnlockedIllustrationEntries();
            if (!string.IsNullOrEmpty(currentKey) &&
                !entries.Any(e => string.Equals(e.Key, currentKey, StringComparison.OrdinalIgnoreCase)))
            {
                entries.Insert(0, ws.ResolveIllustrationEntry(currentKey));
            }

            _allItems = entries.Select(e => new PickerItemVm
            {
                Key = e.Key,
                DisplayName = e.DisplayName,
                MediaKey = e.CoverMediaKey,
                Initial = string.IsNullOrEmpty(e.DisplayName) ? "?" : e.DisplayName[..1].ToUpperInvariant(),
                FallbackBrush = MediaCacheService.GetPlaceholderBrush(e.DisplayName),
            }).ToList();
        }

        ApplyFilter(currentKey);

        PrimaryButtonClick += (_, e) =>
        {
            if (ActiveGrid.SelectedItem is not PickerItemVm sel)
            {
                e.Cancel = true;
                return;
            }
            SelectedKey = sel.Key;
        };

        Closed += (_, _) => _loadCts.Cancel();
        Loaded += (_, _) => _ = LoadThumbnailsAsync(_loadCts.Token);
    }

    private void ApplyFilter(string? preferredKey = null)
    {
        string q = SearchBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _allItems
            : _allItems.Where(i =>
                i.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Key.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        ActiveGrid.ItemsSource = filtered;
        if (_allItems.Count == 0)
        {
            EmptyText.Text = _mode == MediaPickerMode.Avatar
                ? "暂无已解锁的头像，可前往「解锁」页面解锁"
                : "暂无已解锁的曲绘，可前往「解锁」页面解锁";
            EmptyText.Visibility = Visibility.Visible;
        }
        else if (filtered.Count == 0)
        {
            EmptyText.Text = "没有匹配的项";
            EmptyText.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyText.Visibility = Visibility.Collapsed;
        }

        string? targetKey = preferredKey ?? (ActiveGrid.SelectedItem as PickerItemVm)?.Key;
        if (!string.IsNullOrEmpty(targetKey))
        {
            var match = filtered.FirstOrDefault(i => string.Equals(i.Key, targetKey, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                ActiveGrid.SelectedItem = match;
                ActiveGrid.ScrollIntoView(match);
                return;
            }
        }
        if (filtered.Count > 0) ActiveGrid.SelectedIndex = 0;
    }

    private async Task LoadThumbnailsAsync(CancellationToken ct)
    {
        foreach (var item in _allItems)
        {
            if (ct.IsCancellationRequested) return;

            Microsoft.UI.Xaml.Media.Imaging.BitmapImage? img;
            if (_mode == MediaPickerMode.Avatar)
            {
                img = await App.Session.MediaCache.GetImageAsync(item.MediaKey, "avatar");
            }
            else
            {
                img = await App.Session.MediaCache.GetImageAsync(item.MediaKey, "cover_full")
                   ?? await App.Session.MediaCache.GetImageAsync(item.MediaKey, "cover_thumb")
                   ?? await App.Session.MediaCache.GetImageAsync(item.Key, "cover_full")
                   ?? await App.Session.MediaCache.GetImageAsync(item.Key, "cover_thumb");
            }

            if (ct.IsCancellationRequested) return;
            if (img is not null) item.Thumbnail = img;
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void Grid_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (ActiveGrid.SelectedItem is PickerItemVm sel)
        {
            SelectedKey = sel.Key;
            Hide();
        }
    }
}
