using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using UPSM.Core.Analytics;

namespace UPSM.App.Views;

public sealed partial class AnalysisPage : Page
{
    public sealed record SuggestionRow(string Title, string DiffInfo, string Detail, string GainText, string SubGainText);
    public sealed record B30Row(string RankLabel, string Title, string DiffInfo, string ScoreRksText);
    public sealed record CoverageRow(string Difficulty, string CountText, double Percent);
    public sealed record BucketRow(string Bucket, string StatText);

    private string _mainTab = "sug";
    private string _sugMode = "gain";
    private string _scope = "all";
    private RksAnalysisResult? _cached;

    public AnalysisPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            App.Session.StateChanged += OnSessionChanged;
            RefreshAnalysis();
        };
        Unloaded += (_, _) => App.Session.StateChanged -= OnSessionChanged;
    }

    private void OnSessionChanged() => DispatcherQueue.TryEnqueue(RefreshAnalysis);

    private void RefreshAnalysis()
    {
        var ws = App.Session.Workspace;
        var result = RksAnalyzer.Analyze(ws.GetCurrentRecords(), ws.GetCatalogSongs());
        _cached = result;

        NoCatalogBar.IsOpen = !result.CatalogReady;
        CurrentRksText.Text = result.PlayerRks.ToString("F4");
        ThresholdText.Text = result.B27Threshold.ToString("F4");
        ChartsSummaryText.Text = $"已游玩 {result.PlayedCharts} / {result.TotalCharts} 张谱面";

        if (TargetRksBox.Value < result.PlayerRks)
            TargetRksBox.Value = Math.Round(result.PlayerRks + 0.05, 3);

        RenderSuggestions();

        P3Repeater.ItemsSource = result.P3
            .Select((c, i) => new B30Row($"φ#{i + 1}", c.Title, $"{c.Difficulty} {c.Constant:F1}", $"{c.Acc:F2}% · {c.ChartRks:F4}"))
            .ToList();

        B27Repeater.ItemsSource = result.B27
            .Select((c, i) => new B30Row($"#{i + 1}", c.Title, $"{c.Difficulty} {c.Constant:F1}", $"{c.Acc:F2}% · {c.ChartRks:F4}"))
            .ToList();

        CoverageRepeater.ItemsSource = result.DifficultyCoverage
            .Select(c => new CoverageRow(
                c.Difficulty,
                $"{c.Played} / {c.Total}",
                c.Total > 0 ? 100.0 * c.Played / c.Total : 0))
            .ToList();

        BucketRepeater.ItemsSource = result.ConstantDistribution
            .Select(b => new BucketRow(b.Bucket, $"{b.Count} 张 · 平均 {b.AvgAcc:F2}%"))
            .ToList();
    }

    private void RenderSuggestions()
    {
        if (_cached is null) return;
        GoalBar.Visibility = _sugMode == "goal" ? Visibility.Visible : Visibility.Collapsed;
        ScopeCombo.Visibility = (_sugMode == "gain" || _sugMode == "effort") ? Visibility.Visible : Visibility.Collapsed;

        if (_sugMode == "goal")
        {
            double target = TargetRksBox.Value;
            double need = target - _cached.PlayerRks;
            if (need <= 0.00001)
            {
                GoalSummaryText.Text = "已达成目标";
                SuggestionsRepeater.ItemsSource = Array.Empty<SuggestionRow>();
                return;
            }

            var plan = RksAnalyzer.BuildTargetRksPlan(_cached.PlayerRks, target, _cached.SuggestionsByGain);
            double totalGain = plan.Count > 0 ? plan[^1].CumulativeGain : 0;
            GoalSummaryText.Text = totalGain >= need
                ? $"至少提升 {plan.Count} 张谱面（预计 +{totalGain:F4}）"
                : $"现有可推谱面合计 +{totalGain:F4}，暂不足以达到目标";

            SuggestionsRepeater.ItemsSource = plan.Select(p =>
            {
                var s = p.Suggestion;
                return new SuggestionRow(
                    s.Title,
                    $"{s.Difficulty} {s.Constant:F1}",
                    $"{s.CurrentAcc:F2}% → {s.TargetAcc:F2}% (+{s.AccDelta:F2}%)",
                    $"+{s.RksGain:F4}",
                    $"累计 +{p.CumulativeGain:F4}");
            }).ToList();
            return;
        }

        if (_sugMode == "new")
        {
            SuggestionsRepeater.ItemsSource = _cached.UnplayedSuggestions.Select(s => new SuggestionRow(
                s.Title,
                $"{s.Difficulty} {s.Constant:F1}",
                "未游玩 · AP 可直接顶替 b27 门槛",
                $"+{s.RksGain:F4}",
                "潜在收益")).ToList();
            return;
        }

        IEnumerable<RksSuggestion> src = _sugMode == "effort"
            ? _cached.SuggestionsByEffort
            : _cached.SuggestionsByGain;

        if (_scope == "in") src = src.Where(s => s.InB30);
        else if (_scope == "out") src = src.Where(s => !s.InB30);

        SuggestionsRepeater.ItemsSource = src.Take(40).Select(s => new SuggestionRow(
            s.Title,
            $"{s.Difficulty} {s.Constant:F1}",
            $"{s.CurrentAcc:F2}% → {s.TargetAcc:F2}%（需 +{s.AccDelta:F2}%）",
            $"+{s.RksGain:F4}",
            s.InB30 ? "b30 内打磨" : "冲榜候选")).ToList();
    }

    private void MainTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb) return;
        _mainTab = tb.Tag?.ToString() ?? "sug";
        TabSugBtn.IsChecked = _mainTab == "sug";
        TabDetBtn.IsChecked = _mainTab == "det";
        TabDistBtn.IsChecked = _mainTab == "dist";

        SuggestionsPanel.Visibility = _mainTab == "sug" ? Visibility.Visible : Visibility.Collapsed;
        DetailPanel.Visibility = _mainTab == "det" ? Visibility.Visible : Visibility.Collapsed;
        DistPanel.Visibility = _mainTab == "dist" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SugMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb) return;
        _sugMode = tb.Tag?.ToString() ?? "gain";
        SubGainBtn.IsChecked = _sugMode == "gain";
        SubEffortBtn.IsChecked = _sugMode == "effort";
        SubGoalBtn.IsChecked = _sugMode == "goal";
        SubNewBtn.IsChecked = _sugMode == "new";
        RenderSuggestions();
    }

    private void ScopeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ScopeCombo.SelectedItem is ComboBoxItem item)
        {
            _scope = item.Tag?.ToString() ?? "all";
            RenderSuggestions();
        }
    }

    private void TargetRksBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (IsLoaded) RenderSuggestions();
    }
}
