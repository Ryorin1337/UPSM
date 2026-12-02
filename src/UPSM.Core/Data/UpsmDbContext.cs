using Microsoft.Data.Sqlite;

namespace UPSM.Core.Data;

/// <summary>
/// Manages the SQLite database connection, WAL configuration, and schema migrations.
/// Stores all workspace data, snapshots, credentials, and extracted game media BLOBs
/// in a single self-contained upsm.db file.
/// </summary>
public sealed class UpsmDbContext
{
    public const int CurrentSchemaVersion = 1;
    public string DatabasePath { get; }

    public UpsmDbContext(string? databasePath = null)
    {
        DatabasePath = databasePath ?? GetDefaultDatabasePath();
        string? dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }

    public static string GetDefaultDatabasePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "UPSM",
            "upsm.db");

    public SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection($"Data Source={DatabasePath};Pooling=True;");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA foreign_keys = ON;
            PRAGMA busy_timeout = 5000;
            """;
        cmd.ExecuteNonQuery();
        return conn;
    }

    public void Initialize()
    {
        using var conn = new SqliteConnection($"Data Source={DatabasePath};Pooling=False;");
        conn.Open();

        // page_size must be set before creating tables on a fresh database.
        using (var pre = conn.CreateCommand())
        {
            pre.CommandText = """
                PRAGMA page_size = 8192;
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                PRAGMA foreign_keys = ON;
                """;
            pre.ExecuteNonQuery();
        }

        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = SchemaSql;
            cmd.ExecuteNonQuery();
        }

        using (var metaCmd = conn.CreateCommand())
        {
            metaCmd.Transaction = tx;
            metaCmd.CommandText = """
                INSERT INTO app_meta(key, value) VALUES('schema_version', @ver)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                INSERT OR IGNORE INTO working_state(
                    id, mode, account_id, source_label, base_snapshot_id,
                    is_cloud_save, progress_supported, progress_error, base_raw_zip, updated_at
                ) VALUES (1, 'none', NULL, '', NULL, 0, 0, NULL, NULL, @now);
                """;
            metaCmd.Parameters.AddWithValue("@ver", CurrentSchemaVersion.ToString());
            metaCmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
            metaCmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS app_meta (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS accounts (
            object_id       TEXT PRIMARY KEY,
            nickname        TEXT NOT NULL,
            username        TEXT NOT NULL,
            avatar          TEXT NOT NULL DEFAULT '',
            encrypted_token BLOB NOT NULL,
            selected_save_id TEXT,
            save_updated_at TEXT,
            raw_profile_json TEXT,
            last_login_at   TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS catalog_songs (
            song_id              TEXT PRIMARY KEY,
            raw_songs_id         TEXT NOT NULL,
            title                TEXT NOT NULL,
            artist               TEXT NOT NULL,
            illustrator          TEXT NOT NULL DEFAULT '',
            ez_const             REAL,
            hd_const             REAL,
            in_const             REAL,
            at_const             REAL,
            charters_json        TEXT NOT NULL DEFAULT '{}',
            available_diffs_json TEXT NOT NULL DEFAULT '["EZ","HD","IN"]',
            has_cover            INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE IF NOT EXISTS catalog_unlocks (
            category     TEXT NOT NULL,
            key_name     TEXT NOT NULL,
            display_name TEXT NOT NULL,
            max_count    INTEGER NOT NULL DEFAULT 1,
            PRIMARY KEY (category, key_name)
        );

        CREATE TABLE IF NOT EXISTS catalog_avatars (
            name      TEXT PRIMARY KEY,
            has_image INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE IF NOT EXISTS catalog_media (
            media_key  TEXT NOT NULL,
            kind       TEXT NOT NULL,
            mime_type  TEXT NOT NULL,
            width      INTEGER NOT NULL,
            height     INTEGER NOT NULL,
            data       BLOB NOT NULL,
            sha256     TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            PRIMARY KEY (media_key, kind)
        );

        CREATE TABLE IF NOT EXISTS save_snapshots (
            id            INTEGER PRIMARY KEY AUTOINCREMENT,
            account_id    TEXT,
            source_kind   TEXT NOT NULL,
            note          TEXT NOT NULL,
            rks           REAL NOT NULL DEFAULT 0,
            created_at    TEXT NOT NULL,
            raw_save_blob BLOB NOT NULL
        );

        CREATE TABLE IF NOT EXISTS working_state (
            id                 INTEGER PRIMARY KEY CHECK (id = 1),
            mode               TEXT NOT NULL,
            account_id         TEXT,
            source_label       TEXT NOT NULL,
            base_snapshot_id   INTEGER,
            is_cloud_save      INTEGER NOT NULL DEFAULT 0,
            progress_supported INTEGER NOT NULL DEFAULT 0,
            progress_error     TEXT,
            base_raw_zip       BLOB,
            updated_at         TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS working_records (
            song_id    TEXT NOT NULL,
            diff       TEXT NOT NULL,
            base_score INTEGER,
            base_acc   REAL,
            base_fc    INTEGER,
            score      INTEGER,
            acc        REAL,
            fc         INTEGER,
            is_deleted INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (song_id, diff)
        );

        CREATE TABLE IF NOT EXISTS working_unlocks (
            category        TEXT NOT NULL,
            key_name        TEXT NOT NULL,
            base_count      INTEGER NOT NULL DEFAULT 0,
            count           INTEGER NOT NULL DEFAULT 0,
            base_text_count INTEGER NOT NULL DEFAULT 0,
            text_count      INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY (category, key_name)
        );

        CREATE TABLE IF NOT EXISTS working_profile (
            section      TEXT PRIMARY KEY,
            base_json    TEXT NOT NULL,
            current_json TEXT NOT NULL,
            base_version INTEGER NOT NULL DEFAULT 1,
            raw_blob     BLOB
        );

        CREATE INDEX IF NOT EXISTS idx_catalog_songs_title ON catalog_songs(title);
        CREATE INDEX IF NOT EXISTS idx_save_snapshots_created ON save_snapshots(created_at DESC);
        """;
}
