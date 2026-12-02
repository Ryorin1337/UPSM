using System.IO.Compression;
using UPSM.Core.Analytics;
using UPSM.Core.Binary;
using UPSM.Core.Crypto;

namespace UPSM.Core.Save;

public sealed record EntryCapability(
    int? Version,
    bool Parsed,
    string? Error,
    int MaxSupportedVersion);

/// <summary>
/// Decrypted, editable view over a Phigros cloud .save ZIP archive.
/// Preserves raw encrypted bytes for any entry whose binary layout version is unknown
/// so future game updates never corrupt the player's save on repack.
/// </summary>
public sealed class CloudSavePackage
{
    public static readonly string[] EntryOrder =
        { "gameKey", "gameProgress", "gameRecord", "settings", "user" };

    public byte[] RawZipBytes { get; }
    public Dictionary<string, byte[]> RawEntries { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> Versions { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Errors { get; } = new(StringComparer.Ordinal);

    public GameKeyData? GameKey { get; set; }
    public GameProgressData? GameProgress { get; set; }
    public Dictionary<string, Dictionary<string, ChartScoreRecord>>? GameRecord { get; set; }
    public SettingsData? Settings { get; set; }
    public UserProfileData? User { get; set; }

    public bool ProgressSupported => GameProgress is not null;
    public string? ProgressError => Errors.GetValueOrDefault("gameProgress");

    public CloudSavePackage(byte[] rawZipBytes)
    {
        RawZipBytes = rawZipBytes ?? throw new ArgumentNullException(nameof(rawZipBytes));

        using (var ms = new MemoryStream(rawZipBytes, writable: false))
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Read))
        {
            foreach (var entry in zip.Entries)
            {
                using var es = entry.Open();
                using var buf = new MemoryStream();
                es.CopyTo(buf);
                RawEntries[entry.FullName] = buf.ToArray();
            }
        }

        foreach (var (name, blob) in RawEntries)
        {
            if (blob.Length == 0)
            {
                Errors[name] = "entry is empty";
                continue;
            }

            int version = blob[0];
            Versions[name] = version;

            byte[] payload;
            try
            {
                payload = PhiCrypto.DecryptCloudBytes(blob.AsSpan(1));
            }
            catch (Exception ex)
            {
                Errors[name] = $"decryption failed: {ex.Message}";
                continue;
            }

            try
            {
                switch (name)
                {
                    case "gameKey":
                        GameKey = PhiStructCodec.ParseGameKey(version, payload);
                        break;
                    case "gameProgress":
                        GameProgress = PhiStructCodec.ParseGameProgress(version, payload);
                        break;
                    case "gameRecord":
                        GameRecord = PhiStructCodec.ParseGameRecord(version, payload);
                        break;
                    case "settings":
                        Settings = PhiStructCodec.ParseSettings(version, payload);
                        break;
                    case "user":
                        User = PhiStructCodec.ParseUser(version, payload);
                        break;
                    default:
                        Errors[name] = $"unknown entry \"{name}\"";
                        break;
                }
            }
            catch (Exception ex)
            {
                Errors[name] = ex.Message;
            }
        }
    }

    public IReadOnlyDictionary<string, EntryCapability> GetCapabilities()
    {
        var report = new Dictionary<string, EntryCapability>(StringComparer.Ordinal);
        foreach (var name in RawEntries.Keys)
        {
            bool parsed = name switch
            {
                "gameKey" => GameKey is not null,
                "gameProgress" => GameProgress is not null,
                "gameRecord" => GameRecord is not null,
                "settings" => Settings is not null,
                "user" => User is not null,
                _ => false,
            };
            report[name] = new EntryCapability(
                Versions.TryGetValue(name, out var v) ? v : null,
                parsed,
                Errors.GetValueOrDefault(name),
                PhiStructCodec.LatestVersions.GetValueOrDefault(name, 0));
        }
        return report;
    }

    public GameKeyData EnsureGameKey() => GameKey ??= new GameKeyData
    {
        LanotaReadKeys = new int[6],
        CamelliaReadKey = new int[8],
        SideStory4BeginReadKey = 0,
        OldScoreClearedV390 = 1,
    };

    public Dictionary<string, Dictionary<string, ChartScoreRecord>> EnsureGameRecord() =>
        GameRecord ??= new(StringComparer.Ordinal);

    public SettingsData EnsureSettings() => Settings ??= new SettingsData();
    public UserProfileData EnsureUser() => User ??= new UserProfileData();

    /// <summary>
    /// Rebuilds the .save ZIP archive. Unparsed entries (e.g. unknown future gameProgress)
    /// are written back byte-for-byte untouched.
    /// </summary>
    public byte[] Repack()
    {
        var output = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        foreach (var (name, rawBlob) in RawEntries)
        {
            byte[]? payload = null;
            int version = Versions.GetValueOrDefault(name, PhiStructCodec.LatestVersions.GetValueOrDefault(name, 1));

            switch (name)
            {
                case "gameKey" when GameKey is not null:
                    version = Math.Max(version, PhiStructCodec.DetectKeyVersion(GameKey));
                    payload = PhiStructCodec.BuildGameKey(version, GameKey);
                    break;
                case "gameProgress" when GameProgress is not null:
                    version = Math.Max(version, PhiStructCodec.DetectProgressVersion(GameProgress));
                    payload = PhiStructCodec.BuildGameProgress(version, GameProgress);
                    break;
                case "gameRecord" when GameRecord is not null:
                    payload = PhiStructCodec.BuildGameRecord(version, GameRecord);
                    break;
                case "settings" when Settings is not null:
                    payload = PhiStructCodec.BuildSettings(version, Settings);
                    break;
                case "user" when User is not null:
                    payload = PhiStructCodec.BuildUser(version, User);
                    break;
            }

            if (payload is null)
            {
                output[name] = rawBlob;
            }
            else
            {
                byte[] encrypted = PhiCrypto.EncryptCloudBytes(payload);
                var combined = new byte[1 + encrypted.Length];
                combined[0] = (byte)version;
                Buffer.BlockCopy(encrypted, 0, combined, 1, encrypted.Length);
                output[name] = combined;
            }
        }

        // Also include any newly added known entries if not originally in RawEntries
        void AddIfMissing(string name, int ver, byte[] payload)
        {
            if (output.ContainsKey(name)) return;
            byte[] encrypted = PhiCrypto.EncryptCloudBytes(payload);
            var combined = new byte[1 + encrypted.Length];
            combined[0] = (byte)ver;
            Buffer.BlockCopy(encrypted, 0, combined, 1, encrypted.Length);
            output[name] = combined;
        }

        if (GameKey is not null && !output.ContainsKey("gameKey"))
            AddIfMissing("gameKey", PhiStructCodec.DetectKeyVersion(GameKey), PhiStructCodec.BuildGameKey(PhiStructCodec.DetectKeyVersion(GameKey), GameKey));
        if (GameProgress is not null && !output.ContainsKey("gameProgress"))
            AddIfMissing("gameProgress", PhiStructCodec.DetectProgressVersion(GameProgress), PhiStructCodec.BuildGameProgress(PhiStructCodec.DetectProgressVersion(GameProgress), GameProgress));
        if (GameRecord is not null && !output.ContainsKey("gameRecord"))
            AddIfMissing("gameRecord", 1, PhiStructCodec.BuildGameRecord(1, GameRecord));
        if (Settings is not null && !output.ContainsKey("settings"))
            AddIfMissing("settings", 1, PhiStructCodec.BuildSettings(1, Settings));
        if (User is not null && !output.ContainsKey("user"))
            AddIfMissing("user", 1, PhiStructCodec.BuildUser(1, User));

        var ordered = new List<string>();
        foreach (var n in EntryOrder)
            if (output.ContainsKey(n)) ordered.Add(n);
        foreach (var n in output.Keys)
            if (!ordered.Contains(n)) ordered.Add(n);

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in ordered)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var es = entry.Open();
                es.Write(output[name]);
            }
        }
        return ms.ToArray();
    }

    public byte[] BuildSummaryBytes(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> diffMap,
        SummaryData? baseSummary = null)
    {
        var records = GameRecord ?? new Dictionary<string, Dictionary<string, ChartScoreRecord>>(StringComparer.Ordinal);
        var stats = ComputeDifficultyStats(records);
        double rks = RksAnalyzer.ComputePlayerRks(records, diffMap);

        int challenge = GameProgress?.ChallengeModeRank ?? baseSummary?.Challenge ?? 0;
        var summary = new SummaryData
        {
            SaveVersion = baseSummary?.SaveVersion > 0 ? baseSummary.SaveVersion : 7,
            Challenge = Math.Clamp(challenge, 0, ushort.MaxValue),
            Rks = (float)rks,
            GameVersion = baseSummary?.GameVersion > 0 ? baseSummary.GameVersion : 1,
            Avatar = !string.IsNullOrEmpty(User?.Avatar) ? User!.Avatar : (baseSummary?.Avatar ?? "Introduction"),
            Ez = stats["EZ"],
            Hd = stats["HD"],
            In = stats["IN"],
            At = stats["AT"],
        };
        return PhiStructCodec.BuildSummary(summary);
    }

    public static Dictionary<string, int[]> ComputeDifficultyStats(
        IReadOnlyDictionary<string, Dictionary<string, ChartScoreRecord>> records)
    {
        var diffs = new[] { "EZ", "HD", "IN", "AT" };
        var stats = diffs.ToDictionary(d => d, _ => new int[3]);

        foreach (var song in records.Values)
        {
            foreach (var d in diffs)
            {
                if (!song.TryGetValue(d, out var rec) || rec.Score <= 0)
                    continue;
                stats[d][0]++;
                if (rec.Fc != 0 || rec.Score == 1_000_000)
                    stats[d][1]++;
                if (rec.Score == 1_000_000)
                    stats[d][2]++;
            }
        }
        return stats;
    }

    public CloudSavePackage Clone() => new(Repack());
}
