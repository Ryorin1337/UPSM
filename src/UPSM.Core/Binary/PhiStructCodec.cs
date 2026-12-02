namespace UPSM.Core.Binary;

/// <summary>
/// Versioned binary serializer / deserializer for Phigros cloud-save entries
/// (gameKey, gameProgress, gameRecord, settings, user) and LeanCloud summary.
/// Matches UPSM/core/phi_struct.py byte-for-byte.
/// </summary>
public static class PhiStructCodec
{
    public static readonly string[] RecordDifficulties = { "EZ", "HD", "IN", "AT", "Legacy" };

    public static readonly IReadOnlyDictionary<string, int> LatestVersions = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["gameKey"] = 3,
        ["gameProgress"] = 6,
        ["gameRecord"] = 1,
        ["settings"] = 1,
        ["user"] = 1,
    };

    public static SettingsData ParseSettings(int version, byte[] payload)
    {
        if (version != 1)
            throw new NotSupportedException($"Unknown \"settings\" format version {version} (supported: 1).");

        var r = new PhiBinaryReader(payload);
        var s = new SettingsData
        {
            ChordSupport = r.ReadBit(),
            FcApIndicator = r.ReadBit(),
            EnableHitSound = r.ReadBit(),
            LowResolutionMode = r.ReadBit(),
            DeviceName = r.ReadString(),
            Bright = r.ReadSingle(),
            MusicVolume = r.ReadSingle(),
            EffectVolume = r.ReadSingle(),
            HitSoundVolume = r.ReadSingle(),
            SoundOffset = r.ReadSingle(),
            NoteScale = r.ReadSingle(),
        };
        EnsureConsumed(r, $"settings v{version}");
        return s;
    }

    public static byte[] BuildSettings(int version, SettingsData s)
    {
        if (version != 1)
            throw new NotSupportedException($"Cannot serialize unknown \"settings\" version {version}.");

        var w = new PhiBinaryWriter();
        w.WriteBit(s.ChordSupport);
        w.WriteBit(s.FcApIndicator);
        w.WriteBit(s.EnableHitSound);
        w.WriteBit(s.LowResolutionMode);
        w.WriteString(s.DeviceName);
        w.WriteSingle(s.Bright);
        w.WriteSingle(s.MusicVolume);
        w.WriteSingle(s.EffectVolume);
        w.WriteSingle(s.HitSoundVolume);
        w.WriteSingle(s.SoundOffset);
        w.WriteSingle(s.NoteScale);
        return w.ToArray();
    }

    public static UserProfileData ParseUser(int version, byte[] payload)
    {
        if (version != 1)
            throw new NotSupportedException($"Unknown \"user\" format version {version} (supported: 1).");

        var r = new PhiBinaryReader(payload);
        var u = new UserProfileData
        {
            ShowPlayerId = r.ReadByte(),
            SelfIntro = r.ReadString(),
            Avatar = r.ReadString(),
            Background = r.ReadString(),
        };
        EnsureConsumed(r, $"user v{version}");
        return u;
    }

    public static byte[] BuildUser(int version, UserProfileData u)
    {
        if (version != 1)
            throw new NotSupportedException($"Cannot serialize unknown \"user\" version {version}.");

        var w = new PhiBinaryWriter();
        w.WriteByte((byte)Math.Clamp(u.ShowPlayerId, 0, 255));
        w.WriteString(u.SelfIntro);
        w.WriteString(u.Avatar);
        w.WriteString(u.Background);
        return w.ToArray();
    }

    public static Dictionary<string, Dictionary<string, ChartScoreRecord>> ParseGameRecord(int version, byte[] payload)
    {
        if (version != 1)
            throw new NotSupportedException($"Unknown \"gameRecord\" format version {version} (supported: 1).");

        var r = new PhiBinaryReader(payload);
        int songCount = r.ReadVarInt();
        var records = new Dictionary<string, Dictionary<string, ChartScoreRecord>>(songCount, StringComparer.Ordinal);

        for (int i = 0; i < songCount; i++)
        {
            string songName = r.ReadString();
            if (songName.EndsWith(".0", StringComparison.Ordinal))
                songName = songName[..^2];

            int length = r.ReadVarInt();
            int endPos = r.Position + length;
            byte unlock = r.ReadByte();
            byte fullCombo = r.ReadByte();

            var songMap = new Dictionary<string, ChartScoreRecord>(StringComparer.Ordinal);
            records[songName] = songMap;

            for (int level = 0; level < 5; level++)
            {
                if (((unlock >> level) & 1) != 0)
                {
                    uint score = r.ReadUInt32();
                    float acc = r.ReadSingle();
                    int fc = (fullCombo >> level) & 1;
                    songMap[RecordDifficulties[level]] = new ChartScoreRecord
                    {
                        Score = (int)Math.Min(score, 1_000_000u),
                        Acc = acc,
                        Fc = fc,
                    };
                }
            }

            if (r.Position != endPos)
                throw new InvalidDataException($"gameRecord entry \"{songName}\" ended at byte {r.Position}, expected {endPos}.");
        }

        EnsureConsumed(r, $"gameRecord v{version}");
        return records;
    }

    public static byte[] BuildGameRecord(int version, IReadOnlyDictionary<string, Dictionary<string, ChartScoreRecord>> records)
    {
        if (version != 1)
            throw new NotSupportedException($"Cannot serialize unknown \"gameRecord\" version {version}.");

        var w = new PhiBinaryWriter();
        w.WriteVarInt(records.Count);

        foreach (var (name, song) in records)
        {
            w.WriteString(name.EndsWith(".0", StringComparison.Ordinal) ? name : name + ".0");

            var unlock = new int[8];
            var fullCombo = new int[8];
            var body = new PhiBinaryWriter();
            int present = 0;

            for (int idx = 0; idx < RecordDifficulties.Length; idx++)
            {
                string diff = RecordDifficulties[idx];
                if (!song.TryGetValue(diff, out var rec))
                    continue;
                present++;
                unlock[idx] = 1;
                fullCombo[idx] = rec.Fc != 0 ? 1 : 0;
                body.WriteUInt32(Math.Max(0, rec.Score));
                body.WriteSingle(rec.Acc);
            }

            w.WriteVarInt(present * 8 + 2);
            w.WriteBits(unlock);
            w.WriteBits(fullCombo);
            w.WriteBytes(body.ToArray());
        }

        return w.ToArray();
    }

    public static GameKeyData ParseGameKey(int version, byte[] payload)
    {
        if (version < 1 || version > 3)
            throw new NotSupportedException($"Unknown \"gameKey\" format version {version} (supported up to 3).");

        var r = new PhiBinaryReader(payload);
        var gk = new GameKeyData();

        int keyCount = r.ReadVarInt();
        for (int i = 0; i < keyCount; i++)
        {
            string name = r.ReadString();
            int length = r.ReadByte();
            var typeMask = r.ReadBits(5);
            int flagCount = Math.Max(0, length - 1);
            var flags = new int[flagCount];
            for (int j = 0; j < flagCount; j++)
            {
                flags[j] = r.ReadByte();
            }
            gk.KeyList[name] = new GameKeyEntry { Type = typeMask, Flag = flags };
        }

        gk.LanotaReadKeys = r.ReadBits(6);
        if (version >= 2)
        {
            gk.CamelliaReadKey = r.ReadBits(8);
        }
        if (version >= 3)
        {
            gk.SideStory4BeginReadKey = r.ReadByte();
            gk.OldScoreClearedV390 = r.ReadByte();
        }

        EnsureConsumed(r, $"gameKey v{version}");
        return gk;
    }

    public static int DetectKeyVersion(GameKeyData gk)
    {
        if (gk.OldScoreClearedV390 is not null || gk.SideStory4BeginReadKey is not null)
            return 3;
        if (gk.CamelliaReadKey is not null)
            return 2;
        return 1;
    }

    public static byte[] BuildGameKey(int version, GameKeyData gk)
    {
        if (version < 1 || version > 3)
            throw new NotSupportedException($"Cannot serialize unknown \"gameKey\" version {version}.");

        var w = new PhiBinaryWriter();
        w.WriteVarInt(gk.KeyList.Count);
        foreach (var (name, entry) in gk.KeyList)
        {
            w.WriteString(name);
            w.WriteByte((byte)(entry.Flag.Length + 1));
            w.WriteBits(NormalizeBits(entry.Type, 5));
            foreach (int flag in entry.Flag)
            {
                w.WriteByte((byte)Math.Clamp(flag, 0, 255));
            }
        }

        w.WriteBits(NormalizeBits(gk.LanotaReadKeys, 6));
        if (version >= 2)
        {
            w.WriteBits(NormalizeBits(gk.CamelliaReadKey, 8));
        }
        if (version >= 3)
        {
            w.WriteByte((byte)Math.Clamp(gk.SideStory4BeginReadKey ?? 0, 0, 255));
            w.WriteByte((byte)Math.Clamp(gk.OldScoreClearedV390 ?? 0, 0, 255));
        }
        return w.ToArray();
    }

    public static GameProgressData ParseGameProgress(int version, byte[] payload)
    {
        if (version < 1 || version > 6)
            throw new NotSupportedException($"Unknown \"gameProgress\" format version {version} (supported up to 6).");

        var r = new PhiBinaryReader(payload);
        var p = new GameProgressData
        {
            IsFirstRun = r.ReadBit(),
            LegacyChapterFinished = r.ReadBit(),
            AlreadyShowCollectionTip = r.ReadBit(),
            AlreadyShowAutoUnlockInTip = r.ReadBit(),
            Completed = r.ReadString(),
            SongUpdateInfo = r.ReadVarInt(),
            ChallengeModeRank = r.ReadUInt16(),
            Money = r.ReadMoney(),
            UnlockFlagOfSpasmodic = r.ReadBits(4),
            UnlockFlagOfIgallta = r.ReadBits(4),
            UnlockFlagOfRrharil = r.ReadBits(4),
            FlagOfSongRecordKey = r.ReadBits(8),
        };

        if (version >= 2)
        {
            p.RandomVersionUnlocked = r.ReadBits(6);
        }
        if (version >= 3)
        {
            p.Chapter8UnlockBegin = r.ReadBit();
            p.Chapter8UnlockSecondPhase = r.ReadBit();
            p.Chapter8Passed = r.ReadBit();
            p.Chapter8SongUnlocked = r.ReadBits(6);
        }
        if (version >= 4)
        {
            p.FlagOfSongRecordKeyTakumi = r.ReadBits(3);
        }
        if (version >= 5)
        {
            p.Chapter9UnlockBegin = r.ReadBit();
            p.Chapter9SecretChallengePendingLifeUnlock = r.ReadBit();
            p.Chapter9SongUnlocked = r.ReadBits(6);
            p.Chapter9SecretChallengeLifeTier = r.ReadNibbleLow();
            p.Chapter9SecretChallengeSelectedLifeTier = r.ReadNibbleHigh();
            p.Chapter9SecretPassword = r.ReadString();
        }
        if (version >= 6)
        {
            p.Chapter9Phase2SongUnlocked = r.ReadBits(6);
            p.Chapter9Phase2Begin = r.ReadBit();
            p.Chapter9Phase2Passed = r.ReadBit();
            p.C9BaselineChallengeReached = r.ReadBit();
            p.Chapter9Phase2Step = r.ReadByte();
        }

        EnsureConsumed(r, $"gameProgress v{version}");
        return p;
    }

    public static int DetectProgressVersion(GameProgressData p)
    {
        if (p.Chapter9Phase2Begin is not null || p.Chapter9Phase2SongUnlocked is not null || p.Chapter9Phase2Step is not null)
            return 6;
        if (p.Chapter9UnlockBegin is not null || p.Chapter9SongUnlocked is not null)
            return 5;
        if (p.FlagOfSongRecordKeyTakumi is not null)
            return 4;
        if (p.Chapter8UnlockBegin is not null || p.Chapter8SongUnlocked is not null)
            return 3;
        if (p.RandomVersionUnlocked is not null)
            return 2;
        return 1;
    }

    public static byte[] BuildGameProgress(int version, GameProgressData p)
    {
        if (version < 1 || version > 6)
            throw new NotSupportedException($"Cannot serialize unknown \"gameProgress\" version {version}.");

        var w = new PhiBinaryWriter();
        w.WriteBit(p.IsFirstRun);
        w.WriteBit(p.LegacyChapterFinished);
        w.WriteBit(p.AlreadyShowCollectionTip);
        w.WriteBit(p.AlreadyShowAutoUnlockInTip);
        w.WriteString(p.Completed);
        w.WriteVarInt(p.SongUpdateInfo);
        w.WriteUInt16(p.ChallengeModeRank);
        w.WriteMoney(p.Money);
        w.WriteBits(NormalizeBits(p.UnlockFlagOfSpasmodic, 4));
        w.WriteBits(NormalizeBits(p.UnlockFlagOfIgallta, 4));
        w.WriteBits(NormalizeBits(p.UnlockFlagOfRrharil, 4));
        w.WriteBits(NormalizeBits(p.FlagOfSongRecordKey, 8));

        if (version >= 2)
        {
            w.WriteBits(NormalizeBits(p.RandomVersionUnlocked, 6));
        }
        if (version >= 3)
        {
            w.WriteBit(p.Chapter8UnlockBegin ?? 0);
            w.WriteBit(p.Chapter8UnlockSecondPhase ?? 0);
            w.WriteBit(p.Chapter8Passed ?? 0);
            w.WriteBits(NormalizeBits(p.Chapter8SongUnlocked, 6));
        }
        if (version >= 4)
        {
            w.WriteBits(NormalizeBits(p.FlagOfSongRecordKeyTakumi, 3));
        }
        if (version >= 5)
        {
            w.WriteBit(p.Chapter9UnlockBegin ?? 0);
            w.WriteBit(p.Chapter9SecretChallengePendingLifeUnlock ?? 0);
            w.WriteBits(NormalizeBits(p.Chapter9SongUnlocked, 6));
            w.WriteNibbleLow(p.Chapter9SecretChallengeLifeTier ?? 0);
            w.WriteNibbleHigh(p.Chapter9SecretChallengeSelectedLifeTier ?? 0);
            w.WriteString(p.Chapter9SecretPassword ?? string.Empty);
        }
        if (version >= 6)
        {
            w.WriteBits(NormalizeBits(p.Chapter9Phase2SongUnlocked, 6));
            w.WriteBit(p.Chapter9Phase2Begin ?? 0);
            w.WriteBit(p.Chapter9Phase2Passed ?? 0);
            w.WriteBit(p.C9BaselineChallengeReached ?? 0);
            w.WriteByte((byte)Math.Clamp(p.Chapter9Phase2Step ?? 0, 0, 255));
        }

        return w.ToArray();
    }

    public static SummaryData ParseSummary(byte[] payload)
    {
        if (payload is null || payload.Length < 8)
            return new SummaryData();

        var r = new PhiBinaryReader(payload);
        var s = new SummaryData
        {
            SaveVersion = r.ReadByte(),
            Challenge = r.ReadUInt16(),
            Rks = r.ReadSingle(),
            GameVersion = r.ReadVarInt(),
            Avatar = r.ReadString(),
        };
        if (r.Remaining >= 6) s.Ez = r.ReadTriple();
        if (r.Remaining >= 6) s.Hd = r.ReadTriple();
        if (r.Remaining >= 6) s.In = r.ReadTriple();
        if (r.Remaining >= 6) s.At = r.ReadTriple();
        return s;
    }

    public static byte[] BuildSummary(SummaryData s)
    {
        var w = new PhiBinaryWriter();
        w.WriteByte((byte)Math.Clamp(s.SaveVersion, 0, 255));
        w.WriteUInt16(s.Challenge);
        w.WriteSingle(s.Rks);
        w.WriteVarInt(s.GameVersion);
        w.WriteString(s.Avatar);
        w.WriteTriple(s.Ez);
        w.WriteTriple(s.Hd);
        w.WriteTriple(s.In);
        w.WriteTriple(s.At);
        return w.ToArray();
    }

    private static int[] NormalizeBits(int[]? bits, int width)
    {
        var res = new int[width];
        if (bits is null) return res;
        int n = Math.Min(width, bits.Length);
        for (int i = 0; i < n; i++)
            res[i] = bits[i] != 0 ? 1 : 0;
        return res;
    }

    private static void EnsureConsumed(PhiBinaryReader r, string name)
    {
        if (r.Remaining != 0)
            throw new InvalidDataException($"Structure \"{name}\" left {r.Remaining} unread byte(s); save format may have changed.");
    }
}
