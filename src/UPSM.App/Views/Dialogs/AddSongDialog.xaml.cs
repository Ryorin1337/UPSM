using Microsoft.UI.Xaml.Controls;
using UPSM.Core.Analytics;

namespace UPSM.App.Views.Dialogs;

public sealed partial class AddSongDialog : ContentDialog
{
    private readonly List<CatalogSongInfo> _allSongs;

    public string? AddedSongId { get; private set; }

    public AddSongDialog()
    {
        InitializeComponent();
        _allSongs = App.Session.Workspace.GetCatalogSongs().Values
            .OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        SongsList.ItemsSource = _allSongs;
        if (_allSongs.Count > 0) SongsList.SelectedIndex = 0;

        PrimaryButtonClick += (_, e) =>
        {
            if (SongsList.SelectedItem is not CatalogSongInfo selected)
            {
                e.Cancel = true;
                return;
            }
            string diff = (DiffBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "IN";
            int score = (int)Math.Clamp(ScoreBox.Value, 0, 1_000_000);
            float acc = (float)Math.Clamp(AccBox.Value, 0, 100);
            int fc = score == 1_000_000 ? 1 : 0;

            App.Session.Workspace.UpdateRecord(selected.SongId, diff, score, acc, fc);
            AddedSongId = selected.SongId;
            App.Session.NotifyDataMutated();
            App.Session.ShowToast($"已添加 {selected.Title} · {diff}");
        };
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string q = FilterBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _allSongs
            : _allSongs.Where(s =>
                s.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.Artist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.SongId.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        SongsList.ItemsSource = filtered;
        if (filtered.Count > 0) SongsList.SelectedIndex = 0;
    }
}
