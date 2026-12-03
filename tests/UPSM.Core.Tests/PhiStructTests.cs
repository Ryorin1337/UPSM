using System.IO.Compression;
using UPSM.Core.Binary;
using UPSM.Core.Crypto;
using UPSM.Core.Save;
using Xunit;

namespace UPSM.Core.Tests;

public sealed class PhiStructTests
{
    [Fact]
    public void UserAndSummary_MatchPythonBinaryAndCiphertextExactly()
    {
        var user = new UserProfileData
        {
            ShowPlayerId = 1,
            SelfIntro = "Hi",
            Avatar = "Introduction",
            Background = "Introduction",
        };
        byte[] userPayload = PhiStructCodec.BuildUser(1, user);
        string cloudUserHex = Convert.ToHexString(PhiCrypto.EncryptCloudBytes(userPayload)).ToLowerInvariant();
        Assert.Equal("abec8fbaf554bb677502b97ead43ff70302260a85b4e258d14c8e9b0d311f454", cloudUserHex);

        var summary = new SummaryData
        {
            SaveVersion = 7,
            Challenge = 552,
            Rks = 17.25f,
            GameVersion = 190,
            Avatar = "Introduction",
            Ez = new[] { 100, 90, 80 },
            Hd = new[] { 200, 150, 100 },
            In = new[] { 300, 250, 200 },
            At = new[] { 40, 30, 20 },
        };
        string summaryHex = Convert.ToHexString(PhiStructCodec.BuildSummary(summary)).ToLowerInvariant();
        Assert.Equal("07280200008a41be010c496e74726f64756374696f6e64005a005000c800960064002c01fa00c80028001e001400", summaryHex);

        var parsedSummary = PhiStructCodec.ParseSummary(Convert.FromHexString(summaryHex));
        Assert.Equal(7, parsedSummary.SaveVersion);
        Assert.Equal(552, parsedSummary.Challenge);
        Assert.Equal(5, parsedSummary.RankLevel);
        Assert.Equal(52, parsedSummary.RankNum);
        Assert.Equal(17.25f, parsedSummary.Rks);
        Assert.Equal(190, parsedSummary.GameVersion);
        Assert.Equal("Introduction", parsedSummary.Avatar);
        Assert.Equal(new[] { 300, 250, 200 }, parsedSummary.In);
    }

    [Fact]
    public void Settings_GameRecord_GameKey_GameProgressV6_RoundTrip()
    {
        var settings = new SettingsData
        {
            ChordSupport = 1,
            FcApIndicator = 1,
            EnableHitSound = 0,
            LowResolutionMode = 1,
            DeviceName = "Windows 11",
            Bright = 0.85f,
            MusicVolume = 0.7f,
            EffectVolume = 0.9f,
            HitSoundVolume = 0.6f,
            SoundOffset = -15.5f,
            NoteScale = 1.05f,
        };
        var sParsed = PhiStructCodec.ParseSettings(1, PhiStructCodec.BuildSettings(1, settings));
        Assert.Equal(settings.DeviceName, sParsed.DeviceName);
        Assert.Equal(0, sParsed.EnableHitSound);
        Assert.Equal(1, sParsed.LowResolutionMode);
        Assert.Equal(-15.5f, sParsed.SoundOffset);

        var records = new Dictionary<string, Dictionary<string, ChartScoreRecord>>
        {
            ["Rrharil.TeamGrimoire"] = new()
            {
                ["IN"] = new ChartScoreRecord { Score = 995432, Acc = 99.625f, Fc = 1 },
                ["AT"] = new ChartScoreRecord { Score = 1_000_000, Acc = 100.0f, Fc = 1 },
            }
        };
        var rParsed = PhiStructCodec.ParseGameRecord(1, PhiStructCodec.BuildGameRecord(1, records));
        Assert.True(rParsed.ContainsKey("Rrharil.TeamGrimoire"));
        Assert.Equal(995432, rParsed["Rrharil.TeamGrimoire"]["IN"].Score);
        Assert.Equal(1_000_000, rParsed["Rrharil.TeamGrimoire"]["AT"].Score);

        var gk = new GameKeyData
        {
            LanotaReadKeys = new[] { 1, 0, 1, 0, 1, 0 },
            CamelliaReadKey = new[] { 1, 1, 0, 0, 0, 0, 0, 1 },
            SideStory4BeginReadKey = 1,
            OldScoreClearedV390 = 1,
            KeyList = new()
            {
                ["Introduction"] = GameKeyEntry.FromSlots(new[] { 1, 1, 2, 1, 1 }),
            }
        };
        var gkParsed = PhiStructCodec.ParseGameKey(3, PhiStructCodec.BuildGameKey(3, gk));
        Assert.Equal(new[] { 1, 1, 2, 1, 1 }, gkParsed.KeyList["Introduction"].ToSlots());
        Assert.Equal(new[] { 1, 0, 1, 0, 1, 0 }, gkParsed.LanotaReadKeys);
        Assert.Equal(1, gkParsed.OldScoreClearedV390);

        var gp = new GameProgressData
        {
            IsFirstRun = 0,
            LegacyChapterFinished = 1,
            AlreadyShowCollectionTip = 1,
            AlreadyShowAutoUnlockInTip = 1,
            Completed = "True",
            SongUpdateInfo = 3,
            ChallengeModeRank = 552,
            Money = new[] { 10, 200, 3, 0, 5 },
            UnlockFlagOfSpasmodic = new[] { 1, 1, 1, 0 },
            UnlockFlagOfIgallta = new[] { 1, 1, 1, 1 },
            UnlockFlagOfRrharil = new[] { 1, 1, 1, 1 },
            FlagOfSongRecordKey = new[] { 1, 0, 1, 1, 0, 1, 1, 1 },
            RandomVersionUnlocked = new[] { 1, 0, 1, 0, 0, 1 },
            Chapter8UnlockBegin = 1,
            Chapter8UnlockSecondPhase = 1,
            Chapter8Passed = 1,
            Chapter8SongUnlocked = new[] { 1, 1, 1, 1, 1, 1 },
            FlagOfSongRecordKeyTakumi = new[] { 1, 1, 0 },
            Chapter9UnlockBegin = 1,
            Chapter9SecretChallengePendingLifeUnlock = 0,
            Chapter9SongUnlocked = new[] { 1, 0, 1, 1, 0, 1 },
            Chapter9SecretChallengeLifeTier = 7,
            Chapter9SecretChallengeSelectedLifeTier = 5,
            Chapter9SecretPassword = "secret",
            Chapter9Phase2SongUnlocked = new[] { 1, 1, 0, 0, 1, 1 },
            Chapter9Phase2Begin = 1,
            Chapter9Phase2Passed = 0,
            C9BaselineChallengeReached = 1,
            Chapter9Phase2Step = 4,
        };
        var gpParsed = PhiStructCodec.ParseGameProgress(6, PhiStructCodec.BuildGameProgress(6, gp));
        Assert.Equal(552, gpParsed.ChallengeModeRank);
        Assert.Equal(new[] { 10, 200, 3, 0, 5 }, gpParsed.Money);
        Assert.Equal(7, gpParsed.Chapter9SecretChallengeLifeTier);
        Assert.Equal(5, gpParsed.Chapter9SecretChallengeSelectedLifeTier);
        Assert.Equal("secret", gpParsed.Chapter9SecretPassword);
        Assert.Equal(4, gpParsed.Chapter9Phase2Step);
    }

    [Fact]
    public void CloudSavePackage_PreservesUnknownGameProgressBytesUntouched()
    {
        byte[] fakeFutureBlob;
        {
            byte[] cipher = PhiCrypto.EncryptCloudBytes(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 });
            fakeFutureBlob = new byte[1 + cipher.Length];
            fakeFutureBlob[0] = 99; // unknown future version
            Buffer.BlockCopy(cipher, 0, fakeFutureBlob, 1, cipher.Length);
        }

        byte[] zipBytes;
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Add(string name, byte ver, byte[] payload)
                {
                    var e = zip.CreateEntry(name);
                    using var s = e.Open();
                    s.WriteByte(ver);
                    s.Write(PhiCrypto.EncryptCloudBytes(payload));
                }
                Add("gameRecord", 1, PhiStructCodec.BuildGameRecord(1, new Dictionary<string, Dictionary<string, ChartScoreRecord>>()));
                Add("gameKey", 3, PhiStructCodec.BuildGameKey(3, new GameKeyData()));
                Add("settings", 1, PhiStructCodec.BuildSettings(1, new SettingsData()));
                Add("user", 1, PhiStructCodec.BuildUser(1, new UserProfileData()));

                var gpEntry = zip.CreateEntry("gameProgress");
                using var gs = gpEntry.Open();
                gs.Write(fakeFutureBlob);
            }
            zipBytes = ms.ToArray();
        }

        var pkg = new CloudSavePackage(zipBytes);
        Assert.False(pkg.ProgressSupported);
        Assert.NotNull(pkg.ProgressError);

        // Modify a score and repack
        pkg.EnsureGameRecord()["TestSong"] = new() { ["IN"] = new ChartScoreRecord { Score = 1_000_000, Acc = 100f, Fc = 1 } };
        byte[] repacked = pkg.Repack();

        var pkg2 = new CloudSavePackage(repacked);
        Assert.False(pkg2.ProgressSupported);
        Assert.Equal(fakeFutureBlob, pkg2.RawEntries["gameProgress"]);
        Assert.Equal(1_000_000, pkg2.GameRecord!["TestSong"]["IN"].Score);
    }

    [Fact]
    public void CloudSavePackage_UpgradesV4GameProgressToV6WhenChapter9Added()
    {
        var v4Gp = new GameProgressData
        {
            ChallengeModeRank = 552,
            Money = new[] { 100, 10, 0, 0, 0 },
            RandomVersionUnlocked = new[] { 1, 1, 1, 1, 1, 1 },
            Chapter8UnlockBegin = 1,
            Chapter8UnlockSecondPhase = 1,
            Chapter8Passed = 1,
            Chapter8SongUnlocked = new[] { 1, 1, 1, 1, 1, 1 },
            FlagOfSongRecordKeyTakumi = new[] { 1, 1, 0 },
        };

        byte[] zipBytes;
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Add(string name, byte ver, byte[] payload)
                {
                    var e = zip.CreateEntry(name);
                    using var s = e.Open();
                    s.WriteByte(ver);
                    s.Write(PhiCrypto.EncryptCloudBytes(payload));
                }
                Add("gameRecord", 1, PhiStructCodec.BuildGameRecord(1, new Dictionary<string, Dictionary<string, ChartScoreRecord>>()));
                Add("gameKey", 3, PhiStructCodec.BuildGameKey(3, new GameKeyData()));
                Add("gameProgress", 4, PhiStructCodec.BuildGameProgress(4, v4Gp));
                Add("settings", 1, PhiStructCodec.BuildSettings(1, new SettingsData()));
                Add("user", 1, PhiStructCodec.BuildUser(1, new UserProfileData()));
            }
            zipBytes = ms.ToArray();
        }

        var pkg = new CloudSavePackage(zipBytes);
        Assert.True(pkg.ProgressSupported);
        Assert.Equal(4, pkg.Versions["gameProgress"]);
        Assert.Null(pkg.GameProgress!.Chapter9UnlockBegin);

        pkg.GameProgress.Chapter9UnlockBegin = 1;
        pkg.GameProgress.Chapter9SongUnlocked = new[] { 1, 1, 1, 0, 0, 0 };
        pkg.GameProgress.Chapter9SecretPassword = "ch9";
        pkg.GameProgress.Chapter9Phase2Begin = 1;
        pkg.GameProgress.Chapter9Phase2Step = 3;
        pkg.GameProgress.Chapter9Phase2SongUnlocked = new[] { 1, 0, 0, 0, 0, 0 };

        byte[] repacked = pkg.Repack();
        var upgraded = new CloudSavePackage(repacked);
        Assert.Equal(6, upgraded.Versions["gameProgress"]);
        Assert.Equal(1, upgraded.GameProgress!.Chapter8Passed);
        Assert.Equal(1, upgraded.GameProgress.Chapter9UnlockBegin);
        Assert.Equal("ch9", upgraded.GameProgress.Chapter9SecretPassword);
        Assert.Equal(3, upgraded.GameProgress.Chapter9Phase2Step);
        Assert.Equal(new[] { 1, 1, 1, 0, 0, 0 }, upgraded.GameProgress.Chapter9SongUnlocked);
        Assert.Equal(new[] { 1, 0, 0, 0, 0, 0 }, upgraded.GameProgress.Chapter9Phase2SongUnlocked);
    }
}
