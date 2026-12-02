using System.Buffers.Binary;
using System.Globalization;
using UPSM.Core.Binary;

namespace UPSM.Core.Save;

/// <summary>
/// Bidirectional translation layer between Phigros cloud save structures
/// (gameProgress / settings / user) and local Unity PlayerPrefs keys.
/// Faithfully ports UPSM/core/local_bridge.py.
/// </summary>
public static class LocalBridge
{
    public static readonly string[] FlagOfSongRecordKey =
    {
        "YouaretheMiserable",
        "atruthseekerCommunicationwithUtopiawillbelost",
        "Shadow",
        "心之所向",
        "inferior",
        "DESTRUCTION321",
        "DistortedFate",
        "Cuvism",
    };

    public static readonly string?[] FlagOfSongRecordKeyTakumi =
    {
        "iLArtifact",
        "Stasis",
        null,
    };

    public static readonly string[] Chapter8Songs =
    {
        "CraveWave",
        "DESTRUCTION321",
        "DistortedFate",
        "Luminescence",
        "Retribution",
        "TheChariotREVIIVAL",
    };

    public static readonly string[] Chapter9Songs =
    {
        "Implexrough",
        "AboutTheUniverse",
        "Evanescent",
        "ExoplanetaryMirage",
        "EntranceToTheChaos",
        "S6",
    };

    public static readonly string[] UnlockFlagSongs = { "Spasmodic", "Igallta", "Rrharil" };
    public static readonly string[] UnlockFlagDiffs = { "EZ", "HD", "IN", "AT" };

    public static readonly Dictionary<string, string> LocalScaffolding = new(StringComparer.Ordinal)
    {
        ["__UNITY_PLAYERPREFS_VERSION__"] = "1",
        ["Screenmanager Resolution Width"] = "1920",
        ["Screenmanager Resolution Height"] = "1080",
        ["Screenmanager Fullscreen mode"] = "1",
        ["NeedUpdateSongsData"] = "0",
        ["setDspBuffer"] = "1",
    };

    public static string ToLocalBool(int value) => value != 0 ? "True" : "False";

    public static int FromLocalBool(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        var v = value.Trim().ToLowerInvariant();
        return v is "" or "0" or "false" or "no" ? 0 : 1;
    }

    public static string FormatFloat32Shortest(float value)
    {
        if (MathF.Abs(value - MathF.Truncate(value)) < 1e-7f && MathF.Abs(value) < 1e7f)
            return ((long)value).ToString(CultureInfo.InvariantCulture);
        return value.ToString("G9", CultureInfo.InvariantCulture);
    }

    public static Dictionary<string, string> ProgressToLocal(GameProgressData? p)
    {
        var outMap = new Dictionary<string, string>(StringComparer.Ordinal);
        if (p is null) return outMap;

        outMap["finishLegacyChapter"] = ToLocalBool(p.LegacyChapterFinished);
        outMap["AlreadyShowCollectionTip"] = ToLocalBool(p.AlreadyShowCollectionTip);
        outMap["GameCompleted"] = p.Completed;
        outMap["NeedUpdateSongsData"] = p.SongUpdateInfo.ToString(CultureInfo.InvariantCulture);
        outMap["ChallengeModeRank"] = p.ChallengeModeRank.ToString(CultureInfo.InvariantCulture);
        outMap["IsFirstRun"] = p.IsFirstRun != 0 ? "1" : "0";

        if (p.Chapter8UnlockBegin is int c8b) outMap["chapter8UnlockBegin"] = ToLocalBool(c8b);
        if (p.Chapter8UnlockSecondPhase is int c8s) outMap["chapter8UnlockSecondPhase"] = ToLocalBool(c8s);
        if (p.Chapter8Passed is int c8p) outMap["chapter8Passed"] = ToLocalBool(c8p);
        if (p.Chapter9UnlockBegin is int c9b) outMap["Chapter9UnlockBegin"] = ToLocalBool(c9b);
        if (p.Chapter9SecretPassword is not null) outMap["Chapter9SecretPassword"] = p.Chapter9SecretPassword;
        if (p.Chapter9SecretChallengeLifeTier is int c9lt) outMap["C9SecretChallengeLifeTier"] = c9lt.ToString(CultureInfo.InvariantCulture);
        if (p.Chapter9SecretChallengeSelectedLifeTier is int c9slt) outMap["C9SecretChallengeSelectedLifeTier"] = c9slt.ToString(CultureInfo.InvariantCulture);

        for (int i = 0; i < FlagOfSongRecordKey.Length && i < p.FlagOfSongRecordKey.Length; i++)
            outMap[$"{FlagOfSongRecordKey[i]}INSGrade"] = ToLocalBool(p.FlagOfSongRecordKey[i]);

        if (p.FlagOfSongRecordKeyTakumi is not null)
        {
            for (int i = 0; i < FlagOfSongRecordKeyTakumi.Length && i < p.FlagOfSongRecordKeyTakumi.Length; i++)
            {
                if (FlagOfSongRecordKeyTakumi[i] is { } name)
                    outMap[$"{name}INSGrade"] = ToLocalBool(p.FlagOfSongRecordKeyTakumi[i]);
            }
        }

        WriteSideStoryFlags(outMap, "Spasmodic", p.UnlockFlagOfSpasmodic);
        WriteSideStoryFlags(outMap, "Igallta", p.UnlockFlagOfIgallta);
        WriteSideStoryFlags(outMap, "Rrharil", p.UnlockFlagOfRrharil);

        if (p.Chapter8SongUnlocked is not null)
        {
            for (int i = 0; i < Chapter8Songs.Length && i < p.Chapter8SongUnlocked.Length; i++)
                outMap[$"C8{Chapter8Songs[i]}Unlocked"] = ToLocalBool(p.Chapter8SongUnlocked[i]);
        }
        if (p.Chapter9SongUnlocked is not null)
        {
            for (int i = 0; i < Chapter9Songs.Length && i < p.Chapter9SongUnlocked.Length; i++)
                outMap[$"C9{Chapter9Songs[i]}Unlocked"] = ToLocalBool(p.Chapter9SongUnlocked[i]);
        }
        if (p.RandomVersionUnlocked is not null)
        {
            for (int i = 0; i < 6 && i < p.RandomVersionUnlocked.Length; i++)
                outMap[$"randomVersionUnlocked{i + 1}"] = ToLocalBool(p.RandomVersionUnlocked[i]);
        }

        return outMap;
    }

    public static void ApplyLocalToProgress(IReadOnlyDictionary<string, SaveEntry> dataMap, GameProgressData p)
    {
        string? Local(string key) => dataMap.TryGetValue(key, out var item) ? item.Value : null;

        if (Local("finishLegacyChapter") is { } flc) p.LegacyChapterFinished = FromLocalBool(flc);
        if (Local("AlreadyShowCollectionTip") is { } ast) p.AlreadyShowCollectionTip = FromLocalBool(ast);
        if (Local("IsFirstRun") is { } ifr) p.IsFirstRun = FromLocalBool(ifr);
        if (Local("GameCompleted") is { } gc) p.Completed = gc;
        if (Local("NeedUpdateSongsData") is { } nusd && int.TryParse(nusd, out int nusdInt)) p.SongUpdateInfo = nusdInt;
        if (Local("ChallengeModeRank") is { } cmr && int.TryParse(cmr, out int cmrInt)) p.ChallengeModeRank = Math.Clamp(cmrInt, 0, ushort.MaxValue);

        for (int i = 0; i < 5; i++)
        {
            if (Local($"NumOfMoney{i}") is { } mv && int.TryParse(mv, out int mInt))
                p.Money[i] = Math.Clamp(mInt, 0, ushort.MaxValue);
        }

        if (p.Chapter8UnlockBegin is not null && Local("chapter8UnlockBegin") is { } c8b) p.Chapter8UnlockBegin = FromLocalBool(c8b);
        if (p.Chapter8UnlockSecondPhase is not null && Local("chapter8UnlockSecondPhase") is { } c8s) p.Chapter8UnlockSecondPhase = FromLocalBool(c8s);
        if (p.Chapter8Passed is not null && Local("chapter8Passed") is { } c8p) p.Chapter8Passed = FromLocalBool(c8p);
        if (p.Chapter9UnlockBegin is not null && Local("Chapter9UnlockBegin") is { } c9b) p.Chapter9UnlockBegin = FromLocalBool(c9b);
        if (p.Chapter9SecretPassword is not null && Local("Chapter9SecretPassword") is { } pwd) p.Chapter9SecretPassword = pwd;
        if (p.Chapter9SecretChallengeLifeTier is not null && Local("C9SecretChallengeLifeTier") is { } lt && int.TryParse(lt, out int ltInt)) p.Chapter9SecretChallengeLifeTier = ltInt;
        if (p.Chapter9SecretChallengeSelectedLifeTier is not null && Local("C9SecretChallengeSelectedLifeTier") is { } slt && int.TryParse(slt, out int sltInt)) p.Chapter9SecretChallengeSelectedLifeTier = sltInt;

        void CollectBits(int[]? target, IReadOnlyList<string?> keys)
        {
            if (target is null) return;
            bool anyPresent = false;
            for (int i = 0; i < keys.Count && i < target.Length; i++)
            {
                if (keys[i] is { } k && Local(k) is { } v)
                {
                    anyPresent = true;
                    target[i] = FromLocalBool(v);
                }
            }
            _ = anyPresent;
        }

        CollectBits(p.FlagOfSongRecordKey, FlagOfSongRecordKey.Select(n => $"{n}INSGrade").ToArray());
        CollectBits(p.FlagOfSongRecordKeyTakumi, FlagOfSongRecordKeyTakumi.Select(n => n is null ? null : $"{n}INSGrade").ToArray());
        CollectBits(p.UnlockFlagOfSpasmodic, UnlockFlagDiffs.Select(d => $"unlockFlagOfSpasmodic{d}").ToArray());
        CollectBits(p.UnlockFlagOfIgallta, UnlockFlagDiffs.Select(d => $"unlockFlagOfIgallta{d}").ToArray());
        CollectBits(p.UnlockFlagOfRrharil, UnlockFlagDiffs.Select(d => $"unlockFlagOfRrharil{d}").ToArray());
        CollectBits(p.Chapter8SongUnlocked, Chapter8Songs.Select(n => $"C8{n}Unlocked").ToArray());
        CollectBits(p.Chapter9SongUnlocked, Chapter9Songs.Select(n => $"C9{n}Unlocked").ToArray());
        CollectBits(p.RandomVersionUnlocked, Enumerable.Range(1, 6).Select(i => $"randomVersionUnlocked{i}").ToArray());
    }

    public static Dictionary<string, string> SettingsToLocal(SettingsData? s)
    {
        var outMap = new Dictionary<string, string>(StringComparer.Ordinal);
        if (s is null) return outMap;

        outMap["chordSupport"] = ToLocalBool(s.ChordSupport);
        outMap["aPfCisOn"] = ToLocalBool(s.FcApIndicator);
        outMap["hitFxIsOn"] = ToLocalBool(s.EnableHitSound);
        outMap["IsLowRes"] = ToLocalBool(s.LowResolutionMode);
        outMap["bright"] = FormatFloat32Shortest(s.Bright);
        outMap["musicVolume"] = FormatFloat32Shortest(s.MusicVolume);
        outMap["SEVolume"] = FormatFloat32Shortest(s.EffectVolume);
        outMap["HitFXVolume"] = FormatFloat32Shortest(s.HitSoundVolume);
        outMap["offset"] = FormatFloat32Shortest(s.SoundOffset);
        outMap["noteScale"] = FormatFloat32Shortest(s.NoteScale);
        return outMap;
    }

    public static void ApplyLocalToSettings(IReadOnlyDictionary<string, SaveEntry> dataMap, SettingsData s)
    {
        if (dataMap.TryGetValue("chordSupport", out var cs)) s.ChordSupport = FromLocalBool(cs.Value);
        if (dataMap.TryGetValue("aPfCisOn", out var ap)) s.FcApIndicator = FromLocalBool(ap.Value);
        if (dataMap.TryGetValue("hitFxIsOn", out var hf)) s.EnableHitSound = FromLocalBool(hf.Value);
        if (dataMap.TryGetValue("IsLowRes", out var lr)) s.LowResolutionMode = FromLocalBool(lr.Value);

        static float? ReadFloat(IReadOnlyDictionary<string, SaveEntry> map, string key) =>
            map.TryGetValue(key, out var item) && float.TryParse(item.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v)
                ? v : null;

        if (ReadFloat(dataMap, "bright") is { } br) s.Bright = Math.Clamp(br, 0f, 1f);
        if (ReadFloat(dataMap, "musicVolume") is { } mv) s.MusicVolume = Math.Clamp(mv, 0f, 1f);
        if (ReadFloat(dataMap, "SEVolume") is { } ev) s.EffectVolume = Math.Clamp(ev, 0f, 1f);
        if (ReadFloat(dataMap, "HitFXVolume") is { } hv) s.HitSoundVolume = Math.Clamp(hv, 0f, 1f);
        if (ReadFloat(dataMap, "offset") is { } of) s.SoundOffset = of;
        if (ReadFloat(dataMap, "noteScale") is { } ns) s.NoteScale = ns;
    }

    public static Dictionary<string, string> UserToLocal(UserProfileData? u)
    {
        var outMap = new Dictionary<string, string>(StringComparer.Ordinal);
        if (u is null) return outMap;
        outMap["selfIntro"] = u.SelfIntro;
        outMap["UserIconKeyName"] = u.Avatar;
        outMap["UserIllustrationKeyName"] = u.Background;
        outMap["PlayerIdAppear"] = ToLocalBool(u.ShowPlayerId);
        return outMap;
    }

    public static void ApplyLocalToUser(IReadOnlyDictionary<string, SaveEntry> dataMap, UserProfileData u)
    {
        if (dataMap.TryGetValue("selfIntro", out var si)) u.SelfIntro = si.Value;
        if (dataMap.TryGetValue("UserIconKeyName", out var av)) u.Avatar = av.Value;
        if (dataMap.TryGetValue("UserIllustrationKeyName", out var bg)) u.Background = bg.Value;
        if (dataMap.TryGetValue("PlayerIdAppear", out var pid)) u.ShowPlayerId = FromLocalBool(pid.Value);
    }

    private static void WriteSideStoryFlags(Dictionary<string, string> outMap, string song, int[] bits)
    {
        for (int i = 0; i < UnlockFlagDiffs.Length && i < bits.Length; i++)
            outMap[$"unlockFlagOf{song}{UnlockFlagDiffs[i]}"] = ToLocalBool(bits[i]);
    }
}
