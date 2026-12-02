using System.Text;
using UPSM.Core.Binary;
using UPSM.Core.Save;
using Xunit;

namespace UPSM.Core.Tests;

public sealed class LocalBridgeAndSaveTests
{
    [Fact]
    public void GradeKeyTitle_PreservesUnicodeLettersAndDecimalDigitsOnly()
    {
        Assert.Equal("YouaretheMiserable", LocalSaveCodec.GradeKeyTitle("You are the Miserable!"));
        Assert.Equal("心之所向", LocalSaveCodec.GradeKeyTitle("心之所向 - ★"));
        Assert.Equal("Ποσειδών", LocalSaveCodec.GradeKeyTitle("Ποσειδών (~!@)"));
        Assert.Equal("Cuvism", LocalSaveCodec.GradeKeyTitle("Cuvism³")); // superscript 3 is No, not Nd
        Assert.Equal("DESTRUCTION321", LocalSaveCodec.GradeKeyTitle("DESTRUCTION 3,2,1"));
    }

    [Fact]
    public void ExportXml_RoundTripsEncryptedSave()
    {
        var entries = new[]
        {
            new SaveEntry { Tag = "string", Name = "0keyIntroduction", Value = "1", IsEncrypted = true },
            new SaveEntry { Tag = "string", Name = "Test.Artist.0.Record.IN", Value = "{\"s\":1000000,\"a\":100.0,\"c\":1}", IsEncrypted = true },
            new SaveEntry { Tag = "int", Name = "NeedUpdateSongsData", Value = "0", IsEncrypted = false },
        };

        byte[] xmlBytes = LocalSaveCodec.ExportXml(entries);
        string xmlText = Encoding.UTF8.GetString(xmlBytes);
        Assert.StartsWith("<?xml version='1.0' encoding='utf-8' standalone='yes' ?>", xmlText);
        Assert.Contains("value=\"0\" />", xmlText);
        Assert.Contains("__UNITY_PLAYERPREFS_VERSION__", xmlText);

        var parsed = LocalSaveCodec.ParseAny(xmlBytes, "save.xml");
        Assert.False(parsed.IsCloudSave);
        Assert.True(parsed.Records.ContainsKey("Test.Artist"));
        Assert.Equal(1_000_000, parsed.Records["Test.Artist"]["IN"].Score);
        Assert.Equal(1, parsed.Unlocks[("single", "Introduction")]);
    }

    [Fact]
    public void LocalBridge_RoundTripsProgressSettingsAndUser()
    {
        var gp = new GameProgressData
        {
            ChallengeModeRank = 552,
            Money = new[] { 1, 2, 3, 4, 5 },
            Chapter8UnlockBegin = 1,
            Chapter8Passed = 1,
            Chapter8SongUnlocked = new[] { 1, 0, 1, 1, 0, 1 },
            FlagOfSongRecordKey = new[] { 1, 1, 0, 0, 1, 0, 1, 0 },
            FlagOfSongRecordKeyTakumi = new[] { 1, 0, 1 },
        };
        var local = LocalBridge.ProgressToLocal(gp);
        Assert.Equal("True", local["chapter8UnlockBegin"]);
        Assert.Equal("True", local["C8CraveWaveUnlocked"]);
        Assert.Equal("False", local["C8DESTRUCTION321Unlocked"]);

        var map = local.ToDictionary(kv => kv.Key, kv => new SaveEntry { Name = kv.Key, Value = kv.Value });
        map["C8DESTRUCTION321Unlocked"].Value = "True";

        var gp2 = gp.Clone();
        gp2.FlagOfSongRecordKeyTakumi = new[] { 0, 0, 1 }; // bit 2 unnamed should remain 1
        LocalBridge.ApplyLocalToProgress(map, gp2);
        Assert.Equal(1, gp2.Chapter8SongUnlocked![1]);
        Assert.Equal(1, gp2.FlagOfSongRecordKeyTakumi![2]); // untouched unnamed bit preserved
    }
}
