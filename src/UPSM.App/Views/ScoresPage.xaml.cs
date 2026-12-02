using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using UPSM.App.Services;
using UPSM.App.Views.Dialogs;
using UPSM.Core.Analytics;
using UPSM.Core.Binary;
using Windows.System;

namespace UPSM.App.Views;

public sealed partial class ScoresPage : Page
{
    public sealed class DiffPillVm
    {
        public string Label { get; init; } = string.Empty;
        public Brush PillBackground { get; init; } = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        public Brush PillBorder { get; init; } = new SolidColorBrush(Microsoft.UI.Colors.Gray);
        public Brush PillForeground { get; init; } = new SolidColorBrush(Microsoft.UI.Colors.White);
        public double PillOpacity { get; init; } = 1.0;
    }

    public sealed class DiffEditorVm : INotifyPropertyChanged
    {
        public ScoreRowVm? ParentRow { get; set; }
        public string SongId { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Diff { get; init; } = string.Empty;
        public double Constant { get; init; }
        public string DiffLabel => Constant > 0 ? $"{Diff} {Constant:F1}" : Diff;
        public Brush PillBackground => GetDiffBrush(Diff);

        public bool LastHasRecord { get; set; }
        public int LastScore { get; set; }
        public float LastAcc { get; set; }
        public int LastFc { get; set; }

        private double _editScore;
        public double EditScore
        {
            get => _editScore;
            set { _editScore = value; OnPropertyChanged(); }
        }

        private double _editAcc;
        public double EditAcc
        {
            get => _editAcc;
            set { _editAcc = value; OnPropertyChanged(); }
        }

        public bool HasRecord { get; set; }
        public int Fc { get; set; }
        public string GradeText => HasRecord ? RksAnalyzer.CalculateShortGrade((int)EditScore) : string.Empty;
        public Brush GradeBrush => GetGradeBrush(GradeText);
        public string RksText => Constant > 0 && HasRecord
            ? RksAnalyzer.SingleChartRks(EditAcc, Constant).ToString("F4")
            : "—";

        public event PropertyChangedEventHandler? PropertyChanged;
        public void NotifyAll()
        {
            OnPropertyChanged(nameof(GradeText));
            OnPropertyChanged(nameof(GradeBrush));
            OnPropertyChanged(nameof(RksText));
        }
        private void OnPropertyChanged([CallerMemberName] string? n = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    public sealed class ScoreRowVm : INotifyPropertyChanged
    {
        public string RowKey { get; init; } = string.Empty;
        public string SongId { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Artist { get; init; } = string.Empty;
        public bool IsChartRow { get; init; }
        public string? ChartDiff { get; init; }
        public double ChartConstant { get; init; }
        public Brush FallbackBrush { get; init; } = new SolidColorBrush(Microsoft.UI.Colors.SlateGray);
        public List<DiffEditorVm> DiffEditors { get; init; } = new();

        public bool LastHasRecord { get; set; }
        public int LastScore { get; set; }
        public float LastAcc { get; set; }
        public int LastFc { get; set; }
        public int ChartFc { get; set; }

        private List<DiffPillVm> _pills = new();
        public List<DiffPillVm> Pills
        {
            get => _pills;
            set { _pills = value; OnPropertyChanged(); }
        }

        private string _scoreDisplay = string.Empty;
        public string ScoreDisplay
        {
            get => _scoreDisplay;
            set { _scoreDisplay = value; OnPropertyChanged(); }
        }

        private string _accDisplay = string.Empty;
        public string AccDisplay
        {
            get => _accDisplay;
            set { _accDisplay = value; OnPropertyChanged(); }
        }

        private string _gradeText = string.Empty;
        public string GradeText
        {
            get => _gradeText;
            set { _gradeText = value; OnPropertyChanged(); OnPropertyChanged(nameof(GradeBrush)); }
        }
        public Brush GradeBrush => GetGradeBrush(GradeText);

        private string _rksDisplay = "—";
        public string RksDisplay
        {
            get => _rksDisplay;
            set { _rksDisplay = value; OnPropertyChanged(); }
        }

        private string _rksSubDisplay = string.Empty;
        public string RksSubDisplay
        {
            get => _rksSubDisplay;
            set { _rksSubDisplay = value; OnPropertyChanged(); }
        }

        private BitmapImage? _thumbImage;
        public BitmapImage? ThumbImage
        {
            get => _thumbImage;
            set { _thumbImage = value; OnPropertyChanged(); }
        }

        private BitmapImage? _fullCoverImage;
        public BitmapImage? FullCoverImage
        {
            get => _fullCoverImage;
            set { _fullCoverImage = value; OnPropertyChanged(); }
        }

        private bool _isExpanded;
        public bool IsExpanded
        {
            get => _isExpanded;
            set { _isExpanded = value; OnPropertyChanged(); }
        }

        private double _editScore;
        public double EditScore
        {
            get => _editScore;
            set { _editScore = value; OnPropertyChanged(); }
        }

        private double _editAcc;
        public double EditAcc
        {
            get => _editAcc;
            set { _editAcc = value; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? n = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    private string _viewMode = "song";
    private string _filter = "all";
    private string _sort = "n";
    private readonly HashSet<string> _expandedKeys = new(StringComparer.Ordinal);
    private List<string> _currentFilteredSongIds = new();
    private bool _isBuilding;
    private bool _isUpdatingVm;
    private bool _suppressSortChanged;
    private int _pendingSelfNotifications;
    private CancellationTokenSource? _imgLoadCts;

    public ScoresPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            App.Session.StateChanged += OnSessionChanged;
            RebuildList();
        };
        Unloaded += (_, _) =>
        {
            _imgLoadCts?.Cancel();
            App.Session.StateChanged -= OnSessionChanged;
        };
    }

    private void OnSessionChanged()
    {
        if (_pendingSelfNotifications > 0)
        {
            Interlocked.Decrement(ref _pendingSelfNotifications);
            return;
        }
        DispatcherQueue.TryEnqueue(RebuildList);
    }

    private void RefreshHeroStats()
    {
        var ws = App.Session.Workspace;
        var diffMap = ws.GetDiffMap();
        var currentRecs = ws.GetCurrentRecords();
        var baseRecs = ws.GetBaseRecords();

        double curRks = RksAnalyzer.ComputePlayerRks(currentRecs, diffMap);
        double baseRks = RksAnalyzer.ComputePlayerRks(baseRecs, diffMap);
        double dl = curRks - baseRks;

        HeroRksText.Text = curRks.ToString("F4");
        HeroDeltaText.Text = Math.Abs(dl) >= 0.00005 ? $"{(dl > 0 ? "+" : "")}{dl:F4}" : string.Empty;

        int phiCount = currentRecs.Values.SelectMany(d => d.Values).Count(r => r.Score == 1_000_000);
        HeroStatsLine1.Text = $"已记录 {currentRecs.Count} 首 · φ {phiCount}";
    }

    private void RebuildList()
    {
        if (_isBuilding) return;
        _isBuilding = true;
        try
        {
            var ws = App.Session.Workspace;
            var status = App.Session.Status;
            if (!status.HasLoadedSave)
            {
                ScoresList.ItemsSource = null;
                EmptyStateText.Text = "请先登录 TapTap 账号以载入云存档";
                EmptyStateText.Visibility = Visibility.Visible;
                HeroRksText.Text = "0.0000";
                HeroDeltaText.Text = string.Empty;
                return;
            }

            var catalog = ws.GetCatalogSongs();
            var diffMap = ws.GetDiffMap();
            var currentRecs = ws.GetCurrentRecords();
            var baseRecs = ws.GetBaseRecords();

            double curRks = RksAnalyzer.ComputePlayerRks(currentRecs, diffMap);
            double baseRks = RksAnalyzer.ComputePlayerRks(baseRecs, diffMap);
            double dl = curRks - baseRks;

            HeroRksText.Text = curRks.ToString("F4");
            HeroDeltaText.Text = Math.Abs(dl) >= 0.00005 ? $"{(dl > 0 ? "+" : "")}{dl:F4}" : string.Empty;

            int phiCount = currentRecs.Values.SelectMany(d => d.Values).Count(r => r.Score == 1_000_000);
            int totalCharts = catalog.Values.Sum(s => s.Difficulties.Count);
            HeroStatsLine1.Text = $"已记录 {currentRecs.Count} 首 · φ {phiCount}";
            HeroStatsLine2.Text = $"曲库 {catalog.Count} 首 · 共 {totalCharts} 张谱面";

            var allSongIds = catalog.Keys.Concat(currentRecs.Keys).Distinct(StringComparer.Ordinal).ToList();

            bool MatchesFilter(ChartScoreRecord? rec)
            {
                if (_filter == "all") return true;
                if (rec is null) return false;
                if (_filter == "ap") return rec.Score == 1_000_000;
                if (_filter == "fc") return rec.Fc != 0 && rec.Score < 1_000_000;
                return true;
            }

            var rows = new List<(ScoreRowVm Vm, double SortRks, double SortLv)>();

            if (_viewMode == "song")
            {
                foreach (string sid in allSongIds)
                {
                    catalog.TryGetValue(sid, out var meta);
                    currentRecs.TryGetValue(sid, out var songRecs);
                    var (fbTitle, fbArtist) = RksAnalyzer.ParseSongId(sid);
                    string title = meta?.Title ?? fbTitle;
                    string artist = meta?.Artist ?? fbArtist;

                    var availDiffs = meta?.AvailableDiffs ?? (songRecs?.Keys.ToList() ?? new List<string> { "EZ", "HD", "IN" });
                    if (_filter != "all" && !availDiffs.Any(d => songRecs is not null && songRecs.TryGetValue(d, out var r) && MatchesFilter(r)))
                        continue;

                    var pills = new List<DiffPillVm>();
                    var editors = new List<DiffEditorVm>();
                    double bestRks = 0;
                    double bestLv = 0;

                    foreach (string d in availDiffs)
                    {
                        double constant = meta is not null && meta.Difficulties.TryGetValue(d, out double c) ? c : 0.0;
                        bestLv = Math.Max(bestLv, constant);
                        ChartScoreRecord? rec = songRecs is not null && songRecs.TryGetValue(d, out var r) ? r : null;
                        double chartRks = rec is not null ? RksAnalyzer.SingleChartRks(rec.Acc, constant) : 0.0;
                        bestRks = Math.Max(bestRks, chartRks);

                        string statusTag = rec is null ? "—"
                            : rec.Score >= 1_000_000 ? "AP"
                            : rec.Fc != 0 ? "FC"
                            : RksAnalyzer.CalculateShortGrade(rec.Score);
                        string lvPart = constant > 0 ? $" {constant:F1}" : string.Empty;
                        pills.Add(MakePill(d, $"{d}{lvPart} {statusTag}", rec is not null));

                        editors.Add(new DiffEditorVm
                        {
                            SongId = sid,
                            Title = title,
                            Diff = d,
                            Constant = constant,
                            EditScore = rec?.Score ?? double.NaN,
                            EditAcc = rec is not null ? Math.Round(rec.Acc, 2) : double.NaN,
                            HasRecord = rec is not null,
                            Fc = rec?.Fc ?? 0,
                            LastHasRecord = rec is not null,
                            LastScore = rec?.Score ?? 0,
                            LastAcc = rec is not null ? (float)Math.Round(rec.Acc, 2) : 0f,
                            LastFc = rec?.Fc ?? 0,
                        });
                    }

                    string rowKey = "S:" + sid;
                    var vm = new ScoreRowVm
                    {
                        RowKey = rowKey,
                        SongId = sid,
                        Title = title,
                        Artist = artist,
                        IsChartRow = false,
                        FallbackBrush = MediaCacheService.GetPlaceholderBrush(title),
                        ThumbImage = App.Session.MediaCache.TryGetCached(sid, "cover_thumb"),
                        Pills = pills,
                        DiffEditors = editors,
                        RksDisplay = bestRks > 0 || catalog.Count > 0 ? bestRks.ToString("F4") : "—",
                        RksSubDisplay = "最高谱面",
                        IsExpanded = _expandedKeys.Contains(rowKey),
                    };
                    foreach (var ed in editors) ed.ParentRow = vm;
                    rows.Add((vm, bestRks, bestLv));
                }
            }
            else
            {
                foreach (string sid in allSongIds)
                {
                    catalog.TryGetValue(sid, out var meta);
                    if (!currentRecs.TryGetValue(sid, out var songRecs)) continue;
                    var (fbTitle, fbArtist) = RksAnalyzer.ParseSongId(sid);
                    string title = meta?.Title ?? fbTitle;
                    string artist = meta?.Artist ?? fbArtist;

                    foreach (var (d, rec) in songRecs)
                    {
                        if (!MatchesFilter(rec)) continue;
                        double constant = meta is not null && meta.Difficulties.TryGetValue(d, out double c) ? c : 0.0;
                        double chartRks = RksAnalyzer.SingleChartRks(rec.Acc, constant);
                        string st = rec.Score >= 1_000_000 ? " AP" : (rec.Fc != 0 ? " FC" : string.Empty);
                        string lvPart = constant > 0 ? $" {constant:F1}" : string.Empty;
                        string rowKey = $"C:{sid}:{d}";

                        var vm = new ScoreRowVm
                        {
                            RowKey = rowKey,
                            SongId = sid,
                            Title = title,
                            Artist = artist,
                            IsChartRow = true,
                            ChartDiff = d,
                            ChartConstant = constant,
                            FallbackBrush = MediaCacheService.GetPlaceholderBrush(title),
                            ThumbImage = App.Session.MediaCache.TryGetCached(sid, "cover_thumb"),
                            FullCoverImage = _expandedKeys.Contains(rowKey) ? App.Session.MediaCache.TryGetCached(sid, "cover_full") : null,
                            Pills = new List<DiffPillVm> { MakePill(d, $"{d}{lvPart}{st}", true) },
                            ScoreDisplay = rec.Score.ToString("N0"),
                            AccDisplay = $"{rec.Acc:F2}%",
                            GradeText = RksAnalyzer.CalculateShortGrade(rec.Score),
                            RksDisplay = constant > 0 ? chartRks.ToString("F4") : "—",
                            RksSubDisplay = $"{d}{lvPart}",
                            EditScore = rec.Score,
                            EditAcc = Math.Round(rec.Acc, 2),
                            ChartFc = rec.Fc,
                            LastHasRecord = true,
                            LastScore = rec.Score,
                            LastAcc = (float)Math.Round(rec.Acc, 2),
                            LastFc = rec.Fc,
                            IsExpanded = _expandedKeys.Contains(rowKey),
                        };
                        rows.Add((vm, chartRks, constant));
                    }
                }
            }

            IOrderedEnumerable<(ScoreRowVm Vm, double SortRks, double SortLv)> sorted = _sort switch
            {
                "n" => rows.OrderBy(r => r.Vm.Title, StringComparer.OrdinalIgnoreCase),
                "lv" => rows.OrderByDescending(r => r.SortLv).ThenBy(r => r.Vm.Title, StringComparer.OrdinalIgnoreCase),
                _ => rows.OrderByDescending(r => r.SortRks).ThenBy(r => r.Vm.Title, StringComparer.OrdinalIgnoreCase),
            };

            var finalVms = sorted.Select(x => x.Vm).ToList();
            _currentFilteredSongIds = finalVms.Select(v => v.SongId).Distinct(StringComparer.Ordinal).ToList();

            ScoresList.ItemsSource = finalVms;
            EmptyStateText.Visibility = finalVms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyStateText.Text = "没有符合条件的曲目";

            _imgLoadCts?.Cancel();
            _imgLoadCts = new CancellationTokenSource();
            _ = LoadVisibleImagesAsync(finalVms, _imgLoadCts.Token);
        }
        finally
        {
            _isBuilding = false;
        }
    }

    private async Task LoadVisibleImagesAsync(List<ScoreRowVm> items, CancellationToken ct)
    {
        foreach (var item in items)
        {
            if (ct.IsCancellationRequested) return;
            if (item.ThumbImage is null)
            {
                var thumb = await App.Session.MediaCache.GetImageAsync(item.SongId, "cover_thumb");
                if (ct.IsCancellationRequested) return;
                if (thumb is not null) item.ThumbImage = thumb;
            }
            if (item.IsChartRow && item.IsExpanded && item.FullCoverImage is null)
            {
                var full = await App.Session.MediaCache.GetImageAsync(item.SongId, "cover_full");
                if (ct.IsCancellationRequested) return;
                if (full is not null) item.FullCoverImage = full;
            }
        }
    }

    private static DiffPillVm MakePill(string diff, string label, bool active)
    {
        Brush diffBrush = GetDiffBrush(diff);
        if (active)
        {
            return new DiffPillVm
            {
                Label = label,
                PillBackground = diffBrush,
                PillBorder = diffBrush,
                PillForeground = new SolidColorBrush(Microsoft.UI.Colors.White),
                PillOpacity = 1.0,
            };
        }

        var borderBrush = Application.Current.Resources["CardStrokeColorDefaultBrush"] as Brush
            ?? new SolidColorBrush(Microsoft.UI.Colors.Gray);
        var fgBrush = Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush
            ?? new SolidColorBrush(Microsoft.UI.Colors.Gray);
        return new DiffPillVm
        {
            Label = label,
            PillBackground = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            PillBorder = borderBrush,
            PillForeground = fgBrush,
            PillOpacity = 0.65,
        };
    }

    private static Brush GetDiffBrush(string diff)
    {
        string key = diff switch
        {
            "EZ" => "DiffEzBrush",
            "HD" => "DiffHdBrush",
            "IN" => "DiffInBrush",
            _ => "DiffAtBrush",
        };
        return Application.Current.Resources[key] as Brush ?? new SolidColorBrush(Microsoft.UI.Colors.SlateGray);
    }

    private static Brush GetGradeBrush(string grade)
    {
        if (grade == "φ") return Application.Current.Resources["PhiGoldBrush"] as Brush ?? new SolidColorBrush(Microsoft.UI.Colors.Gold);
        if (grade == "V") return Application.Current.Resources["DiffHdBrush"] as Brush ?? new SolidColorBrush(Microsoft.UI.Colors.DodgerBlue);
        return Application.Current.Resources["TextFillColorSecondaryBrush"] as Brush ?? new SolidColorBrush(Microsoft.UI.Colors.Gray);
    }

    private async void RowExpander_Expanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (sender.Tag is not ScoreRowVm vm) return;
        _expandedKeys.Add(vm.RowKey);
        if (vm.IsChartRow && vm.FullCoverImage is null)
        {
            vm.FullCoverImage = await App.Session.MediaCache.GetImageAsync(vm.SongId, "cover_full");
        }
    }

    private void RowExpander_Collapsed(Expander sender, ExpanderCollapsedEventArgs args)
    {
        if (sender.Tag is ScoreRowVm vm)
            _expandedKeys.Remove(vm.RowKey);
    }

    private void ViewModeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb) return;
        _viewMode = tb.Tag?.ToString() ?? "song";
        SongViewBtn.IsChecked = _viewMode == "song";
        ChartViewBtn.IsChecked = _viewMode == "chart";

        // Default sort: Title for song cards, RKS for chart ranking
        _sort = _viewMode == "chart" ? "rks" : "n";
        _suppressSortChanged = true;
        try
        {
            SortCombo.SelectedIndex = _viewMode == "chart" ? 0 : 2;
        }
        finally
        {
            _suppressSortChanged = false;
        }
        RebuildList();
    }

    private void FilterBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb) return;
        _filter = tb.Tag?.ToString() ?? "all";
        FilterAllBtn.IsChecked = _filter == "all";
        FilterApBtn.IsChecked = _filter == "ap";
        FilterFcBtn.IsChecked = _filter == "fc";
        RebuildList();
    }

    private void SortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSortChanged) return;
        if (SortCombo.SelectedItem is ComboBoxItem item)
        {
            _sort = item.Tag?.ToString() ?? "n";
            if (IsLoaded) RebuildList();
        }
    }

    private async void BatchEditButton_Click(object sender, RoutedEventArgs e)
    {
        if (!App.Session.Status.HasLoadedSave) return;
        var dlg = new BatchEditDialog(_currentFilteredSongIds) { XamlRoot = XamlRoot };
        await dlg.ShowAsync();
    }

    private async void AddSongButton_Click(object sender, RoutedEventArgs e)
    {
        if (!App.Session.Status.HasLoadedSave) return;
        var dlg = new AddSongDialog { XamlRoot = XamlRoot };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary && dlg.AddedSongId is { } sid)
        {
            _expandedKeys.Add("S:" + sid);
            RebuildList();
        }
    }

    private void DefocusInput()
    {
        FocusSink.IsTabStop = true;
        FocusSink.Focus(FocusState.Programmatic);
    }

    private void FocusSink_LostFocus(object sender, RoutedEventArgs e)
    {
        FocusSink.IsTabStop = false;
    }

    private void NotifyInlineMutation()
    {
        RefreshHeroStats();
        Interlocked.Increment(ref _pendingSelfNotifications);
        App.Session.NotifyDataMutated();
    }

    // ---- Chart-mode inline editing (in-place, zero list rebuild) ----
    private void CommitChartEdit(ScoreRowVm vm, bool syncAccFromScore, int? overrideFc = null, bool force = false)
    {
        if (_isUpdatingVm || _isBuilding || vm.ChartDiff is null) return;

        bool hasRecord = !double.IsNaN(vm.EditScore);
        int score = hasRecord ? (int)Math.Clamp(Math.Round(vm.EditScore), 0, 1_000_000) : 0;
        float acc = !hasRecord ? 0f
            : (syncAccFromScore || double.IsNaN(vm.EditAcc))
                ? (float)Math.Round(score / 10000.0, 2)
                : (float)Math.Clamp(vm.EditAcc, 0.0, 100.0);
        if (hasRecord && score == 1_000_000) acc = 100.0f;
        int fc = !hasRecord ? 0 : (overrideFc ?? (score == 1_000_000 ? 1 : vm.ChartFc));

        bool changed = force ||
                       hasRecord != vm.LastHasRecord ||
                       (hasRecord && (score != vm.LastScore || Math.Abs(acc - vm.LastAcc) > 0.001f || fc != vm.LastFc));

        if (changed)
        {
            if (!hasRecord)
                App.Session.Workspace.ClearRecord(vm.SongId, vm.ChartDiff);
            else
                App.Session.Workspace.UpdateRecord(vm.SongId, vm.ChartDiff, score, acc, fc);

            vm.LastHasRecord = hasRecord;
            vm.LastScore = score;
            vm.LastAcc = acc;
            vm.LastFc = fc;

            _isUpdatingVm = true;
            try
            {
                vm.ChartFc = fc;
                vm.EditScore = hasRecord ? score : double.NaN;
                vm.EditAcc = hasRecord ? Math.Round(acc, 2) : double.NaN;
                vm.ScoreDisplay = hasRecord ? score.ToString("N0") : "未游玩";
                vm.AccDisplay = hasRecord ? $"{acc:F2}%" : string.Empty;
                vm.GradeText = hasRecord ? RksAnalyzer.CalculateShortGrade(score) : string.Empty;
                double chartRks = hasRecord && vm.ChartConstant > 0 ? RksAnalyzer.SingleChartRks(acc, vm.ChartConstant) : 0.0;
                vm.RksDisplay = vm.ChartConstant > 0 ? chartRks.ToString("F4") : "—";
                string lvPart = vm.ChartConstant > 0 ? $" {vm.ChartConstant:F1}" : string.Empty;
                string st = !hasRecord ? " —" : score >= 1_000_000 ? " AP" : (fc != 0 ? " FC" : string.Empty);
                vm.Pills = new List<DiffPillVm> { MakePill(vm.ChartDiff, $"{vm.ChartDiff}{lvPart}{st}", hasRecord) };
            }
            finally
            {
                _isUpdatingVm = false;
            }

            NotifyInlineMutation();
        }
    }

    private void ChartEditor_ScoreValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isUpdatingVm || _isBuilding || sender.Tag is not ScoreRowVm vm) return;
        SyncRowFromScoreNumberBox(vm, sender);
        CommitChartEdit(vm, syncAccFromScore: true);
    }

    private void ChartEditor_AccValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isUpdatingVm || _isBuilding || sender.Tag is not ScoreRowVm vm) return;
        SyncRowFromAccNumberBox(vm, sender);
        CommitChartEdit(vm, syncAccFromScore: false);
    }

    private void ChartEditor_ScoreCommitted(object sender, RoutedEventArgs e)
    {
        if (sender is NumberBox nb && nb.Tag is ScoreRowVm vm)
        {
            SyncRowFromScoreNumberBox(vm, nb);
            CommitChartEdit(vm, syncAccFromScore: true);
        }
    }

    private void ChartEditor_AccCommitted(object sender, RoutedEventArgs e)
    {
        if (sender is NumberBox nb && nb.Tag is ScoreRowVm vm)
        {
            SyncRowFromAccNumberBox(vm, nb);
            CommitChartEdit(vm, syncAccFromScore: false);
        }
    }

    private void ChartEditor_ScorePreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && sender is NumberBox nb && nb.Tag is ScoreRowVm vm)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                SyncRowFromScoreNumberBox(vm, nb);
                CommitChartEdit(vm, syncAccFromScore: true);
                DefocusInput();
            });
        }
    }

    private void ChartEditor_AccPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && sender is NumberBox nb && nb.Tag is ScoreRowVm vm)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                SyncRowFromAccNumberBox(vm, nb);
                CommitChartEdit(vm, syncAccFromScore: false);
                DefocusInput();
            });
        }
    }

    private void SyncRowFromScoreNumberBox(ScoreRowVm vm, NumberBox nb)
    {
        _isUpdatingVm = true;
        try { vm.EditScore = nb.Value; }
        finally { _isUpdatingVm = false; }
    }

    private void SyncRowFromAccNumberBox(ScoreRowVm vm, NumberBox nb)
    {
        _isUpdatingVm = true;
        try { vm.EditAcc = nb.Value; }
        finally { _isUpdatingVm = false; }
    }

    private void ChartStatusNone_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is ScoreRowVm vm && vm.ChartDiff is not null)
        {
            if (double.IsNaN(vm.EditScore) || vm.EditScore >= 1_000_000)
            {
                _isUpdatingVm = true;
                try { vm.EditScore = 965_000; } finally { _isUpdatingVm = false; }
            }
            CommitChartEdit(vm, syncAccFromScore: true, overrideFc: 0, force: true);
        }
    }

    private void ChartStatusFc_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is ScoreRowVm vm && vm.ChartDiff is not null)
        {
            if (double.IsNaN(vm.EditScore) || vm.EditScore >= 1_000_000)
            {
                _isUpdatingVm = true;
                try { vm.EditScore = 985_000; } finally { _isUpdatingVm = false; }
            }
            CommitChartEdit(vm, syncAccFromScore: true, overrideFc: 1, force: true);
        }
    }

    private void ChartStatusAp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is ScoreRowVm vm && vm.ChartDiff is not null)
        {
            _isUpdatingVm = true;
            try
            {
                vm.EditScore = 1_000_000;
                vm.EditAcc = 100.0;
            }
            finally
            {
                _isUpdatingVm = false;
            }
            CommitChartEdit(vm, syncAccFromScore: true, overrideFc: 1, force: true);
        }
    }

    private void ChartClear_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is ScoreRowVm vm && vm.ChartDiff is not null)
        {
            _isUpdatingVm = true;
            try
            {
                vm.EditScore = double.NaN;
                vm.EditAcc = double.NaN;
            }
            finally
            {
                _isUpdatingVm = false;
            }
            CommitChartEdit(vm, syncAccFromScore: false, overrideFc: 0, force: true);
        }
    }

    // ---- Song-mode per-diff inline editing (in-place, zero list rebuild) ----
    private void CommitDiffEdit(DiffEditorVm ed, bool syncAccFromScore, int? overrideFc = null, bool force = false)
    {
        if (_isUpdatingVm || _isBuilding) return;

        bool hasRecord = !double.IsNaN(ed.EditScore);
        int score = hasRecord ? (int)Math.Clamp(Math.Round(ed.EditScore), 0, 1_000_000) : 0;
        float acc = !hasRecord ? 0f
            : (syncAccFromScore || double.IsNaN(ed.EditAcc))
                ? (float)Math.Round(score / 10000.0, 2)
                : (float)Math.Clamp(ed.EditAcc, 0.0, 100.0);
        if (hasRecord && score == 1_000_000) acc = 100.0f;
        int fc = !hasRecord ? 0 : (overrideFc ?? (score == 1_000_000 ? 1 : ed.Fc));

        bool changed = force ||
                       hasRecord != ed.LastHasRecord ||
                       (hasRecord && (score != ed.LastScore || Math.Abs(acc - ed.LastAcc) > 0.001f || fc != ed.LastFc));

        if (changed)
        {
            if (!hasRecord)
                App.Session.Workspace.ClearRecord(ed.SongId, ed.Diff);
            else
                App.Session.Workspace.UpdateRecord(ed.SongId, ed.Diff, score, acc, fc);

            ed.LastHasRecord = hasRecord;
            ed.LastScore = score;
            ed.LastAcc = acc;
            ed.LastFc = fc;

            _isUpdatingVm = true;
            try
            {
                ed.HasRecord = hasRecord;
                ed.Fc = fc;
                ed.EditScore = hasRecord ? score : double.NaN;
                ed.EditAcc = hasRecord ? Math.Round(acc, 2) : double.NaN;
                ed.NotifyAll();

                if (ed.ParentRow is { } row)
                    RefreshSongRowInPlace(row);
            }
            finally
            {
                _isUpdatingVm = false;
            }

            NotifyInlineMutation();
        }
    }

    private static void RefreshSongRowInPlace(ScoreRowVm row)
    {
        var newPills = new List<DiffPillVm>(row.DiffEditors.Count);
        double bestRks = 0;
        foreach (var d in row.DiffEditors)
        {
            double cRks = d.HasRecord ? RksAnalyzer.SingleChartRks(d.EditAcc, d.Constant) : 0.0;
            bestRks = Math.Max(bestRks, cRks);
            string statusTag = !d.HasRecord ? "—"
                : (int)Math.Round(d.EditScore) >= 1_000_000 ? "AP"
                : d.Fc != 0 ? "FC"
                : RksAnalyzer.CalculateShortGrade((int)Math.Round(d.EditScore));
            string lvPart = d.Constant > 0 ? $" {d.Constant:F1}" : string.Empty;
            newPills.Add(MakePill(d.Diff, $"{d.Diff}{lvPart} {statusTag}", d.HasRecord));
        }
        row.Pills = newPills;
        row.RksDisplay = bestRks > 0 ? bestRks.ToString("F4") : "0.0000";
    }

    private void DiffEditor_ScoreValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isUpdatingVm || _isBuilding || sender.Tag is not DiffEditorVm ed) return;
        SyncDiffFromScoreNumberBox(ed, sender);
        CommitDiffEdit(ed, syncAccFromScore: true);
    }

    private void DiffEditor_AccValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isUpdatingVm || _isBuilding || sender.Tag is not DiffEditorVm ed) return;
        SyncDiffFromAccNumberBox(ed, sender);
        CommitDiffEdit(ed, syncAccFromScore: false);
    }

    private void DiffEditor_ScoreCommitted(object sender, RoutedEventArgs e)
    {
        if (sender is NumberBox nb && nb.Tag is DiffEditorVm ed)
        {
            SyncDiffFromScoreNumberBox(ed, nb);
            CommitDiffEdit(ed, syncAccFromScore: true);
        }
    }

    private void DiffEditor_AccCommitted(object sender, RoutedEventArgs e)
    {
        if (sender is NumberBox nb && nb.Tag is DiffEditorVm ed)
        {
            SyncDiffFromAccNumberBox(ed, nb);
            CommitDiffEdit(ed, syncAccFromScore: false);
        }
    }

    private void DiffEditor_ScorePreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && sender is NumberBox nb && nb.Tag is DiffEditorVm ed)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                SyncDiffFromScoreNumberBox(ed, nb);
                CommitDiffEdit(ed, syncAccFromScore: true);
                DefocusInput();
            });
        }
    }

    private void DiffEditor_AccPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && sender is NumberBox nb && nb.Tag is DiffEditorVm ed)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                SyncDiffFromAccNumberBox(ed, nb);
                CommitDiffEdit(ed, syncAccFromScore: false);
                DefocusInput();
            });
        }
    }

    private void SyncDiffFromScoreNumberBox(DiffEditorVm ed, NumberBox nb)
    {
        _isUpdatingVm = true;
        try { ed.EditScore = nb.Value; }
        finally { _isUpdatingVm = false; }
    }

    private void SyncDiffFromAccNumberBox(DiffEditorVm ed, NumberBox nb)
    {
        _isUpdatingVm = true;
        try { ed.EditAcc = nb.Value; }
        finally { _isUpdatingVm = false; }
    }

    private void DiffStatusNone_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is DiffEditorVm ed)
        {
            if (double.IsNaN(ed.EditScore) || ed.EditScore >= 1_000_000)
            {
                _isUpdatingVm = true;
                try { ed.EditScore = 965_000; } finally { _isUpdatingVm = false; }
            }
            CommitDiffEdit(ed, syncAccFromScore: true, overrideFc: 0, force: true);
        }
    }

    private void DiffStatusFc_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is DiffEditorVm ed)
        {
            if (double.IsNaN(ed.EditScore) || ed.EditScore >= 1_000_000)
            {
                _isUpdatingVm = true;
                try { ed.EditScore = 985_000; } finally { _isUpdatingVm = false; }
            }
            CommitDiffEdit(ed, syncAccFromScore: true, overrideFc: 1, force: true);
        }
    }

    private void DiffStatusAp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is DiffEditorVm ed)
        {
            _isUpdatingVm = true;
            try
            {
                ed.EditScore = 1_000_000;
                ed.EditAcc = 100.0;
            }
            finally
            {
                _isUpdatingVm = false;
            }
            CommitDiffEdit(ed, syncAccFromScore: true, overrideFc: 1, force: true);
        }
    }

    private void DiffClear_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement el && el.Tag is DiffEditorVm ed)
        {
            _isUpdatingVm = true;
            try
            {
                ed.EditScore = double.NaN;
                ed.EditAcc = double.NaN;
            }
            finally
            {
                _isUpdatingVm = false;
            }
            CommitDiffEdit(ed, syncAccFromScore: false, overrideFc: 0, force: true);
        }
    }
}
