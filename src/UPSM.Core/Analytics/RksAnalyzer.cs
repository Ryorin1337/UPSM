using UPSM.Core.Binary;

namespace UPSM.Core.Analytics;

public sealed record RatingPreset(
    string Id,
    string Label,
    int Score,
    float Acc,
    int Fc);

public sealed record ScoredChartEntry(
    string SongId,
    string Title,
    string Artist,
    string Difficulty,
    double Constant,
    int Score,
    double Acc,
    bool Fc,
    string Rating,
    double ChartRks);

public sealed record RksSuggestion(
    string SongId,
    string Title,
    string Artist,
    string Difficulty,
    double Constant,
    double CurrentAcc,
    double TargetAcc,
    double AccDelta,
    double RksGain,
    bool InB30,
    bool IsUnplayed);

public sealed record ConstantBucketStat(
    string Bucket,
    int Count,
    double AvgAcc);

public sealed record DifficultyCoverageStat(
    string Difficulty,
    int Played,
    int Total);

public sealed record RksAnalysisResult(
    bool CatalogReady,
    bool HasRecords,
    double PlayerRks,
    double B27Threshold,
    IReadOnlyList<ScoredChartEntry> P3,
    IReadOnlyList<ScoredChartEntry> B27,
    IReadOnlyList<RksSuggestion> SuggestionsByGain,
    IReadOnlyList<RksSuggestion> SuggestionsByEffort,
    IReadOnlyList<RksSuggestion> UnplayedSuggestions,
    IReadOnlyList<ConstantBucketStat> ConstantDistribution,
    IReadOnlyList<DifficultyCoverageStat> DifficultyCoverage,
    int PlayedCharts,
    int TotalCharts);

public sealed record CatalogSongInfo(
    string SongId,
    string RawSongsId,
    string Title,
    string Artist,
    string Illustrator,
    IReadOnlyDictionary<string, double> Difficulties,
    IReadOnlyDictionary<string, string> Charters,
    IReadOnlyList<string> AvailableDiffs);

/// <summary>
/// Pure offline Phigros RKS calculator, p3/b27 analyzer, and push-score planner.
/// </summary>
public static class RksAnalyzer
{
    public static readonly string[] AllDifficulties = { "EZ", "HD", "IN", "AT", "Legacy" };
    public static readonly string[] MainDifficulties = { "EZ", "HD", "IN", "AT" };

    public static readonly IReadOnlyList<RatingPreset> RatingPresets = new[]
    {
        new RatingPreset("phi",  "φ (AP)", 1_000_000, 100.0f, 1),
        new RatingPreset("v_fc", "V (FC)",   985_000,  98.5f, 1),
        new RatingPreset("v",    "V",        965_000,  96.5f, 0),
        new RatingPreset("s",    "S",        940_000,  94.0f, 0),
        new RatingPreset("a",    "A",        900_000,  90.0f, 0),
        new RatingPreset("b",    "B",        850_000,  85.0f, 0),
        new RatingPreset("c",    "C",        750_000,  75.0f, 0),
        new RatingPreset("f",    "False",    500_000,  50.0f, 0),
    };

    public static string CalculateRating(int score, bool fc)
    {
        if (score >= 1_000_000) return "φ";
        if (score >= 960_000) return fc ? "V (FC)" : "V";
        if (score >= 920_000) return fc ? "S (FC)" : "S";
        if (score >= 880_000) return fc ? "A (FC)" : "A";
        if (score >= 820_000) return fc ? "B (FC)" : "B";
        if (score >= 700_000) return fc ? "C (FC)" : "C";
        return "False";
    }

    public static string CalculateShortGrade(int score)
    {
        if (score >= 1_000_000) return "φ";
        if (score >= 960_000) return "V";
        if (score >= 920_000) return "S";
        if (score >= 880_000) return "A";
        if (score >= 820_000) return "B";
        if (score >= 700_000) return "C";
        return "F";
    }

    public static double SingleChartRks(double acc, double constant)
    {
        if (acc < 70.0 || constant <= 0.0) return 0.0;
        double ratio = (acc - 55.0) / 45.0;
        return ratio * ratio * constant;
    }

    public static double? AccRequiredForRks(double targetRks, double constant)
    {
        if (constant <= 0.0 || targetRks <= 0.0) return null;
        double ratio = targetRks / constant;
        if (ratio > 1.0) return null;
        double acc = 55.0 + 45.0 * Math.Sqrt(ratio);
        return acc <= 100.0 ? acc : null;
    }

    public static (string Title, string Artist) ParseSongId(string songId)
    {
        var parts = songId.Split('.');
        if (parts.Length >= 3) return (parts[0], parts[1]);
        if (parts.Length == 2) return (parts[0], parts[1] == "0" ? string.Empty : parts[1]);
        return (songId, string.Empty);
    }

    public static double ComputePlayerRks(
        IReadOnlyDictionary<string, Dictionary<string, ChartScoreRecord>> records,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> diffMap)
    {
        if (diffMap.Count == 0) return 0.0;

        var scored = new List<(int Score, double Rks)>();
        foreach (var (sid, diffs) in records)
        {
            string bare = sid.EndsWith(".0", StringComparison.Ordinal) ? sid[..^2] : sid;
            if (!diffMap.TryGetValue(bare, out var constants) && !diffMap.TryGetValue(sid, out constants))
                continue;

            foreach (var (diff, rec) in diffs)
            {
                double constant = constants.TryGetValue(diff, out double c) ? c : 0.0;
                scored.Add((rec.Score, SingleChartRks(rec.Acc, constant)));
            }
        }

        if (scored.Count == 0) return 0.0;

        scored.Sort((a, b) => b.Rks.CompareTo(a.Rks));
        var p3Indices = new HashSet<int>();
        double sum = 0.0;
        for (int i = 0; i < scored.Count && p3Indices.Count < 3; i++)
        {
            if (scored[i].Score == 1_000_000)
            {
                p3Indices.Add(i);
                sum += scored[i].Rks;
            }
        }

        int b27Count = 0;
        for (int i = 0; i < scored.Count && b27Count < 27; i++)
        {
            if (!p3Indices.Contains(i))
            {
                b27Count++;
                sum += scored[i].Rks;
            }
        }

        return Math.Round(sum / 30.0, 4);
    }

    public static RksAnalysisResult Analyze(
        IReadOnlyDictionary<string, Dictionary<string, ChartScoreRecord>> records,
        IReadOnlyDictionary<string, CatalogSongInfo> catalogSongs)
    {
        if (catalogSongs.Count == 0)
        {
            return new RksAnalysisResult(
                false, false, 0, 0,
                Array.Empty<ScoredChartEntry>(), Array.Empty<ScoredChartEntry>(),
                Array.Empty<RksSuggestion>(), Array.Empty<RksSuggestion>(),
                Array.Empty<RksSuggestion>(), Array.Empty<ConstantBucketStat>(),
                Array.Empty<DifficultyCoverageStat>(), 0, 0);
        }

        var catalogByBare = new Dictionary<string, CatalogSongInfo>(StringComparer.Ordinal);
        foreach (var (sid, info) in catalogSongs)
        {
            string bare = sid.EndsWith(".0", StringComparison.Ordinal) ? sid[..^2] : sid;
            catalogByBare[bare] = info;
            catalogByBare[bare + ".0"] = info;
        }

        var scored = new List<ScoredChartEntry>();
        var playedKeySet = new HashSet<(string BareId, string Diff)>();

        foreach (var (sid, diffs) in records)
        {
            string bare = sid.EndsWith(".0", StringComparison.Ordinal) ? sid[..^2] : sid;
            catalogByBare.TryGetValue(bare, out var meta);
            var (fbTitle, fbArtist) = ParseSongId(sid);
            string title = meta?.Title ?? fbTitle;
            string artist = meta?.Artist ?? fbArtist;

            foreach (var (diff, rec) in diffs)
            {
                playedKeySet.Add((bare, diff));
                double constant = meta is not null && meta.Difficulties.TryGetValue(diff, out double c) ? c : 0.0;
                double rks = Math.Round(SingleChartRks(rec.Acc, constant), 4);
                bool fc = rec.Fc != 0 || rec.Score == 1_000_000;
                scored.Add(new ScoredChartEntry(
                    bare, title, artist, diff, constant, rec.Score, rec.Acc, fc,
                    CalculateRating(rec.Score, fc), rks));
            }
        }

        if (scored.Count == 0)
        {
            var emptyCov = BuildCoverage(catalogSongs, scored);
            return new RksAnalysisResult(
                true, false, 0, 0,
                Array.Empty<ScoredChartEntry>(), Array.Empty<ScoredChartEntry>(),
                Array.Empty<RksSuggestion>(), Array.Empty<RksSuggestion>(),
                BuildUnplayedSuggestions(catalogSongs, playedKeySet, 0),
                Array.Empty<ConstantBucketStat>(), emptyCov, 0,
                emptyCov.Sum(c => c.Total));
        }

        scored.Sort((a, b) => b.ChartRks.CompareTo(a.ChartRks));

        var p3 = new List<ScoredChartEntry>(3);
        var p3Refs = new HashSet<ScoredChartEntry>();
        foreach (var item in scored)
        {
            if (item.Score == 1_000_000)
            {
                p3.Add(item);
                p3Refs.Add(item);
                if (p3.Count >= 3) break;
            }
        }

        var b27 = new List<ScoredChartEntry>(27);
        var b30Refs = new HashSet<ScoredChartEntry>(p3Refs);
        foreach (var item in scored)
        {
            if (p3Refs.Contains(item)) continue;
            b27.Add(item);
            b30Refs.Add(item);
            if (b27.Count >= 27) break;
        }

        double playerRks = Math.Round((p3.Sum(x => x.ChartRks) + b27.Sum(x => x.ChartRks)) / 30.0, 4);
        double threshold = b27.Count >= 27 ? b27[^1].ChartRks : 0.0;

        var suggestions = new List<RksSuggestion>();
        double[] steps = { 0.25, 0.5, 1.0, 2.0 };

        foreach (var c in scored)
        {
            if (c.Score == 1_000_000 || c.Constant <= 0.0) continue;

            bool inside = b30Refs.Contains(c);
            double bar = inside ? c.ChartRks : Math.Max(threshold, c.ChartRks);

            double? floorAcc = AccRequiredForRks(bar, c.Constant);
            if (floorAcc is null) continue;

            double? target = null;
            foreach (double step in steps)
            {
                double cand = Math.Max(floorAcc.Value + 0.01, c.Acc + step);
                if (cand <= 100.0)
                {
                    target = cand;
                    break;
                }
            }
            target ??= 100.0;
            if (target.Value <= c.Acc) continue;

            double newRks = SingleChartRks(target.Value, c.Constant);
            if (newRks <= bar) continue;

            double displaced = inside ? c.ChartRks : threshold;
            double gain = (newRks - displaced) / 30.0;
            if (gain <= 0.0) continue;

            suggestions.Add(new RksSuggestion(
                c.SongId, c.Title, c.Artist, c.Difficulty, c.Constant,
                Math.Round(c.Acc, 2), Math.Round(target.Value, 3),
                Math.Round(target.Value - c.Acc, 3), Math.Round(gain, 4),
                inside, false));
        }

        var byGain = suggestions.OrderByDescending(s => s.RksGain).ToList();
        var byEffort = suggestions.OrderBy(s => s.AccDelta).ThenByDescending(s => s.RksGain).ToList();
        var unplayed = BuildUnplayedSuggestions(catalogSongs, playedKeySet, threshold);

        // Constant distribution
        var buckets = new SortedDictionary<int, (int Count, double AccSum)>();
        foreach (var c in scored)
        {
            if (c.Constant <= 0.0) continue;
            int b = (int)c.Constant;
            var cur = buckets.GetValueOrDefault(b);
            buckets[b] = (cur.Count + 1, cur.AccSum + c.Acc);
        }
        var distribution = buckets
            .OrderByDescending(kv => kv.Key)
            .Select(kv => new ConstantBucketStat(
                $"{kv.Key}.0-{kv.Key}.9",
                kv.Value.Count,
                Math.Round(kv.Value.AccSum / kv.Value.Count, 2)))
            .ToList();

        var coverage = BuildCoverage(catalogSongs, scored);

        return new RksAnalysisResult(
            true, true, playerRks, Math.Round(threshold, 4),
            p3, b27, byGain, byEffort, unplayed, distribution, coverage,
            scored.Count, coverage.Sum(x => x.Total));
    }

    public static List<(RksSuggestion Suggestion, double CumulativeGain)> BuildTargetRksPlan(
        double currentRks,
        double targetRks,
        IReadOnlyList<RksSuggestion> byGain)
    {
        var result = new List<(RksSuggestion, double)>();
        double need = targetRks - currentRks;
        if (need <= 0.00001) return result;

        double accGain = 0.0;
        foreach (var s in byGain)
        {
            if (accGain >= need) break;
            accGain += s.RksGain;
            result.Add((s, Math.Round(accGain, 4)));
        }
        return result;
    }

    private static List<RksSuggestion> BuildUnplayedSuggestions(
        IReadOnlyDictionary<string, CatalogSongInfo> catalogSongs,
        HashSet<(string BareId, string Diff)> playedKeySet,
        double threshold)
    {
        var list = new List<RksSuggestion>();
        foreach (var (sid, info) in catalogSongs)
        {
            string bare = sid.EndsWith(".0", StringComparison.Ordinal) ? sid[..^2] : sid;
            foreach (var (diff, constant) in info.Difficulties)
            {
                if (constant <= threshold || constant <= 0.0) continue;
                if (playedKeySet.Contains((bare, diff))) continue;
                double gain = (constant - threshold) / 30.0;
                list.Add(new RksSuggestion(
                    bare, info.Title, info.Artist, diff, constant,
                    0, 100.0, 100.0, Math.Round(gain, 4), false, true));
            }
        }
        return list.OrderByDescending(x => x.RksGain).Take(50).ToList();
    }

    private static List<DifficultyCoverageStat> BuildCoverage(
        IReadOnlyDictionary<string, CatalogSongInfo> catalogSongs,
        IReadOnlyList<ScoredChartEntry> scored)
    {
        var totals = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var info in catalogSongs.Values)
        {
            foreach (var (diff, val) in info.Difficulties)
            {
                if (val > 0.0)
                    totals[diff] = totals.GetValueOrDefault(diff) + 1;
            }
        }

        var played = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in scored)
            played[s.Difficulty] = played.GetValueOrDefault(s.Difficulty) + 1;

        return MainDifficulties
            .Select(d => new DifficultyCoverageStat(d, played.GetValueOrDefault(d), totals.GetValueOrDefault(d)))
            .ToList();
    }
}
