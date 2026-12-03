using System.IO.Compression;
using UPSM.Core.Binary;
using UPSM.Core.Cloud;
using UPSM.Core.Crypto;
using UPSM.Core.Data;
using UPSM.Core.Save;
using Xunit;

namespace UPSM.Core.Tests;

public sealed class WorkspaceSqliteTests : IDisposable
{
    private readonly string _dbPath;
    private readonly UpsmDbContext _db;

    public WorkspaceSqliteTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"upsm_test_{Guid.NewGuid():N}.db");
        _db = new UpsmDbContext(_dbPath);
        _db.Initialize();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
        if (File.Exists(_dbPath + "-wal")) File.Delete(_dbPath + "-wal");
        if (File.Exists(_dbPath + "-shm")) File.Delete(_dbPath + "-shm");
    }

    [Fact]
    public void StagedEdits_SurviveReopen_AndComputeExactDiffs()
    {
        var pkg = BuildSampleCloudSave();
        var ws = new WorkspaceService(_db);
        ws.LoadCloudPackageIntoWorkspace(pkg, "TapTap 云端", "acct1", saveSnapshot: true);

        Assert.Empty(ws.GetPendingChanges());

        ws.UpdateRecord("DesultorySignals.technoplanet", "IN", 1_000_000, 100.0f, 1);
        ws.ClearRecord("Rrharil.TeamGrimoire", "IN");

        // Re-create service simulating app restart
        var ws2 = new WorkspaceService(_db);
        var changes = ws2.GetPendingChanges();
        Assert.Equal(2, changes.Count(c => c.Kind == "record"));

        var recs = ws2.GetCurrentRecords();
        Assert.Equal(1_000_000, recs["DesultorySignals.technoplanet"]["IN"].Score);
        Assert.False(recs.ContainsKey("Rrharil.TeamGrimoire"));
    }

    [Fact]
    public void CloudMode_BlocksRelockingExceptGrade()
    {
        var pkg = BuildSampleCloudSave();
        var ws = new WorkspaceService(_db);
        ws.LoadCloudPackageIntoWorkspace(pkg, "TapTap 云端", "acct1", saveSnapshot: false);

        bool singleBlocked = ws.SetUnlock("single", "Introduction", 0, out string? err);
        Assert.False(singleBlocked);
        Assert.NotNull(err);

        // Grade key is allowed to toggle off
        ws.SetUnlock("grade", "DistortedFateINSGrade", 1, out _);
        bool gradeAllowed = ws.SetUnlock("grade", "DistortedFateINSGrade", 0, out _);
        Assert.True(gradeAllowed);
    }

    [Fact]
    public async Task SyncToCloud_AppliesDeletionsAndUploadsViaMockClient()
    {
        var pkg = BuildSampleCloudSave();
        var ws = new WorkspaceService(_db);
        ws.LoadCloudPackageIntoWorkspace(pkg, "TapTap 云端", "acct1", saveSnapshot: true);

        ws.UpdateRecord("DesultorySignals.technoplanet", "IN", 1_000_000, 100.0f, 1);
        ws.ClearRecord("Rrharil.TeamGrimoire", "IN");

        var mockClient = new FakeLeanCloudClient(pkg.RawZipBytes);
        var acct = new AccountRecord("acct1", "ryorin", "ryorin", "Introduction", "tok123", "save1", "2026-01-01");
        var target = new RemoteGameSave("save1", "acct1", "file1", "https://example.invalid/save", "2026-01-01", new SummaryData(), "{}");

        var res = await ws.SyncToCloudAsync(mockClient, acct, target);
        Assert.NotNull(mockClient.UploadedSaveBytes);
        Assert.Empty(ws.GetPendingChanges());

        var uploadedPkg = new CloudSavePackage(mockClient.UploadedSaveBytes!);
        Assert.Equal(1_000_000, uploadedPkg.GameRecord!["DesultorySignals.technoplanet"]["IN"].Score);
        Assert.False(uploadedPkg.GameRecord.ContainsKey("Rrharil.TeamGrimoire"));

        // Pre-upload snapshot created
        Assert.True(ws.ListSnapshots().Count >= 2);
    }

    [Fact]
    public async Task MediaBlob_WriteReadClearVacuum_AndSnapshotRestore_Work()
    {
        byte[] fakeJpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 };
        using (var conn = _db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO catalog_media(media_key, kind, mime_type, width, height, data, sha256, updated_at)
                VALUES('SongA', 'cover_thumb', 'image/jpeg', 112, 112, @d, 'abc', '2026-12-03T00:00:00Z');
                """;
            cmd.Parameters.AddWithValue("@d", fakeJpeg);
            cmd.ExecuteNonQuery();
        }

        var ws = new WorkspaceService(_db);
        var blob = ws.GetMediaBlob("SongA", "cover_thumb");
        Assert.NotNull(blob);
        Assert.Equal(fakeJpeg, blob!.Data);

        var pkg = BuildSampleCloudSave();
        ws.LoadCloudPackageIntoWorkspace(pkg, "TapTap 云端", "acct1", saveSnapshot: true);
        long snapId = ws.ListSnapshots()[0].Id;

        ws.UpdateRecord("DesultorySignals.technoplanet", "IN", 1_000_000, 100.0f, 1);
        Assert.NotEmpty(ws.GetPendingChanges());

        ws.RestoreSnapshotToWorking(snapId);
        var recs = ws.GetCurrentRecords();
        Assert.False(recs.ContainsKey("DesultorySignals.technoplanet"));
        Assert.True(recs.ContainsKey("Rrharil.TeamGrimoire"));

        var importer = new UPSM.Core.Apk.PhigrosApkImporter(_db);
        await importer.ClearCatalogAsync();
        Assert.Null(ws.GetMediaBlob("SongA", "cover_thumb"));
    }

    [Fact]
    public void Logout_And_ClearAllSaveData_WipesSaveTables_PreservesCatalogAndMedia()
    {
        byte[] fakeJpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 5, 6, 7, 8 };
        using (var conn = _db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO catalog_songs(
                    song_id, raw_songs_id, title, artist, illustrator,
                    ez_const, hd_const, in_const, at_const, charters_json, available_diffs_json, has_cover
                ) VALUES('SongA', 'SongA.0', 'Song A', 'Artist A', 'Illust A', 3.0, 8.0, 14.0, NULL, '{}', '["EZ","HD","IN"]', 1);
                INSERT INTO catalog_media(media_key, kind, mime_type, width, height, data, sha256, updated_at)
                VALUES('SongA', 'cover_thumb', 'image/jpeg', 112, 112, @d, 'def', '2026-12-03T00:00:00Z');
                """;
            cmd.Parameters.AddWithValue("@d", fakeJpeg);
            cmd.ExecuteNonQuery();
        }

        var ws = new WorkspaceService(_db);
        var acct = new AccountRecord("acct1", "ryorin", "ryorin", "Introduction", "tok123", "save1", "2026-01-01");
        ws.SaveAccount(acct);
        ws.LoadCloudPackageIntoWorkspace(BuildSampleCloudSave(), "TapTap 云端", "acct1", saveSnapshot: true);
        ws.UpdateRecord("DesultorySignals.technoplanet", "IN", 1_000_000, 100.0f, 1);

        Assert.NotNull(ws.GetActiveAccount());
        Assert.True(ws.GetWorkspaceStatus().HasLoadedSave);
        Assert.NotEmpty(ws.GetCurrentRecords());
        Assert.NotNull(ws.GetCurrentGameProgress());
        Assert.NotEmpty(ws.ListSnapshots());

        ws.Logout();

        Assert.Null(ws.GetActiveAccount());
        var status = ws.GetWorkspaceStatus();
        Assert.False(status.HasLoadedSave);
        Assert.Equal("none", status.Mode);
        Assert.Empty(ws.GetCurrentRecords());
        Assert.Null(ws.GetCurrentGameProgress());
        Assert.Empty(ws.ListSnapshots());

        // Catalog & media must survive logout
        Assert.True(ws.GetCatalogStats().HasCatalog);
        Assert.NotNull(ws.GetMediaBlob("SongA", "cover_thumb"));

        // Direct ClearAllSaveData preserves catalog too
        ws.LoadCloudPackageIntoWorkspace(BuildSampleCloudSave(), "TapTap 云端", "acct1", saveSnapshot: true);
        Assert.True(ws.GetWorkspaceStatus().HasLoadedSave);
        ws.ClearAllSaveData();
        Assert.False(ws.GetWorkspaceStatus().HasLoadedSave);
        Assert.True(ws.GetCatalogStats().HasCatalog);
        Assert.NotNull(ws.GetMediaBlob("SongA", "cover_thumb"));
    }

    [Fact]
    public void GetMediaBlob_ResolvesSuffixAndSongTitle_AndBlurHelperProducesJpeg()
    {
        using var bmp = new SkiaSharp.SKBitmap(64, 64);
        using (var canvas = new SkiaSharp.SKCanvas(bmp))
            canvas.Clear(SkiaSharp.SKColors.CornflowerBlue);
        using var img = SkiaSharp.SKImage.FromBitmap(bmp);
        using var pngData = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 90);
        byte[] samplePng = pngData.ToArray();

        using (var conn = _db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO catalog_songs(
                    song_id, raw_songs_id, title, artist, illustrator,
                    ez_const, hd_const, in_const, at_const, charters_json, available_diffs_json, has_cover
                ) VALUES('Glaciaxion.SunsetRay', 'Glaciaxion.SunsetRay.0', 'Glaciaxion', 'SunsetRay', 'Illust', 3.0, 8.0, 12.0, NULL, '{}', '["EZ","HD","IN"]', 1);
                INSERT INTO catalog_media(media_key, kind, mime_type, width, height, data, sha256, updated_at)
                VALUES('Glaciaxion.SunsetRay', 'cover_full', 'image/jpeg', 640, 338, @d, 'abc', '2026-12-03T00:00:00Z');
                INSERT INTO catalog_media(media_key, kind, mime_type, width, height, data, sha256, updated_at)
                VALUES('Find_Me', 'avatar', 'image/png', 112, 112, @d, 'def', '2026-12-03T00:00:00Z');
                """;
            cmd.Parameters.AddWithValue("@d", samplePng);
            cmd.ExecuteNonQuery();
        }

        var ws = new WorkspaceService(_db);
        Assert.NotNull(ws.GetMediaBlob("Glaciaxion.SunsetRay.0", "cover_full"));
        Assert.NotNull(ws.GetMediaBlob("Glaciaxion", "cover_full"));
        Assert.NotNull(ws.GetMediaBlob("avatar.find_me", "avatar"));

        byte[]? blurred = ImageBlurHelper.CreateBlurredJpeg(samplePng, sigma: 8f, targetWidth: 200, targetHeight: 100);
        Assert.NotNull(blurred);
        Assert.True(blurred!.Length > 100);
        Assert.Equal(0xFF, blurred[0]);
        Assert.Equal(0xD8, blurred[1]);
    }

    [Fact]
    public void AddressablesCatalogParser_ExpandsInternalIdPrefixes()
    {
        // Construct minimal valid Addressables ContentCatalogData with m_InternalIdPrefixes
        byte[] keyData;
        using (var kms = new MemoryStream())
        using (var kw = new BinaryWriter(kms))
        {
            kw.Write((byte)0); // AsciiString
            byte[] keyBytes = System.Text.Encoding.ASCII.GetBytes("Illustration.Glaciaxion.SunsetRay.0");
            kw.Write(keyBytes.Length);
            kw.Write(keyBytes);
            keyData = kms.ToArray();
        }

        byte[] bucketData;
        using (var bms = new MemoryStream())
        using (var bw = new BinaryWriter(bms))
        {
            bw.Write(2); // bucketCount
            bw.Write(0); bw.Write(1); bw.Write(0); // bucket 0 -> keyOffset 0, entry 0
            bw.Write(0); bw.Write(1); bw.Write(1); // bucket 1 -> dep bundle entry 1
            bucketData = bms.ToArray();
        }

        byte[] entryData;
        using (var ems = new MemoryStream())
        using (var ew = new BinaryWriter(ems))
        {
            ew.Write(2); // entryCount
            // entry 0: internalId=0 (asset path), depKeyIndex=1 (bucket 1)
            ew.Write(0); ew.Write(0); ew.Write(1); ew.Write(0); ew.Write(0); ew.Write(0); ew.Write(0);
            // entry 1: internalId=1 (prefixed bundle path)
            ew.Write(1); ew.Write(0); ew.Write(-1); ew.Write(0); ew.Write(0); ew.Write(0); ew.Write(0);
            entryData = ems.ToArray();
        }

        string json = System.Text.Json.JsonSerializer.Serialize(new
        {
            m_InternalIdPrefixes = new[] { "{UnityEngine.AddressableAssets.Addressables.RuntimePath}/Android/" },
            m_InternalIds = new[] { "Assets/Tracks/Glaciaxion/Illustration.png", "0#abcdef123456.bundle" },
            m_KeyDataString = Convert.ToBase64String(keyData),
            m_BucketDataString = Convert.ToBase64String(bucketData),
            m_EntryDataString = Convert.ToBase64String(entryData),
        });

        var mappings = UPSM.Core.Apk.AddressablesCatalogParser.Parse(json);
        Assert.Contains(mappings, m =>
            m.AssetKey == "Illustration.Glaciaxion.SunsetRay.0" &&
            m.BundleFileName == "abcdef123456.bundle");

        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Glaciaxion.SunsetRay.0"] = "Glaciaxion.SunsetRay",
            ["WhatdoyouwantmorethanaHappyending.Apo11oHALOprogramft安月名莉子大瀬良あい.0"] = "WhatdoyouwantmorethanaHappyending.Apo11oHALOprogramft安月名莉子大瀬良あい",
        };
        Assert.Equal(
            "Glaciaxion.SunsetRay",
            UPSM.Core.Apk.PhigrosApkImporter.ResolveSongIdFromAssetPath("Assets/Tracks/Glaciaxion.SunsetRay.0/Illustration.jpg", aliases));
        Assert.Equal(
            "WhatdoyouwantmorethanaHappyending.Apo11oHALOprogramft安月名莉子大瀬良あい",
            UPSM.Core.Apk.PhigrosApkImporter.ResolveSongIdFromAssetPath("Assets/Tracks/WhatdoyouwantmorethanaHappyending.Apo11oHALOprogramft安月名莉子大瀬良あい.0/Illustration_IN.jpg", aliases));
    }

    [Fact]
    public void UnlockedMediaQueries_ReturnOnlyUnlockedItemsInMatchingCategory()
    {
        using (var conn = _db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO catalog_avatars(name, has_image) VALUES ('AvatarUnlocked', 1), ('AvatarLocked', 1);
                INSERT INTO catalog_songs(song_id, raw_songs_id, title, artist, illustrator, has_cover)
                VALUES
                    ('Glaciaxion.SunsetRay', 'Glaciaxion.SunsetRay.0', 'Glaciaxion', 'Sunset Ray', '', 1),
                    ('Chronostasis.BlackY', 'Chronostasis.BlackY.0', 'Chronostasis', 'BlackY', '', 1);
                INSERT INTO catalog_unlocks(category, key_name, display_name, max_count)
                VALUES
                    ('illustration', 'Glaciaxion.SunsetRay.0', 'Glaciaxion.SunsetRay.0', 1),
                    ('illustration', 'Chronostasis.BlackY.0', 'Chronostasis.BlackY.0', 1),
                    ('avatar', 'AvatarUnlocked', 'AvatarUnlocked', 1),
                    ('avatar', 'AvatarLocked', 'AvatarLocked', 1);
                """;
            cmd.ExecuteNonQuery();
        }

        var ws = new WorkspaceService(_db);
        ws.LoadCloudPackageIntoWorkspace(BuildSampleCloudSave(), "TapTap 云端", "acct1", saveSnapshot: false);

        // Unlock only AvatarUnlocked (not AvatarLocked), and only Glaciaxion illustration (not Chronostasis)
        Assert.True(ws.SetUnlock("avatar", "AvatarUnlocked", 1, out _));
        Assert.True(ws.SetUnlock("illustration", "Glaciaxion.SunsetRay.0", 1, out _));
        Assert.True(ws.SetUnlock("single", "Chronostasis.BlackY.0", 1, out _));

        var avatars = ws.GetUnlockedAvatarNames();
        Assert.Contains("AvatarUnlocked", avatars, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("AvatarLocked", avatars, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("Glaciaxion.SunsetRay.0", avatars, StringComparer.OrdinalIgnoreCase);

        var illustrations = ws.GetUnlockedIllustrationEntries();
        Assert.Contains(illustrations, i =>
            i.Key == "Glaciaxion.SunsetRay.0" &&
            i.DisplayName == "Glaciaxion" &&
            i.CoverMediaKey == "Glaciaxion.SunsetRay");
        Assert.DoesNotContain(illustrations, i => i.Key == "Chronostasis.BlackY.0");
        Assert.DoesNotContain(illustrations, i => i.Key == "AvatarUnlocked");
    }

    [Fact]
    public void AutoCheckUpdatesSetting_DefaultsTrueAndPersists()
    {
        var ws = new WorkspaceService(_db);
        Assert.True(ws.GetAutoCheckUpdates());

        ws.SetAutoCheckUpdates(false);
        Assert.False(new WorkspaceService(_db).GetAutoCheckUpdates());

        ws.SetAutoCheckUpdates(true);
        Assert.True(new WorkspaceService(_db).GetAutoCheckUpdates());
    }

    [Fact]
    public void DiscardPendingChanges_RevertsRecordsUnlocksAndProfileToBase()
    {
        var ws = new WorkspaceService(_db);
        ws.LoadCloudPackageIntoWorkspace(BuildSampleCloudSave(), "TapTap 云端", "acct1", saveSnapshot: false);

        ws.UpdateRecord("DesultorySignals.technoplanet", "IN", 1_000_000, 100.0f, 1);
        ws.ClearRecord("Rrharil.TeamGrimoire", "IN");
        Assert.True(ws.SetUnlock("single", "Spasmodic.姜米條.0", 1, out _));

        var user = ws.GetCurrentUserProfile();
        user.SelfIntro = "Modified bio";
        ws.UpdateUserProfile(user);

        var settings = ws.GetCurrentSettings();
        settings.DeviceName = "ModifiedDevice";
        ws.UpdateSettings(settings);

        var gp = ws.GetCurrentGameProgress()!;
        gp.ChallengeModeRank = 555;
        ws.UpdateGameProgress(gp);

        Assert.NotEmpty(ws.GetPendingChanges());

        int discarded = ws.DiscardPendingChanges();
        Assert.True(discarded >= 6);
        Assert.Empty(ws.GetPendingChanges());

        var recs = ws.GetCurrentRecords();
        Assert.False(recs.ContainsKey("DesultorySignals.technoplanet"));
        Assert.Equal(980_000, recs["Rrharil.TeamGrimoire"]["IN"].Score);
        Assert.DoesNotContain(ws.GetUnlockItems("single"), u => u.KeyName == "Spasmodic.姜米條.0" && u.IsUnlocked);
        Assert.Equal(string.Empty, ws.GetCurrentUserProfile().SelfIntro);
        Assert.Equal("Phigros", ws.GetCurrentSettings().DeviceName);
        Assert.Equal(552, ws.GetCurrentGameProgress()!.ChallengeModeRank);
    }

    private static CloudSavePackage BuildSampleCloudSave()
    {
        var records = new Dictionary<string, Dictionary<string, ChartScoreRecord>>
        {
            ["Rrharil.TeamGrimoire"] = new()
            {
                ["IN"] = new ChartScoreRecord { Score = 980_000, Acc = 98.5f, Fc = 0 }
            }
        };
        var gk = new GameKeyData
        {
            LanotaReadKeys = new int[6],
            CamelliaReadKey = new int[8],
            SideStory4BeginReadKey = 0,
            OldScoreClearedV390 = 1,
            KeyList = new() { ["Introduction"] = GameKeyEntry.FromSlots(new[] { 0, 1, 0, 1, 1 }) }
        };
        var gp = new GameProgressData { ChallengeModeRank = 552, Money = new[] { 10, 0, 0, 0, 0 } };

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte ver, byte[] payload)
            {
                var e = zip.CreateEntry(name);
                using var s = e.Open();
                s.WriteByte(ver);
                s.Write(PhiCrypto.EncryptCloudBytes(payload));
            }
            Add("gameKey", 3, PhiStructCodec.BuildGameKey(3, gk));
            Add("gameProgress", 1, PhiStructCodec.BuildGameProgress(1, gp));
            Add("gameRecord", 1, PhiStructCodec.BuildGameRecord(1, records));
            Add("settings", 1, PhiStructCodec.BuildSettings(1, new SettingsData()));
            Add("user", 1, PhiStructCodec.BuildUser(1, new UserProfileData()));
        }
        return new CloudSavePackage(ms.ToArray());
    }

    private sealed class FakeLeanCloudClient : ILeanCloudClient
    {
        private readonly byte[] _remoteBytes;
        public byte[]? UploadedSaveBytes { get; private set; }

        public FakeLeanCloudClient(byte[] remoteBytes) => _remoteBytes = remoteBytes;

        public Task<CloudUserProfile> GetCurrentUserAsync(string sessionToken, CancellationToken ct = default) =>
            Task.FromResult(new CloudUserProfile("acct1", "ryorin", "ryorin", "{}"));

        public Task UpdateNicknameAsync(string sessionToken, string userObjectId, string nickname, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<RemoteGameSave>> ReadRemoteSavesAsync(string sessionToken, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RemoteGameSave>>(Array.Empty<RemoteGameSave>());

        public Task<byte[]> DownloadSaveBytesAsync(string fileUrl, CancellationToken ct = default) =>
            Task.FromResult(_remoteBytes);

        public Task<CloudUploadResult> UploadSaveAsync(string sessionToken, byte[] saveBytes, byte[] summaryBytes, RemoteGameSave targetProfile, CancellationToken ct = default)
        {
            UploadedSaveBytes = saveBytes;
            return Task.FromResult(new CloudUploadResult("newfile1", "2026-12-03T00:00:00Z", "ok"));
        }
    }
}
