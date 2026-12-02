using UPSM.Core.Analytics;
using UPSM.Core.Binary;
using Xunit;

namespace UPSM.Core.Tests;

public sealed class RksAnalyzerTests
{
    [Fact]
    public void PlayerRks_EnforcesNonOverlappingP3AndB27WithDivisor30()
    {
        var catalog = new Dictionary<string, CatalogSongInfo>();
        var records = new Dictionary<string, Dictionary<string, ChartScoreRecord>>();

        // 35 songs with IN constant 16.0
        for (int i = 0; i < 35; i++)
        {
            string sid = $"Song{i}.Artist";
            catalog[sid] = new CatalogSongInfo(
                sid, sid + ".0", $"Song{i}", "Artist", "Ill",
                new Dictionary<string, double> { ["IN"] = 16.0 },
                new Dictionary<string, string>(),
                new[] { "IN" });

            // First 5 are AP (score 1_000_000, acc 100 -> rks 16.0)
            // Next 30 are 99% (rks = ((99-55)/45)^2 * 16 = (44/45)^2 * 16)
            bool isAp = i < 5;
            records[sid] = new()
            {
                ["IN"] = new ChartScoreRecord
                {
                    Score = isAp ? 1_000_000 : 990_000,
                    Acc = isAp ? 100.0f : 99.0f,
                    Fc = 1,
                }
            };
        }

        var result = RksAnalyzer.Analyze(records, catalog);
        Assert.True(result.CatalogReady);
        Assert.True(result.HasRecords);
        Assert.Equal(3, result.P3.Count);
        Assert.Equal(27, result.B27.Count);

        // 3 APs in p3 + 2 remaining APs in b27 + 25 99%s in b27
        double rks99 = Math.Pow(44.0 / 45.0, 2) * 16.0;
        double expected = Math.Round((5 * 16.0 + 25 * Math.Round(rks99, 4)) / 30.0, 4);
        Assert.Equal(expected, result.PlayerRks);
        Assert.Equal(Math.Round(rks99, 4), result.B27Threshold);
        Assert.NotEmpty(result.SuggestionsByGain);
        Assert.NotEmpty(result.SuggestionsByEffort);
        Assert.NotEmpty(result.ConstantDistribution);
        Assert.Equal(35, result.DifficultyCoverage.First(d => d.Difficulty == "IN").Played);
    }

    [Fact]
    public void SingleChartRks_ReturnsZeroBelow70Acc()
    {
        Assert.Equal(0.0, RksAnalyzer.SingleChartRks(69.99, 17.0));
        Assert.Equal(17.0, RksAnalyzer.SingleChartRks(100.0, 17.0), 6);
    }
}
