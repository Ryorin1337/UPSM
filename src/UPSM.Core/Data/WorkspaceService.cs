using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using UPSM.Core.Analytics;
using UPSM.Core.Binary;
using UPSM.Core.Cloud;
using UPSM.Core.Crypto;
using UPSM.Core.Save;

namespace UPSM.Core.Data;

public sealed record AccountRecord(
    string ObjectId,
    string Username,
    string Nickname,
    string Avatar,
    string SessionToken,
    string? SelectedSaveId,
    string? SaveUpdatedAt);

public sealed record WorkspaceStatus(
    string Mode,
    string? AccountId,
    string SourceLabel,
    bool IsCloudSave,
    bool ProgressSupported,
    string? ProgressError,
    bool HasLoadedSave,
    int PendingChangeCount);

public sealed record UnlockItemRow(
    string Category,
    string KeyName,
    string DisplayName,
    int MaxCount,
    int BaseCount,
    int Count,
    int TextCount)
{
    public bool IsUnlocked => Count >= MaxCount;
    public bool IsPartial => Count > 0 && Count < MaxCount;
}

public sealed record SnapshotSummary(
    long Id,
    string SourceKind,
    string Note,
    double Rks,
    string CreatedAt);

public sealed record PendingChangeItem(
    string Kind,
    string Title,
    string Detail,
    double RksDelta,
    string? SongId = null,
    string? Diff = null);

public sealed record MergeComparisonItem(
    string Id,
    string Kind,
    string Title,
    string Detail,
    bool DefaultSelected,
    string? SongId,
    string? Diff,
    int? NewScore,
    float? NewAcc,
    int? NewFc,
    string? Category,
    string? KeyName,
    int? NewCount);

public sealed record MediaBlob(
    byte[] Data,
    string MimeType,
    int Width,
    int Height);

public sealed record CatalogStats(
    bool HasCatalog,
    string Version,
    int TotalSongs,
    int SinglesCount,
    int CollectionsCount,
    int IllustrationsCount,
    int AvatarsCount);

/// <summary>
/// Central SQLite-backed state manager for UPSM NextGen (cloud-first workspace,
/// staged diffs, catalog queries, BLOB media lookup, snapshots, and cloud sync).
/// </summary>
public sealed class WorkspaceService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly UpsmDbContext _db;

    public WorkspaceService(UpsmDbContext db)
    {
        _db = db;
    }

    // ------------------------------------------------------------------
    //  Meta & Accounts
    // ------------------------------------------------------------------

    public string? GetMeta(string key)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM app_meta WHERE key = @k";
        cmd.Parameters.AddWithValue("@k", key);
        return cmd.ExecuteScalar() as string;
    }

    public void SetMeta(string key, string value)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO app_meta(key, value) VALUES(@k, @v)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("@k", key);
        cmd.Parameters.AddWithValue("@v", value);
        cmd.ExecuteNonQuery();
    }

    public void SaveAccount(AccountRecord account)
    {
        byte[] encrypted = CredentialProtector.Protect(account.SessionToken);
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO accounts(
                    object_id, nickname, username, avatar, encrypted_token,
                    selected_save_id, save_updated_at, raw_profile_json, last_login_at
                ) VALUES(@oid, @nick, @user, @av, @tok, @sid, @uat, '{}', @now)
                ON CONFLICT(object_id) DO UPDATE SET
                    nickname = excluded.nickname,
                    username = excluded.username,
                    avatar = excluded.avatar,
                    encrypted_token = excluded.encrypted_token,
                    selected_save_id = excluded.selected_save_id,
                    save_updated_at = excluded.save_updated_at,
                    last_login_at = excluded.last_login_at;
                """;
            cmd.Parameters.AddWithValue("@oid", account.ObjectId);
            cmd.Parameters.AddWithValue("@nick", account.Nickname);
            cmd.Parameters.AddWithValue("@user", account.Username);
            cmd.Parameters.AddWithValue("@av", account.Avatar);
            cmd.Parameters.AddWithValue("@tok", encrypted);
            cmd.Parameters.AddWithValue("@sid", (object?)account.SelectedSaveId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@uat", (object?)account.SaveUpdatedAt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }

        using (var meta = conn.CreateCommand())
        {
            meta.Transaction = tx;
            meta.CommandText = """
                INSERT INTO app_meta(key, value) VALUES('active_account_id', @oid)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            meta.Parameters.AddWithValue("@oid", account.ObjectId);
            meta.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public AccountRecord? GetActiveAccount()
    {
        string? activeId = GetMeta("active_account_id");
        if (string.IsNullOrEmpty(activeId)) return null;

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT object_id, username, nickname, avatar, encrypted_token, selected_save_id, save_updated_at
            FROM accounts WHERE object_id = @oid
            """;
        cmd.Parameters.AddWithValue("@oid", activeId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;

        byte[] encTok = (byte[])reader[4];
        string token;
        try
        {
            token = CredentialProtector.Unprotect(encTok);
        }
        catch
        {
            return null;
        }

        return new AccountRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            token,
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6));
    }

    public void Logout()
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                DELETE FROM app_meta WHERE key = 'active_account_id';
                DELETE FROM accounts;
                """;
            cmd.ExecuteNonQuery();
        }
        ClearAllSaveDataInTx(conn, tx);
        tx.Commit();
    }

    /// <summary>
    /// Deletes all player save data (records, unlocks, profile/progress, and snapshots)
    /// while preserving the imported APK catalog and media BLOBs.
    /// </summary>
    public void ClearAllSaveData()
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        ClearAllSaveDataInTx(conn, tx);
        tx.Commit();
    }

    private static void ClearAllSaveDataInTx(SqliteConnection conn, SqliteTransaction tx)
    {
        ClearWorkingTables(conn, tx);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM save_snapshots;
            UPDATE working_state SET
                mode = 'none',
                account_id = NULL,
                source_label = '',
                base_snapshot_id = NULL,
                is_cloud_save = 0,
                progress_supported = 0,
                progress_error = NULL,
                base_raw_zip = NULL,
                updated_at = @now
            WHERE id = 1;
            """;
        cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------
    //  Catalog & Media BLOBs
    // ------------------------------------------------------------------

    public CatalogStats GetCatalogStats()
    {
        using var conn = _db.OpenConnection();
        int Count(string sql)
        {
            using var c = conn.CreateCommand();
            c.CommandText = sql;
            return Convert.ToInt32(c.ExecuteScalar() ?? 0);
        }

        int songs = Count("SELECT COUNT(*) FROM catalog_songs");
        int singles = Count("SELECT COUNT(*) FROM catalog_unlocks WHERE category = 'single'");
        int cols = Count("SELECT COUNT(*) FROM catalog_unlocks WHERE category = 'collection'");
        int illusts = Count("SELECT COUNT(*) FROM catalog_unlocks WHERE category = 'illustration'");
        int avatars = Count("SELECT COUNT(*) FROM catalog_avatars");
        string version = GetMeta("catalog_version") ?? "未导入 APK";
        return new CatalogStats(songs > 0, version, songs, singles, cols, illusts, avatars);
    }

    public Dictionary<string, CatalogSongInfo> GetCatalogSongs()
    {
        var result = new Dictionary<string, CatalogSongInfo>(StringComparer.Ordinal);
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT song_id, raw_songs_id, title, artist, illustrator,
                   ez_const, hd_const, in_const, at_const, charters_json, available_diffs_json
            FROM catalog_songs
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string sid = r.GetString(0);
            var diffs = new Dictionary<string, double>(StringComparer.Ordinal);
            if (!r.IsDBNull(5)) diffs["EZ"] = r.GetDouble(5);
            if (!r.IsDBNull(6)) diffs["HD"] = r.GetDouble(6);
            if (!r.IsDBNull(7)) diffs["IN"] = r.GetDouble(7);
            if (!r.IsDBNull(8)) diffs["AT"] = r.GetDouble(8);

            var charters = JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(9)) ?? new();
            var avail = JsonSerializer.Deserialize<List<string>>(r.GetString(10)) ?? new() { "EZ", "HD", "IN" };

            result[sid] = new CatalogSongInfo(
                sid, r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                diffs, charters, avail);
        }
        return result;
    }

    public Dictionary<string, IReadOnlyDictionary<string, double>> GetDiffMap()
    {
        var songs = GetCatalogSongs();
        var map = new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.Ordinal);
        foreach (var (sid, info) in songs)
        {
            string bare = sid.EndsWith(".0", StringComparison.Ordinal) ? sid[..^2] : sid;
            map[bare] = info.Difficulties;
            map[bare + ".0"] = info.Difficulties;
        }
        return map;
    }

    public List<string> GetCatalogAvatarNames()
    {
        var list = new List<string>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM catalog_avatars ORDER BY name COLLATE NOCASE";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    public List<string> GetUnlockedAvatarNames()
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var conn = _db.OpenConnection();

        var canonical = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var catCmd = conn.CreateCommand())
        {
            catCmd.CommandText = "SELECT name FROM catalog_avatars";
            using var cr = catCmd.ExecuteReader();
            while (cr.Read())
            {
                string name = cr.GetString(0);
                canonical.TryAdd(name, name);
            }
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT key_name
            FROM working_unlocks
            WHERE category = 'avatar' AND count > 0
            ORDER BY key_name COLLATE NOCASE
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string rawKey = r.GetString(0);
            string resolved = canonical.TryGetValue(rawKey, out string? catName) ? catName : rawKey;
            if (seen.Add(resolved))
                result.Add(resolved);
        }
        return result;
    }

    public List<string> GetCatalogIllustrationKeys()
    {
        var list = new List<string>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT key_name FROM catalog_unlocks WHERE category = 'illustration' ORDER BY key_name COLLATE NOCASE";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    public (string Key, string DisplayName, string CoverMediaKey) ResolveIllustrationEntry(string key)
    {
        var songs = GetCatalogSongs();
        return ResolveIllustrationEntryCore(key, songs);
    }

    public List<(string Key, string DisplayName, string CoverMediaKey)> GetCatalogIllustrationEntries()
    {
        var songs = GetCatalogSongs();
        var lookup = BuildSongLookup(songs);
        var list = new List<(string Key, string DisplayName, string CoverMediaKey)>();
        foreach (string key in GetCatalogIllustrationKeys())
        {
            list.Add(ResolveIllustrationEntryWithLookup(key, lookup));
        }
        return list;
    }

    public List<(string Key, string DisplayName, string CoverMediaKey)> GetUnlockedIllustrationEntries()
    {
        var songs = GetCatalogSongs();
        var lookup = BuildSongLookup(songs);
        var list = new List<(string Key, string DisplayName, string CoverMediaKey)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT key_name
            FROM working_unlocks
            WHERE category = 'illustration' AND count > 0
            ORDER BY key_name COLLATE NOCASE
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string key = r.GetString(0);
            if (!seen.Add(key)) continue;
            list.Add(ResolveIllustrationEntryWithLookup(key, lookup));
        }
        return list;
    }

    private sealed record SongLookupMaps(
        Dictionary<string, CatalogSongInfo> ByRawId,
        Dictionary<string, CatalogSongInfo> ByBareId,
        Dictionary<string, CatalogSongInfo> ByTitle);

    private static SongLookupMaps BuildSongLookup(Dictionary<string, CatalogSongInfo> songs)
    {
        var byRawId = new Dictionary<string, CatalogSongInfo>(StringComparer.OrdinalIgnoreCase);
        var byBareId = new Dictionary<string, CatalogSongInfo>(StringComparer.OrdinalIgnoreCase);
        var byTitle = new Dictionary<string, CatalogSongInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in songs.Values)
        {
            byRawId.TryAdd(s.RawSongsId, s);
            byBareId.TryAdd(s.SongId, s);
            byTitle.TryAdd(s.Title, s);
        }
        return new SongLookupMaps(byRawId, byBareId, byTitle);
    }

    private static (string Key, string DisplayName, string CoverMediaKey) ResolveIllustrationEntryCore(
        string key, Dictionary<string, CatalogSongInfo> songs) =>
        ResolveIllustrationEntryWithLookup(key, BuildSongLookup(songs));

    private static (string Key, string DisplayName, string CoverMediaKey) ResolveIllustrationEntryWithLookup(
        string key, SongLookupMaps lookup)
    {
        string bare = key.EndsWith(".0", StringComparison.Ordinal) ? key[..^2] : key;
        if (lookup.ByRawId.TryGetValue(key, out var m) ||
            lookup.ByBareId.TryGetValue(bare, out m) ||
            lookup.ByTitle.TryGetValue(key, out m) ||
            lookup.ByTitle.TryGetValue(bare, out m))
        {
            return (key, m.Title, m.SongId);
        }
        return (key, key, bare);
    }

    public MediaBlob? GetMediaBlob(string mediaKey, string kind)
    {
        if (string.IsNullOrEmpty(mediaKey)) return null;

        using var conn = _db.OpenConnection();
        MediaBlob? QueryExact(string key, bool nocase = false)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = nocase
                ? "SELECT data, mime_type, width, height FROM catalog_media WHERE media_key = @k COLLATE NOCASE AND kind = @kind LIMIT 1"
                : "SELECT data, mime_type, width, height FROM catalog_media WHERE media_key = @k AND kind = @kind";
            cmd.Parameters.AddWithValue("@k", key);
            cmd.Parameters.AddWithValue("@kind", kind);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new MediaBlob((byte[])r[0], r.GetString(1), r.GetInt32(2), r.GetInt32(3));
        }

        var exact = QueryExact(mediaKey);
        if (exact is not null) return exact;

        if (kind is "cover_thumb" or "cover_full")
        {
            string bare = mediaKey.EndsWith(".0", StringComparison.Ordinal) ? mediaKey[..^2] : mediaKey;
            if (!string.Equals(bare, mediaKey, StringComparison.Ordinal))
            {
                var bareHit = QueryExact(bare);
                if (bareHit is not null) return bareHit;
            }

            using var lookup = conn.CreateCommand();
            lookup.CommandText = """
                SELECT song_id FROM catalog_songs
                WHERE raw_songs_id = @k OR song_id = @bare OR title = @k COLLATE NOCASE
                LIMIT 1
                """;
            lookup.Parameters.AddWithValue("@k", mediaKey);
            lookup.Parameters.AddWithValue("@bare", bare);
            if (lookup.ExecuteScalar() is string resolvedSongId)
            {
                var songHit = QueryExact(resolvedSongId);
                if (songHit is not null) return songHit;
            }
        }
        else if (kind == "avatar")
        {
            string trimmed = mediaKey.StartsWith("avatar.", StringComparison.OrdinalIgnoreCase)
                ? mediaKey["avatar.".Length..]
                : mediaKey;
            var hit = QueryExact(trimmed, nocase: true);
            if (hit is not null) return hit;
        }

        return null;
    }

    // ------------------------------------------------------------------
    //  Loading Saves into Working Workspace
    // ------------------------------------------------------------------

    public void LoadCloudPackageIntoWorkspace(
        CloudSavePackage pkg,
        string sourceLabel,
        string? accountId,
        bool saveSnapshot,
        string snapshotKind = "cloud_pull",
        string snapshotNote = "云端拉取备份")
    {
        var diffMap = GetDiffMap();
        double rks = RksAnalyzer.ComputePlayerRks(
            pkg.GameRecord ?? new Dictionary<string, Dictionary<string, ChartScoreRecord>>(),
            diffMap);

        long? snapId = null;
        if (saveSnapshot)
        {
            snapId = InsertSnapshot(accountId, snapshotKind, snapshotNote, rks, pkg.RawZipBytes);
        }

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        ClearWorkingTables(conn, tx);

        using (var ws = conn.CreateCommand())
        {
            ws.Transaction = tx;
            ws.CommandText = """
                UPDATE working_state SET
                    mode = @mode,
                    account_id = @aid,
                    source_label = @lbl,
                    base_snapshot_id = @sid,
                    is_cloud_save = 1,
                    progress_supported = @ps,
                    progress_error = @pe,
                    base_raw_zip = @zip,
                    updated_at = @now
                WHERE id = 1;
                """;
            ws.Parameters.AddWithValue("@mode", "cloud");
            ws.Parameters.AddWithValue("@aid", (object?)accountId ?? DBNull.Value);
            ws.Parameters.AddWithValue("@lbl", sourceLabel);
            ws.Parameters.AddWithValue("@sid", (object?)snapId ?? DBNull.Value);
            ws.Parameters.AddWithValue("@ps", pkg.ProgressSupported ? 1 : 0);
            ws.Parameters.AddWithValue("@pe", (object?)pkg.ProgressError ?? DBNull.Value);
            ws.Parameters.AddWithValue("@zip", pkg.RawZipBytes);
            ws.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
            ws.ExecuteNonQuery();
        }

        // working_records
        if (pkg.GameRecord is not null)
        {
            foreach (var (sid, diffs) in pkg.GameRecord)
            {
                string bare = sid.EndsWith(".0", StringComparison.Ordinal) ? sid[..^2] : sid;
                foreach (var (diff, rec) in diffs)
                {
                    InsertWorkingRecord(conn, tx, bare, diff, rec.Score, rec.Acc, rec.Fc);
                }
            }
        }

        // working_unlocks
        if (pkg.GameKey is { } gk)
        {
            foreach (var (keyName, entry) in gk.KeyList)
            {
                int[] slots = entry.ToSlots();
                int textCount = slots[LocalSaveCodec.SlotCollectionRead];
                if (slots[LocalSaveCodec.SlotSingle] > 0)
                    UpsertWorkingUnlockBase(conn, tx, "single", keyName, 1, 0);
                if (slots[LocalSaveCodec.SlotCollection] > 0 || textCount > 0)
                    UpsertWorkingUnlockBase(conn, tx, "collection", keyName, slots[LocalSaveCodec.SlotCollection], textCount);
                if (slots[LocalSaveCodec.SlotIllustration] > 0)
                    UpsertWorkingUnlockBase(conn, tx, "illustration", keyName, 1, 0);
                if (slots[LocalSaveCodec.SlotAvatar] > 0)
                    UpsertWorkingUnlockBase(conn, tx, "avatar", keyName, 1, 0);
            }
        }

        // Also seed grade unlocks from gameProgress
        if (pkg.GameProgress is { } gp)
        {
            for (int i = 0; i < LocalBridge.FlagOfSongRecordKey.Length && i < gp.FlagOfSongRecordKey.Length; i++)
            {
                if (gp.FlagOfSongRecordKey[i] != 0)
                    UpsertWorkingUnlockBase(conn, tx, "grade", $"{LocalBridge.FlagOfSongRecordKey[i]}INSGrade", 1, 0);
            }
            if (gp.FlagOfSongRecordKeyTakumi is not null)
            {
                for (int i = 0; i < LocalBridge.FlagOfSongRecordKeyTakumi.Length && i < gp.FlagOfSongRecordKeyTakumi.Length; i++)
                {
                    if (LocalBridge.FlagOfSongRecordKeyTakumi[i] is { } nm && gp.FlagOfSongRecordKeyTakumi[i] != 0)
                        UpsertWorkingUnlockBase(conn, tx, "grade", $"{nm}INSGrade", 1, 0);
                }
            }
        }

        // working_profile: user, settings, gameProgress, gameKey_extra
        SaveWorkingProfileSection(conn, tx, "user",
            JsonSerializer.Serialize(pkg.User ?? new UserProfileData(), JsonOpts),
            pkg.Versions.GetValueOrDefault("user", 1),
            pkg.RawEntries.GetValueOrDefault("user"));

        SaveWorkingProfileSection(conn, tx, "settings",
            JsonSerializer.Serialize(pkg.Settings ?? new SettingsData(), JsonOpts),
            pkg.Versions.GetValueOrDefault("settings", 1),
            pkg.RawEntries.GetValueOrDefault("settings"));

        if (pkg.GameProgress is not null)
        {
            SaveWorkingProfileSection(conn, tx, "gameProgress",
                JsonSerializer.Serialize(pkg.GameProgress, JsonOpts),
                pkg.Versions.GetValueOrDefault("gameProgress", 6),
                pkg.RawEntries.GetValueOrDefault("gameProgress"));
        }
        else if (pkg.RawEntries.TryGetValue("gameProgress", out var rawGp))
        {
            SaveWorkingProfileSection(conn, tx, "gameProgress",
                "null",
                pkg.Versions.GetValueOrDefault("gameProgress", 0),
                rawGp);
        }

        if (pkg.GameKey is not null)
        {
            var extraKey = new GameKeyData
            {
                LanotaReadKeys = pkg.GameKey.LanotaReadKeys,
                CamelliaReadKey = pkg.GameKey.CamelliaReadKey,
                SideStory4BeginReadKey = pkg.GameKey.SideStory4BeginReadKey,
                OldScoreClearedV390 = pkg.GameKey.OldScoreClearedV390,
            };
            SaveWorkingProfileSection(conn, tx, "gameKey_extra",
                JsonSerializer.Serialize(extraKey, JsonOpts),
                pkg.Versions.GetValueOrDefault("gameKey", 3),
                pkg.RawEntries.GetValueOrDefault("gameKey"));
        }

        tx.Commit();
    }

    //  Reading Working State
    // ------------------------------------------------------------------

    public WorkspaceStatus GetWorkspaceStatus()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT mode, account_id, source_label, is_cloud_save, progress_supported, progress_error
            FROM working_state WHERE id = 1
            """;
        using var r = cmd.ExecuteReader();
        if (!r.Read())
            return new WorkspaceStatus("none", null, string.Empty, false, false, null, false, 0);

        string mode = r.GetString(0);
        string? accountId = r.IsDBNull(1) ? null : r.GetString(1);
        string label = r.GetString(2);
        bool isCloud = r.GetInt32(3) != 0;
        bool progSup = r.GetInt32(4) != 0;
        string? progErr = r.IsDBNull(5) ? null : r.GetString(5);
        int changes = mode == "none" ? 0 : GetPendingChanges().Count;

        return new WorkspaceStatus(mode, accountId, label, isCloud, progSup, progErr, mode != "none", changes);
    }

    public Dictionary<string, Dictionary<string, ChartScoreRecord>> GetCurrentRecords()
    {
        var records = new Dictionary<string, Dictionary<string, ChartScoreRecord>>(StringComparer.Ordinal);
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT song_id, diff, score, acc, fc FROM working_records WHERE is_deleted = 0 AND score IS NOT NULL";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string sid = r.GetString(0);
            string diff = r.GetString(1);
            if (!records.TryGetValue(sid, out var songMap))
                records[sid] = songMap = new(StringComparer.Ordinal);
            songMap[diff] = new ChartScoreRecord
            {
                Score = r.GetInt32(2),
                Acc = (float)r.GetDouble(3),
                Fc = r.GetInt32(4),
            };
        }
        return records;
    }

    public Dictionary<string, Dictionary<string, ChartScoreRecord>> GetBaseRecords()
    {
        var records = new Dictionary<string, Dictionary<string, ChartScoreRecord>>(StringComparer.Ordinal);
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT song_id, diff, base_score, base_acc, base_fc FROM working_records WHERE base_score IS NOT NULL";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string sid = r.GetString(0);
            string diff = r.GetString(1);
            if (!records.TryGetValue(sid, out var songMap))
                records[sid] = songMap = new(StringComparer.Ordinal);
            songMap[diff] = new ChartScoreRecord
            {
                Score = r.GetInt32(2),
                Acc = (float)r.GetDouble(3),
                Fc = r.GetInt32(4),
            };
        }
        return records;
    }

    public List<UnlockItemRow> GetUnlockItems(string category)
    {
        var rows = new List<UnlockItemRow>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT c.category, c.key_name, c.display_name, c.max_count,
                   COALESCE(w.base_count, 0), COALESCE(w.count, 0), COALESCE(w.text_count, 0)
            FROM catalog_unlocks c
            LEFT JOIN working_unlocks w ON w.category = c.category AND w.key_name = c.key_name
            WHERE c.category = @cat
            UNION ALL
            SELECT w.category, w.key_name, w.key_name AS display_name, MAX(1, w.count) AS max_count,
                   w.base_count, w.count, w.text_count
            FROM working_unlocks w
            WHERE w.category = @cat
              AND NOT EXISTS (SELECT 1 FROM catalog_unlocks c WHERE c.category = w.category AND c.key_name = w.key_name)
            ORDER BY 3 COLLATE NOCASE;
            """;
        cmd.Parameters.AddWithValue("@cat", category);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            int max = r.GetInt32(3);
            int baseCnt = Math.Min(r.GetInt32(4), max);
            int cnt = Math.Min(r.GetInt32(5), max);
            int txtCnt = Math.Min(r.GetInt32(6), max);
            rows.Add(new UnlockItemRow(r.GetString(0), r.GetString(1), r.GetString(2), max, baseCnt, cnt, txtCnt));
        }
        return rows;
    }

    public UserProfileData GetCurrentUserProfile() =>
        ReadProfileSection<UserProfileData>("user") ?? new UserProfileData();

    public SettingsData GetCurrentSettings() =>
        ReadProfileSection<SettingsData>("settings") ?? new SettingsData();

    public GameProgressData? GetCurrentGameProgress() =>
        ReadProfileSection<GameProgressData>("gameProgress");

    private T? ReadProfileSection<T>(string section) where T : class
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT current_json FROM working_profile WHERE section = @s";
        cmd.Parameters.AddWithValue("@s", section);
        string? json = cmd.ExecuteScalar() as string;
        if (string.IsNullOrEmpty(json) || json == "null") return null;
        return JsonSerializer.Deserialize<T>(json);
    }

    // ------------------------------------------------------------------
    //  Mutations (Staged in SQLite)
    // ------------------------------------------------------------------

    public void UpdateRecord(string songId, string diff, int score, float acc, int fc)
    {
        string bare = songId.EndsWith(".0", StringComparison.Ordinal) ? songId[..^2] : songId;
        int clampedScore = Math.Clamp(score, 0, 1_000_000);
        float clampedAcc = Math.Clamp(acc, 0f, 100f);
        int finalFc = (fc != 0 || clampedScore == 1_000_000) ? 1 : 0;

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO working_records(song_id, diff, base_score, base_acc, base_fc, score, acc, fc, is_deleted)
                VALUES(@sid, @diff, NULL, NULL, NULL, @sc, @acc, @fc, 0)
                ON CONFLICT(song_id, diff) DO UPDATE SET
                    score = excluded.score,
                    acc = excluded.acc,
                    fc = excluded.fc,
                    is_deleted = 0;
                """;
            cmd.Parameters.AddWithValue("@sid", bare);
            cmd.Parameters.AddWithValue("@diff", diff);
            cmd.Parameters.AddWithValue("@sc", clampedScore);
            cmd.Parameters.AddWithValue("@acc", clampedAcc);
            cmd.Parameters.AddWithValue("@fc", finalFc);
            cmd.ExecuteNonQuery();
        }

        // Auto-unlock single + grade key matching save_parser.py
        string? title = null;
        using (var tcmd = conn.CreateCommand())
        {
            tcmd.Transaction = tx;
            tcmd.CommandText = "SELECT title FROM catalog_songs WHERE song_id = @sid";
            tcmd.Parameters.AddWithValue("@sid", bare);
            title = tcmd.ExecuteScalar() as string;
        }
        title ??= RksAnalyzer.ParseSongId(bare).Title;

        if (!string.IsNullOrEmpty(title))
        {
            EnsureWorkingUnlockAtLeast(conn, tx, "single", title, 1);
            if (diff is "IN" or "AT")
            {
                string stem = LocalSaveCodec.GradeKeyTitle(title);
                if (!string.IsNullOrEmpty(stem))
                    EnsureWorkingUnlockAtLeast(conn, tx, "grade", $"{stem}{diff}SGrade", 1);
            }
        }

        TouchWorkingState(conn, tx);
        tx.Commit();
    }

    public void ClearRecord(string songId, string diff)
    {
        string bare = songId.EndsWith(".0", StringComparison.Ordinal) ? songId[..^2] : songId;
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE working_records
                SET score = NULL, acc = NULL, fc = NULL, is_deleted = 1
                WHERE song_id = @sid AND diff = @diff;
                DELETE FROM working_records
                WHERE song_id = @sid AND diff = @diff AND base_score IS NULL;
                """;
            cmd.Parameters.AddWithValue("@sid", bare);
            cmd.Parameters.AddWithValue("@diff", diff);
            cmd.ExecuteNonQuery();
        }
        TouchWorkingState(conn, tx);
        tx.Commit();
    }

    public int BatchUpdateRecords(
        string diffTarget,
        string presetId,
        int? customScore = null,
        float? customAcc = null,
        int? customFc = null,
        IReadOnlyCollection<string>? songIds = null)
    {
        var preset = RksAnalyzer.RatingPresets.FirstOrDefault(p => p.Id == presetId)
            ?? RksAnalyzer.RatingPresets[0];
        int score = customScore ?? preset.Score;
        float acc = customAcc ?? preset.Acc;
        int fc = customFc ?? preset.Fc;

        var catalog = GetCatalogSongs();
        var current = GetCurrentRecords();
        var targets = songIds is not null
            ? songIds.Select(s => s.EndsWith(".0", StringComparison.Ordinal) ? s[..^2] : s).Distinct(StringComparer.Ordinal).ToList()
            : catalog.Keys.Concat(current.Keys).Distinct(StringComparer.Ordinal).ToList();

        int count = 0;
        foreach (string sid in targets)
        {
            IReadOnlyList<string> avail = catalog.TryGetValue(sid, out var meta)
                ? meta.AvailableDiffs
                : RksAnalyzer.AllDifficulties;

            IEnumerable<string> diffs = RksAnalyzer.AllDifficulties.Contains(diffTarget)
                ? ((avail.Contains(diffTarget) || current.ContainsKey(sid)) ? new[] { diffTarget } : Array.Empty<string>())
                : avail.Where(d => RksAnalyzer.AllDifficulties.Contains(d));

            foreach (string d in diffs)
            {
                UpdateRecord(sid, d, score, acc, fc);
                count++;
            }
        }
        return count;
    }

    public void AddSongEntry(string songId)
    {
        string bare = songId.Trim();
        if (bare.EndsWith(".0", StringComparison.Ordinal)) bare = bare[..^2];
        if (string.IsNullOrEmpty(bare)) return;

        // Add an EZ default zero/played placeholder? Better: in UI, AddSong lets user pick from catalog or custom id and opens editor.
        // We ensure the single unlock key exists if not present.
        var catalog = GetCatalogSongs();
        string title = catalog.TryGetValue(bare, out var info) ? info.Title : RksAnalyzer.ParseSongId(bare).Title;
        if (!string.IsNullOrEmpty(title))
        {
            using var conn = _db.OpenConnection();
            using var tx = conn.BeginTransaction();
            EnsureWorkingUnlockAtLeast(conn, tx, "single", title, 1);
            TouchWorkingState(conn, tx);
            tx.Commit();
        }
    }

    /// <summary>
    /// Sets an unlock item's count. Enforces the cloud-save invariant:
    /// cloud saves merge additively on upload, so re-locking (lowering below base_count)
    /// is refused for every category except "grade".
    /// </summary>
    public bool SetUnlock(string category, string keyName, int count, out string? errorMessage)
    {
        errorMessage = null;
        var status = GetWorkspaceStatus();

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        int baseCount = 0;
        int maxCount = 1;
        using (var q = conn.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = """
                SELECT COALESCE((SELECT base_count FROM working_unlocks WHERE category=@c AND key_name=@k), 0),
                       COALESCE((SELECT max_count FROM catalog_unlocks WHERE category=@c AND key_name=@k), 1)
                """;
            q.Parameters.AddWithValue("@c", category);
            q.Parameters.AddWithValue("@k", keyName);
            using var r = q.ExecuteReader();
            if (r.Read())
            {
                baseCount = r.GetInt32(0);
                maxCount = Math.Max(1, r.GetInt32(1));
            }
        }

        int target = Math.Clamp(count, 0, maxCount);
        if (status.IsCloudSave && category != "grade" && target < baseCount)
        {
            errorMessage = "已解锁项不能取消（云存档采用累加合并，无法回退解锁）";
            return false;
        }

        int textCount = category == "collection" ? target : 0;
        using (var up = conn.CreateCommand())
        {
            up.Transaction = tx;
            up.CommandText = """
                INSERT INTO working_unlocks(category, key_name, base_count, count, base_text_count, text_count)
                VALUES(@c, @k, 0, @cnt, 0, @tcnt)
                ON CONFLICT(category, key_name) DO UPDATE SET
                    count = excluded.count,
                    text_count = CASE WHEN @c = 'collection' THEN excluded.text_count ELSE text_count END;
                """;
            up.Parameters.AddWithValue("@c", category);
            up.Parameters.AddWithValue("@k", keyName);
            up.Parameters.AddWithValue("@cnt", target);
            up.Parameters.AddWithValue("@tcnt", textCount);
            up.ExecuteNonQuery();
        }

        TouchWorkingState(conn, tx);
        tx.Commit();
        return true;
    }

    public int UnlockAllInCategory(string category)
    {
        var items = GetUnlockItems(category);
        int changed = 0;
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var item in items)
        {
            if (item.Count < item.MaxCount)
            {
                using var up = conn.CreateCommand();
                up.Transaction = tx;
                up.CommandText = """
                    INSERT INTO working_unlocks(category, key_name, base_count, count, base_text_count, text_count)
                    VALUES(@c, @k, 0, @max, 0, @tcnt)
                    ON CONFLICT(category, key_name) DO UPDATE SET
                        count = excluded.count,
                        text_count = CASE WHEN @c = 'collection' THEN excluded.text_count ELSE text_count END;
                    """;
                up.Parameters.AddWithValue("@c", category);
                up.Parameters.AddWithValue("@k", item.KeyName);
                up.Parameters.AddWithValue("@max", item.MaxCount);
                up.Parameters.AddWithValue("@tcnt", category == "collection" ? item.MaxCount : 0);
                up.ExecuteNonQuery();
                changed++;
            }
        }
        if (changed > 0) TouchWorkingState(conn, tx);
        tx.Commit();
        return changed;
    }

    public void UpdateUserProfile(UserProfileData user) =>
        UpdateProfileSection("user", JsonSerializer.Serialize(user, JsonOpts));

    public void UpdateSettings(SettingsData settings)
    {
        settings.Bright = Math.Clamp(settings.Bright, 0f, 1f);
        settings.MusicVolume = Math.Clamp(settings.MusicVolume, 0f, 1f);
        settings.EffectVolume = Math.Clamp(settings.EffectVolume, 0f, 1f);
        settings.HitSoundVolume = Math.Clamp(settings.HitSoundVolume, 0f, 1f);
        UpdateProfileSection("settings", JsonSerializer.Serialize(settings, JsonOpts));
    }

    public void UpdateGameProgress(GameProgressData progress) =>
        UpdateProfileSection("gameProgress", JsonSerializer.Serialize(progress, JsonOpts));

    private void UpdateProfileSection(string section, string currentJson)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO working_profile(section, base_json, current_json, base_version, raw_blob)
                VALUES(@s, @cj, @cj, 1, NULL)
                ON CONFLICT(section) DO UPDATE SET current_json = excluded.current_json;
                """;
            cmd.Parameters.AddWithValue("@s", section);
            cmd.Parameters.AddWithValue("@cj", currentJson);
            cmd.ExecuteNonQuery();
        }
        TouchWorkingState(conn, tx);
        tx.Commit();
    }

    // ------------------------------------------------------------------
    //  Pending Changes Diff
    // ------------------------------------------------------------------

    public List<PendingChangeItem> GetPendingChanges()
    {
        var list = new List<PendingChangeItem>();
        var catalog = GetCatalogSongs();
        var diffMap = GetDiffMap();

        using var conn = _db.OpenConnection();

        // 1. Records
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT song_id, diff, base_score, base_acc, base_fc, score, acc, fc, is_deleted
                FROM working_records
                WHERE is_deleted = 1 AND base_score IS NOT NULL
                   OR is_deleted = 0 AND (
                        base_score IS NULL
                        OR score != base_score
                        OR ABS(acc - base_acc) > 0.0001
                        OR fc != base_fc
                   )
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string sid = r.GetString(0);
                string diff = r.GetString(1);
                int? baseScore = r.IsDBNull(2) ? null : r.GetInt32(2);
                double? baseAcc = r.IsDBNull(3) ? null : r.GetDouble(3);
                int? curScore = r.IsDBNull(5) ? null : r.GetInt32(5);
                double? curAcc = r.IsDBNull(6) ? null : r.GetDouble(6);
                bool isDel = r.GetInt32(8) != 0;

                string title = catalog.TryGetValue(sid, out var meta) ? meta.Title : RksAnalyzer.ParseSongId(sid).Title;
                double constant = diffMap.TryGetValue(sid, out var dmap) && dmap.TryGetValue(diff, out double c) ? c : 0.0;
                double oldRks = baseAcc is not null ? RksAnalyzer.SingleChartRks(baseAcc.Value, constant) : 0.0;
                double newRks = (!isDel && curAcc is not null) ? RksAnalyzer.SingleChartRks(curAcc.Value, constant) : 0.0;
                double dr = (newRks - oldRks) / 30.0;

                string fromStr = baseScore is null ? "未游玩" : baseScore.Value.ToString("N0", CultureInfo.InvariantCulture);
                string toStr = (isDel || curScore is null) ? "已清除" : curScore.Value.ToString("N0", CultureInfo.InvariantCulture);
                list.Add(new PendingChangeItem("record", $"{title} · {diff}", $"{fromStr} → {toStr}", dr, sid, diff));
            }
        }

        // 2. Unlocks
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT w.category, w.key_name, COALESCE(c.display_name, w.key_name), w.base_count, w.count
                FROM working_unlocks w
                LEFT JOIN catalog_unlocks c ON c.category = w.category AND c.key_name = w.key_name
                WHERE w.count != w.base_count
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string cat = r.GetString(0);
                string disp = r.GetString(2);
                int b = r.GetInt32(3);
                int cur = r.GetInt32(4);
                string catLabel = cat switch
                {
                    "single" => "单曲",
                    "collection" => "收藏品",
                    "illustration" => "曲绘",
                    "avatar" => "头像",
                    "grade" => "Grade",
                    _ => cat,
                };
                list.Add(new PendingChangeItem("unlock", $"解锁（{catLabel}）：{disp}", $"{b} → {cur}", 0));
            }
        }

        // 3. Profile / Settings / Progress
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT section, base_json, current_json FROM working_profile WHERE base_json != current_json";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string sec = r.GetString(0);
                string label = sec switch
                {
                    "user" => "个人名片设置",
                    "settings" => "游戏设置",
                    "gameProgress" => "剧情进度与货币",
                    _ => sec,
                };
                list.Add(new PendingChangeItem("profile", label, "已修改", 0));
            }
        }

        return list;
    }

    public int DiscardPendingChanges()
    {
        int pendingCount = GetPendingChanges().Count;
        if (pendingCount == 0) return 0;

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                DELETE FROM working_records WHERE base_score IS NULL;
                UPDATE working_records
                   SET score = base_score, acc = base_acc, fc = base_fc, is_deleted = 0
                 WHERE base_score IS NOT NULL;
                DELETE FROM working_unlocks WHERE base_count = 0 AND base_text_count = 0;
                UPDATE working_unlocks
                   SET count = base_count, text_count = base_text_count;
                UPDATE working_profile
                   SET current_json = base_json;
                """;
            cmd.ExecuteNonQuery();
        }

        TouchWorkingState(conn, tx);
        tx.Commit();
        return pendingCount;
    }

    // ------------------------------------------------------------------
    //  Cloud Sync, Snapshots, Compare/Merge, Export
    // ------------------------------------------------------------------

    public async Task<CloudUploadResult> SyncToCloudAsync(
        ILeanCloudClient client,
        AccountRecord account,
        RemoteGameSave targetProfile,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(targetProfile.GameFileUrl))
            throw new InvalidOperationException("云端档案缺少 gameFile 下载链接");

        // Step 1: Pull live remote .save
        byte[] remoteBytes = await client.DownloadSaveBytesAsync(targetProfile.GameFileUrl, ct);
        var pkg = new CloudSavePackage(remoteBytes);

        // Save automatic pre-upload snapshot
        var diffMap = GetDiffMap();
        double remoteRks = RksAnalyzer.ComputePlayerRks(
            pkg.GameRecord ?? new Dictionary<string, Dictionary<string, ChartScoreRecord>>(),
            diffMap);
        InsertSnapshot(account.ObjectId, "pre_upload", "上传前自动备份", remoteRks, remoteBytes);

        // Step 2: Apply exact staged workspace state onto live remote package
        ApplyWorkspaceToPackage(pkg);

        // Step 3: Repack & compute summary
        byte[] newSaveBytes = pkg.Repack();
        byte[] summaryBytes = pkg.BuildSummaryBytes(diffMap, targetProfile.ParsedSummary);

        // Step 4: Upload 5-step protocol
        var result = await client.UploadSaveAsync(account.SessionToken, newSaveBytes, summaryBytes, targetProfile, ct);

        // Step 5: Reload synced package as new clean baseline
        var syncedPkg = new CloudSavePackage(newSaveBytes);
        LoadCloudPackageIntoWorkspace(
            syncedPkg,
            $"TapTap 云端 ({account.Nickname})",
            account.ObjectId,
            saveSnapshot: false);

        return result;
    }

    public void ApplyWorkspaceToPackage(CloudSavePackage pkg)
    {
        // Records: apply staged edits & deletions against remote package
        var targetRecords = pkg.EnsureGameRecord();
        using var conn = _db.OpenConnection();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT song_id, diff, base_score, score, acc, fc, is_deleted
                FROM working_records
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string sid = r.GetString(0);
                string diff = r.GetString(1);
                bool isDel = r.GetInt32(6) != 0;
                int? curScore = r.IsDBNull(3) ? null : r.GetInt32(3);

                if (isDel || curScore is null)
                {
                    if (targetRecords.TryGetValue(sid, out var songMap))
                    {
                        songMap.Remove(diff);
                        if (songMap.Count == 0)
                            targetRecords.Remove(sid);
                    }
                    continue;
                }

                float curAcc = (float)r.GetDouble(4);
                int curFc = r.GetInt32(5);
                if (!targetRecords.TryGetValue(sid, out var map))
                    targetRecords[sid] = map = new(StringComparer.Ordinal);
                map[diff] = new ChartScoreRecord
                {
                    Score = curScore.Value,
                    Acc = curAcc,
                    Fc = curFc,
                };
            }
        }

        // Unlocks: additive merge for gameKey (slot 1..4 + slot 0 CollectionTextOpened)
        var gk = pkg.EnsureGameKey();
        var gradeChanges = new Dictionary<string, bool>(StringComparer.Ordinal);

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT category, key_name, count, text_count FROM working_unlocks";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                string cat = r.GetString(0);
                string keyName = r.GetString(1);
                int cnt = r.GetInt32(2);
                int txtCnt = r.GetInt32(3);

                if (cat == "grade")
                {
                    gradeChanges[keyName] = cnt > 0;
                    continue;
                }

                int slot = cat switch
                {
                    "single" => LocalSaveCodec.SlotSingle,
                    "collection" => LocalSaveCodec.SlotCollection,
                    "illustration" => LocalSaveCodec.SlotIllustration,
                    "avatar" => LocalSaveCodec.SlotAvatar,
                    _ => -1,
                };
                if (slot < 0 || cnt <= 0) continue;

                int[] slots = gk.KeyList.TryGetValue(keyName, out var existing)
                    ? existing.ToSlots()
                    : new int[5];
                slots[slot] = Math.Max(slots[slot], cnt);
                if (cat == "collection")
                    slots[LocalSaveCodec.SlotCollectionRead] = Math.Max(slots[LocalSaveCodec.SlotCollectionRead], txtCnt);
                gk.KeyList[keyName] = GameKeyEntry.FromSlots(slots);
            }
        }

        // Profile sections (only overwrite user/settings/gameProgress if modified or supported)
        var user = ReadProfileSection<UserProfileData>("user");
        if (user is not null && IsProfileSectionDirty(conn, "user"))
            pkg.User = user;

        var settings = ReadProfileSection<SettingsData>("settings");
        if (settings is not null && IsProfileSectionDirty(conn, "settings"))
            pkg.Settings = settings;

        if (pkg.ProgressSupported)
        {
            var gp = ReadProfileSection<GameProgressData>("gameProgress");
            if (gp is not null && IsProfileSectionDirty(conn, "gameProgress"))
                pkg.GameProgress = gp;

            if (pkg.GameProgress is { } targetGp && gradeChanges.Count > 0)
            {
                for (int i = 0; i < LocalBridge.FlagOfSongRecordKey.Length && i < targetGp.FlagOfSongRecordKey.Length; i++)
                {
                    string gkey = $"{LocalBridge.FlagOfSongRecordKey[i]}INSGrade";
                    if (gradeChanges.TryGetValue(gkey, out bool val))
                        targetGp.FlagOfSongRecordKey[i] = val ? 1 : 0;
                }
                if (targetGp.FlagOfSongRecordKeyTakumi is not null)
                {
                    for (int i = 0; i < LocalBridge.FlagOfSongRecordKeyTakumi.Length && i < targetGp.FlagOfSongRecordKeyTakumi.Length; i++)
                    {
                        if (LocalBridge.FlagOfSongRecordKeyTakumi[i] is { } nm)
                        {
                            string gkey = $"{nm}INSGrade";
                            if (gradeChanges.TryGetValue(gkey, out bool val))
                                targetGp.FlagOfSongRecordKeyTakumi[i] = val ? 1 : 0;
                        }
                    }
                }
            }
        }
    }

    public List<MergeComparisonItem> CompareExternalSave(byte[] fileBytes, string filename)
    {
        var parsed = LocalSaveCodec.ParseAny(fileBytes, filename);
        var currentRecs = GetCurrentRecords();
        var catalog = GetCatalogSongs();
        var items = new List<MergeComparisonItem>();

        foreach (var (sid, diffs) in parsed.Records)
        {
            string bare = sid.EndsWith(".0", StringComparison.Ordinal) ? sid[..^2] : sid;
            string title = catalog.TryGetValue(bare, out var meta) ? meta.Title : RksAnalyzer.ParseSongId(bare).Title;

            foreach (var (diff, extRec) in diffs)
            {
                ChartScoreRecord? curRec = currentRecs.TryGetValue(bare, out var curMap) && curMap.TryGetValue(diff, out var r) ? r : null;
                if (curRec is null || extRec.Score > curRec.Score || extRec.Acc > curRec.Acc + 0.0001f || (extRec.Fc > curRec.Fc && extRec.Score >= curRec.Score))
                {
                    string curText = curRec is null ? "未游玩" : $"{curRec.Score:N0} ({curRec.Acc:F2}%)";
                    string extText = $"{extRec.Score:N0} ({extRec.Acc:F2}%)";
                    items.Add(new MergeComparisonItem(
                        $"rec:{bare}:{diff}", "record", $"{title} · {diff}",
                        $"{curText} → {extText}", true,
                        bare, diff, extRec.Score, extRec.Acc, extRec.Fc,
                        null, null, null));
                }
            }
        }

        // Unlocks
        var currentUnlocks = new Dictionary<(string, string), int>();
        using (var conn = _db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT category, key_name, count FROM working_unlocks";
            using var r = cmd.ExecuteReader();
            while (r.Read()) currentUnlocks[(r.GetString(0), r.GetString(1))] = r.GetInt32(2);
        }

        foreach (var ((cat, key), extCnt) in parsed.Unlocks)
        {
            int curCnt = currentUnlocks.GetValueOrDefault((cat, key), 0);
            if (extCnt > curCnt)
            {
                items.Add(new MergeComparisonItem(
                    $"unl:{cat}:{key}", "unlock", $"解锁 ({cat})：{key}",
                    $"{curCnt} → {extCnt}", true,
                    null, null, null, null, null,
                    cat, key, extCnt));
            }
        }

        return items;
    }

    public int ApplyMergeItems(IEnumerable<MergeComparisonItem> selectedItems)
    {
        int applied = 0;
        foreach (var item in selectedItems)
        {
            if (item.Kind == "record" && item.SongId is not null && item.Diff is not null && item.NewScore is not null && item.NewAcc is not null)
            {
                UpdateRecord(item.SongId, item.Diff, item.NewScore.Value, item.NewAcc.Value, item.NewFc ?? 0);
                applied++;
            }
            else if (item.Kind == "unlock" && item.Category is not null && item.KeyName is not null && item.NewCount is not null)
            {
                if (SetUnlock(item.Category, item.KeyName, item.NewCount.Value, out _))
                    applied++;
            }
        }
        return applied;
    }

    public List<SnapshotSummary> ListSnapshots(int limit = 20)
    {
        var list = new List<SnapshotSummary>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, source_kind, note, rks, created_at FROM save_snapshots ORDER BY id DESC LIMIT @lim";
        cmd.Parameters.AddWithValue("@lim", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new SnapshotSummary(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetDouble(3), r.GetString(4)));
        }
        return list;
    }

    public bool DeleteSnapshot(long snapshotId)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();
        using (var clearRef = conn.CreateCommand())
        {
            clearRef.Transaction = tx;
            clearRef.CommandText = "UPDATE working_state SET base_snapshot_id = NULL WHERE base_snapshot_id = @id";
            clearRef.Parameters.AddWithValue("@id", snapshotId);
            clearRef.ExecuteNonQuery();
        }
        int affected;
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM save_snapshots WHERE id = @id";
            del.Parameters.AddWithValue("@id", snapshotId);
            affected = del.ExecuteNonQuery();
        }
        tx.Commit();
        return affected > 0;
    }

    public void RestoreSnapshotToWorking(long snapshotId)
    {
        byte[]? blob;
        string? accountId;
        using (var conn = _db.OpenConnection())
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT raw_save_blob, account_id FROM save_snapshots WHERE id = @id";
            cmd.Parameters.AddWithValue("@id", snapshotId);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException($"找不到快照 #{snapshotId}");
            blob = (byte[])r[0];
            accountId = r.IsDBNull(1) ? null : r.GetString(1);
        }

        // Preserve existing base baseline so pending diff shows changes against current remote!
        var status = GetWorkspaceStatus();
        byte[]? existingBaseZip = null;
        if (status.IsCloudSave)
        {
            using var conn = _db.OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT base_raw_zip FROM working_state WHERE id = 1";
            existingBaseZip = cmd.ExecuteScalar() as byte[];
        }

        var snapPkg = new CloudSavePackage(blob);
        if (existingBaseZip is null)
        {
            LoadCloudPackageIntoWorkspace(snapPkg, status.SourceLabel, accountId ?? status.AccountId, saveSnapshot: false);
            return;
        }

        // Apply snapshot contents onto current working state while keeping base_* columns intact
        var snapRecs = snapPkg.GameRecord ?? new();
        using (var conn = _db.OpenConnection())
        using (var tx = conn.BeginTransaction())
        {
            using (var markDel = conn.CreateCommand())
            {
                markDel.Transaction = tx;
                markDel.CommandText = """
                    DELETE FROM working_records WHERE base_score IS NULL;
                    UPDATE working_records SET score = NULL, acc = NULL, fc = NULL, is_deleted = 1;
                    """;
                markDel.ExecuteNonQuery();
            }

            foreach (var (sid, diffs) in snapRecs)
            {
                string bare = sid.EndsWith(".0", StringComparison.Ordinal) ? sid[..^2] : sid;
                foreach (var (diff, rec) in diffs)
                {
                    using var up = conn.CreateCommand();
                    up.Transaction = tx;
                    up.CommandText = """
                        INSERT INTO working_records(song_id, diff, base_score, base_acc, base_fc, score, acc, fc, is_deleted)
                        VALUES(@sid, @diff, NULL, NULL, NULL, @sc, @acc, @fc, 0)
                        ON CONFLICT(song_id, diff) DO UPDATE SET
                            score = excluded.score, acc = excluded.acc, fc = excluded.fc, is_deleted = 0;
                        """;
                    up.Parameters.AddWithValue("@sid", bare);
                    up.Parameters.AddWithValue("@diff", diff);
                    up.Parameters.AddWithValue("@sc", rec.Score);
                    up.Parameters.AddWithValue("@acc", rec.Acc);
                    up.Parameters.AddWithValue("@fc", rec.Fc);
                    up.ExecuteNonQuery();
                }
            }

            if (snapPkg.User is not null)
                UpdateProfileJsonInTx(conn, tx, "user", JsonSerializer.Serialize(snapPkg.User, JsonOpts));
            if (snapPkg.Settings is not null)
                UpdateProfileJsonInTx(conn, tx, "settings", JsonSerializer.Serialize(snapPkg.Settings, JsonOpts));
            if (snapPkg.GameProgress is not null)
                UpdateProfileJsonInTx(conn, tx, "gameProgress", JsonSerializer.Serialize(snapPkg.GameProgress, JsonOpts));

            TouchWorkingState(conn, tx);
            tx.Commit();
        }
    }

    public byte[] ExportCurrentAsSaveBytes()
    {
        byte[]? baseZip;
        using (var conn = _db.OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT base_raw_zip FROM working_state WHERE id = 1";
            baseZip = cmd.ExecuteScalar() as byte[];
        }

        CloudSavePackage pkg;
        if (baseZip is not null && baseZip.Length > 0)
        {
            pkg = new CloudSavePackage(baseZip);
        }
        else
        {
            pkg = new CloudSavePackage(CreateEmptyZip());
            pkg.EnsureGameKey();
            pkg.EnsureGameRecord();
            pkg.EnsureSettings();
            pkg.EnsureUser();
        }

        ApplyWorkspaceToPackage(pkg);
        return pkg.Repack();
    }

    public byte[] ExportCurrentAsXmlBytes()
    {
        var pkgBytes = ExportCurrentAsSaveBytes();
        var pkg = new CloudSavePackage(pkgBytes);
        var dataMap = LocalSaveCodec.CloudPackageToDataMap(pkg);
        return LocalSaveCodec.ExportXml(dataMap.Values);
    }

    public string ExportCurrentAsJsonString()
    {
        var pkgBytes = ExportCurrentAsSaveBytes();
        var pkg = new CloudSavePackage(pkgBytes);
        var dataMap = LocalSaveCodec.CloudPackageToDataMap(pkg);
        return LocalSaveCodec.ExportJson(dataMap.Values);
    }

    private long InsertSnapshot(string? accountId, string sourceKind, string note, double rks, byte[] rawSaveBlob)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO save_snapshots(account_id, source_kind, note, rks, created_at, raw_save_blob)
            VALUES(@aid, @kind, @note, @rks, @now, @blob);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("@aid", (object?)accountId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@kind", sourceKind);
        cmd.Parameters.AddWithValue("@note", note);
        cmd.Parameters.AddWithValue("@rks", rks);
        cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("@blob", rawSaveBlob);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static void ClearWorkingTables(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM working_records;
            DELETE FROM working_unlocks;
            DELETE FROM working_profile;
            """;
        cmd.ExecuteNonQuery();
    }

    private static void InsertWorkingRecord(
        SqliteConnection conn, SqliteTransaction tx, string songId, string diff, int score, float acc, int fc)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO working_records(song_id, diff, base_score, base_acc, base_fc, score, acc, fc, is_deleted)
            VALUES(@sid, @diff, @sc, @acc, @fc, @sc, @acc, @fc, 0)
            ON CONFLICT(song_id, diff) DO UPDATE SET
                base_score = excluded.base_score,
                base_acc = excluded.base_acc,
                base_fc = excluded.base_fc,
                score = excluded.score,
                acc = excluded.acc,
                fc = excluded.fc,
                is_deleted = 0;
            """;
        cmd.Parameters.AddWithValue("@sid", songId);
        cmd.Parameters.AddWithValue("@diff", diff);
        cmd.Parameters.AddWithValue("@sc", score);
        cmd.Parameters.AddWithValue("@acc", acc);
        cmd.Parameters.AddWithValue("@fc", fc);
        cmd.ExecuteNonQuery();
    }

    private static void UpsertWorkingUnlockBase(
        SqliteConnection conn, SqliteTransaction tx, string cat, string keyName, int count, int textCount)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO working_unlocks(category, key_name, base_count, count, base_text_count, text_count)
            VALUES(@c, @k, @cnt, @cnt, @tc, @tc)
            ON CONFLICT(category, key_name) DO UPDATE SET
                base_count = MAX(base_count, excluded.base_count),
                count = MAX(count, excluded.count),
                base_text_count = MAX(base_text_count, excluded.base_text_count),
                text_count = MAX(text_count, excluded.text_count);
            """;
        cmd.Parameters.AddWithValue("@c", cat);
        cmd.Parameters.AddWithValue("@k", keyName);
        cmd.Parameters.AddWithValue("@cnt", count);
        cmd.Parameters.AddWithValue("@tc", textCount);
        cmd.ExecuteNonQuery();
    }

    private static void EnsureWorkingUnlockAtLeast(
        SqliteConnection conn, SqliteTransaction tx, string cat, string keyName, int minCount)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO working_unlocks(category, key_name, base_count, count, base_text_count, text_count)
            VALUES(@c, @k, 0, @cnt, 0, 0)
            ON CONFLICT(category, key_name) DO UPDATE SET
                count = MAX(count, excluded.count);
            """;
        cmd.Parameters.AddWithValue("@c", cat);
        cmd.Parameters.AddWithValue("@k", keyName);
        cmd.Parameters.AddWithValue("@cnt", minCount);
        cmd.ExecuteNonQuery();
    }

    private static void SaveWorkingProfileSection(
        SqliteConnection conn, SqliteTransaction tx, string section, string json, int version, byte[]? rawBlob)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO working_profile(section, base_json, current_json, base_version, raw_blob)
            VALUES(@s, @j, @j, @v, @b)
            ON CONFLICT(section) DO UPDATE SET
                base_json = excluded.base_json,
                current_json = excluded.current_json,
                base_version = excluded.base_version,
                raw_blob = excluded.raw_blob;
            """;
        cmd.Parameters.AddWithValue("@s", section);
        cmd.Parameters.AddWithValue("@j", json);
        cmd.Parameters.AddWithValue("@v", version);
        cmd.Parameters.AddWithValue("@b", (object?)rawBlob ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static void UpdateProfileJsonInTx(SqliteConnection conn, SqliteTransaction tx, string section, string json)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO working_profile(section, base_json, current_json, base_version, raw_blob)
            VALUES(@s, @j, @j, 1, NULL)
            ON CONFLICT(section) DO UPDATE SET current_json = excluded.current_json;
            """;
        cmd.Parameters.AddWithValue("@s", section);
        cmd.Parameters.AddWithValue("@j", json);
        cmd.ExecuteNonQuery();
    }

    private static bool IsProfileSectionDirty(SqliteConnection conn, string section)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT base_json != current_json FROM working_profile WHERE section = @s";
        cmd.Parameters.AddWithValue("@s", section);
        var val = cmd.ExecuteScalar();
        return val is not null && Convert.ToInt32(val) != 0;
    }

    private static void TouchWorkingState(SqliteConnection conn, SqliteTransaction tx)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE working_state SET updated_at = @now WHERE id = 1";
        cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public bool GetAutoCheckUpdates()
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM app_meta WHERE key = 'auto_check_updates'";
        var val = cmd.ExecuteScalar() as string;
        return val is null || val != "0";
    }

    public void SetAutoCheckUpdates(bool enabled)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO app_meta(key, value) VALUES('auto_check_updates', @v)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("@v", enabled ? "1" : "0");
        cmd.ExecuteNonQuery();
    }

    private static byte[] CreateEmptyZip()
    {
        using var ms = new MemoryStream();
        using (new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true)) { }
        return ms.ToArray();
    }
}
