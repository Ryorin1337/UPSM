using System.Text.Json.Serialization;

namespace UPSM.Core.Binary;

public sealed class SettingsData
{
    public int ChordSupport { get; set; } = 1;
    public int FcApIndicator { get; set; } = 1;
    public int EnableHitSound { get; set; } = 1;
    public int LowResolutionMode { get; set; } = 0;
    public string DeviceName { get; set; } = "Phigros";
    public float Bright { get; set; } = 1.0f;
    public float MusicVolume { get; set; } = 1.0f;
    public float EffectVolume { get; set; } = 1.0f;
    public float HitSoundVolume { get; set; } = 1.0f;
    public float SoundOffset { get; set; } = 0.0f;
    public float NoteScale { get; set; } = 1.0f;

    public SettingsData Clone() => (SettingsData)MemberwiseClone();
}

public sealed class UserProfileData
{
    public int ShowPlayerId { get; set; } = 1;
    public string SelfIntro { get; set; } = string.Empty;
    public string Avatar { get; set; } = "Introduction";
    public string Background { get; set; } = "Introduction";

    public UserProfileData Clone() => (UserProfileData)MemberwiseClone();
}

public sealed class ChartScoreRecord
{
    public int Score { get; set; }
    public float Acc { get; set; }
    public int Fc { get; set; }

    public ChartScoreRecord Clone() => new() { Score = Score, Acc = Acc, Fc = Fc };
}

public sealed class GameKeyEntry
{
    public int[] Type { get; set; } = new int[5];
    public int[] Flag { get; set; } = Array.Empty<int>();

    public int[] ToSlots()
    {
        var slots = new int[5];
        int flagIdx = 0;
        for (int i = 0; i < Math.Min(5, Type.Length); i++)
        {
            if (Type[i] != 0)
            {
                slots[i] = flagIdx < Flag.Length ? Flag[flagIdx] : 1;
                flagIdx++;
            }
        }
        return slots;
    }

    public static GameKeyEntry FromSlots(ReadOnlySpan<int> slots)
    {
        var mask = new int[5];
        var flags = new List<int>(5);
        for (int i = 0; i < 5; i++)
        {
            int v = i < slots.Length ? slots[i] : 0;
            if (v > 0)
            {
                mask[i] = 1;
                flags.Add(v);
            }
        }
        return new GameKeyEntry { Type = mask, Flag = flags.ToArray() };
    }

    public GameKeyEntry Clone() => new()
    {
        Type = (int[])Type.Clone(),
        Flag = (int[])Flag.Clone()
    };
}

public sealed class GameKeyData
{
    public Dictionary<string, GameKeyEntry> KeyList { get; set; } = new(StringComparer.Ordinal);
    public int[] LanotaReadKeys { get; set; } = new int[6];
    public int[]? CamelliaReadKey { get; set; }
    public int? SideStory4BeginReadKey { get; set; }
    public int? OldScoreClearedV390 { get; set; }

    public GameKeyData Clone()
    {
        var clone = new GameKeyData
        {
            LanotaReadKeys = (int[])LanotaReadKeys.Clone(),
            CamelliaReadKey = CamelliaReadKey is null ? null : (int[])CamelliaReadKey.Clone(),
            SideStory4BeginReadKey = SideStory4BeginReadKey,
            OldScoreClearedV390 = OldScoreClearedV390,
        };
        foreach (var (k, v) in KeyList)
            clone.KeyList[k] = v.Clone();
        return clone;
    }
}

public sealed class GameProgressData
{
    // v1
    public int IsFirstRun { get; set; }
    public int LegacyChapterFinished { get; set; }
    public int AlreadyShowCollectionTip { get; set; }
    public int AlreadyShowAutoUnlockInTip { get; set; }
    public string Completed { get; set; } = string.Empty;
    public int SongUpdateInfo { get; set; }
    public int ChallengeModeRank { get; set; }
    public int[] Money { get; set; } = new int[5];
    public int[] UnlockFlagOfSpasmodic { get; set; } = new int[4];
    public int[] UnlockFlagOfIgallta { get; set; } = new int[4];
    public int[] UnlockFlagOfRrharil { get; set; } = new int[4];
    public int[] FlagOfSongRecordKey { get; set; } = new int[8];

    // v2
    public int[]? RandomVersionUnlocked { get; set; }

    // v3
    public int? Chapter8UnlockBegin { get; set; }
    public int? Chapter8UnlockSecondPhase { get; set; }
    public int? Chapter8Passed { get; set; }
    public int[]? Chapter8SongUnlocked { get; set; }

    // v4
    public int[]? FlagOfSongRecordKeyTakumi { get; set; }

    // v5
    public int? Chapter9UnlockBegin { get; set; }
    public int? Chapter9SecretChallengePendingLifeUnlock { get; set; }
    public int[]? Chapter9SongUnlocked { get; set; }
    public int? Chapter9SecretChallengeLifeTier { get; set; }
    public int? Chapter9SecretChallengeSelectedLifeTier { get; set; }
    public string? Chapter9SecretPassword { get; set; }

    // v6
    public int[]? Chapter9Phase2SongUnlocked { get; set; }
    public int? Chapter9Phase2Begin { get; set; }
    public int? Chapter9Phase2Passed { get; set; }
    public int? C9BaselineChallengeReached { get; set; }
    public int? Chapter9Phase2Step { get; set; }

    public GameProgressData Clone() => new()
    {
        IsFirstRun = IsFirstRun,
        LegacyChapterFinished = LegacyChapterFinished,
        AlreadyShowCollectionTip = AlreadyShowCollectionTip,
        AlreadyShowAutoUnlockInTip = AlreadyShowAutoUnlockInTip,
        Completed = Completed,
        SongUpdateInfo = SongUpdateInfo,
        ChallengeModeRank = ChallengeModeRank,
        Money = (int[])Money.Clone(),
        UnlockFlagOfSpasmodic = (int[])UnlockFlagOfSpasmodic.Clone(),
        UnlockFlagOfIgallta = (int[])UnlockFlagOfIgallta.Clone(),
        UnlockFlagOfRrharil = (int[])UnlockFlagOfRrharil.Clone(),
        FlagOfSongRecordKey = (int[])FlagOfSongRecordKey.Clone(),
        RandomVersionUnlocked = RandomVersionUnlocked is null ? null : (int[])RandomVersionUnlocked.Clone(),
        Chapter8UnlockBegin = Chapter8UnlockBegin,
        Chapter8UnlockSecondPhase = Chapter8UnlockSecondPhase,
        Chapter8Passed = Chapter8Passed,
        Chapter8SongUnlocked = Chapter8SongUnlocked is null ? null : (int[])Chapter8SongUnlocked.Clone(),
        FlagOfSongRecordKeyTakumi = FlagOfSongRecordKeyTakumi is null ? null : (int[])FlagOfSongRecordKeyTakumi.Clone(),
        Chapter9UnlockBegin = Chapter9UnlockBegin,
        Chapter9SecretChallengePendingLifeUnlock = Chapter9SecretChallengePendingLifeUnlock,
        Chapter9SongUnlocked = Chapter9SongUnlocked is null ? null : (int[])Chapter9SongUnlocked.Clone(),
        Chapter9SecretChallengeLifeTier = Chapter9SecretChallengeLifeTier,
        Chapter9SecretChallengeSelectedLifeTier = Chapter9SecretChallengeSelectedLifeTier,
        Chapter9SecretPassword = Chapter9SecretPassword,
        Chapter9Phase2SongUnlocked = Chapter9Phase2SongUnlocked is null ? null : (int[])Chapter9Phase2SongUnlocked.Clone(),
        Chapter9Phase2Begin = Chapter9Phase2Begin,
        Chapter9Phase2Passed = Chapter9Phase2Passed,
        C9BaselineChallengeReached = C9BaselineChallengeReached,
        Chapter9Phase2Step = Chapter9Phase2Step,
    };
}

public sealed class SummaryData
{
    public int SaveVersion { get; set; } = 7;
    public int Challenge { get; set; }
    public float Rks { get; set; }
    public int GameVersion { get; set; } = 1;
    public string Avatar { get; set; } = "Introduction";
    public int[] Ez { get; set; } = new int[3];
    public int[] Hd { get; set; } = new int[3];
    public int[] In { get; set; } = new int[3];
    public int[] At { get; set; } = new int[3];

    [JsonIgnore]
    public int RankLevel => Challenge / 100;

    [JsonIgnore]
    public int RankNum => Challenge % 100;
}
