using System.Text.Json;
using UPSM.Core.Cloud;
using Xunit;

namespace UPSM.Core.Tests;

public sealed class AppUpdateServiceTests
{
    [Theory]
    [InlineData("2.0.1", 2, 0, 1)]
    [InlineData("v2.1.0", 2, 1, 0)]
    [InlineData("V3.0.0-beta.1", 3, 0, 0)]
    public void ParseVersion_HandlesPrefixesAndSuffixes(string raw, int maj, int min, int bld)
    {
        var parsed = AppUpdateService.ParseVersion(raw);
        Assert.Equal(new Version(maj, min, bld, 0), parsed);
    }

    [Fact]
    public void IsNewerVersion_ComparesSemanticVersionsCorrectly()
    {
        var current = new Version(2, 0, 1, 0);
        Assert.False(AppUpdateService.IsNewerVersion("2.0.1", current));
        Assert.False(AppUpdateService.IsNewerVersion("v2.0.0", current));
        Assert.True(AppUpdateService.IsNewerVersion("2.0.2", current));
        Assert.True(AppUpdateService.IsNewerVersion("v2.1.0", current));
        Assert.True(AppUpdateService.IsNewerVersion("3.0.0", current));
    }

    [Fact]
    public async Task CheckForUpdateAsync_ReadsLocalManifestFile()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"upsm_update_{Guid.NewGuid():N}.json");
        try
        {
            string json = JsonSerializer.Serialize(new
            {
                version = "2.1.0",
                tag = "v2.1.0",
                publishedAt = "2026-12-03T08:00:00Z",
                releaseUrl = "https://github.com/Ryorin1337/UPSM/releases/tag/v2.1.0",
                downloadUrl = "https://github.com/Ryorin1337/UPSM/releases/download/v2.1.0/UPSM-v2.1.0-win-x64.zip",
                sha256 = "",
                notes = "Test release notes"
            });
            await File.WriteAllTextAsync(tmp, json);

            var svc = new AppUpdateService();
            var newer = await svc.CheckForUpdateAsync(new Version(2, 0, 1, 0), tmp);
            Assert.True(newer.HasUpdate);
            Assert.Equal("v2.1.0", newer.Manifest.Tag);
            Assert.Equal("Test release notes", newer.Manifest.Notes);

            var same = await svc.CheckForUpdateAsync(new Version(2, 1, 0, 0), tmp);
            Assert.False(same.HasUpdate);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
