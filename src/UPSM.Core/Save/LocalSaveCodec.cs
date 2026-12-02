using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UPSM.Core.Binary;
using UPSM.Core.Crypto;

namespace UPSM.Core.Save;

public sealed class SaveEntry
{
    public string Tag { get; set; } = "string";
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public bool IsEncrypted { get; set; } = true;
}

public sealed record ParsedSaveBundle(
    string FormatDescription,
    bool IsCloudSave,
    Dictionary<string, SaveEntry> DataMap,
    Dictionary<string, Dictionary<string, ChartScoreRecord>> Records,
    Dictionary<(string Category, string KeyName), int> Unlocks,
    Dictionary<string, int> CollectionTextOpened,
    CloudSavePackage? CloudPackage);

/// <summary>
/// Reads and writes all 3 Phigros save formats:
///   1. Cloud .save ZIP archive (PK magic)
///   2. Decrypted JSON (flat or FormatSave nested)
///   3. Encrypted Unity PlayerPrefs XML (FastXmlSerializer byte-compatible)
/// </summary>
public static partial class LocalSaveCodec
{
    public const int SlotCollectionRead = 0;
    public const int SlotSingle = 1;
    public const int SlotCollection = 2;
    public const int SlotIllustration = 3;
    public const int SlotAvatar = 4;

    public const string CollectionReadSuffix = "CollectionTextOpened";
    private const string UnityVersionKey = "__UNITY_PLAYERPREFS_VERSION__";

    [GeneratedRegex(@"^(?<song>.+)\.Record\.(?<diff>EZ|HD|IN|AT|Legacy)$", RegexOptions.Compiled)]
    private static partial Regex RecordKeyRegex();

    public static bool LooksLikeCloudSave(ReadOnlySpan<byte> bytes, string? filename = null) =>
        (bytes.Length >= 2 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K')
        || (filename?.EndsWith(".save", StringComparison.OrdinalIgnoreCase) ?? false);

    public static ParsedSaveBundle ParseAny(byte[] bytes, string filename = "")
    {
        if (LooksLikeCloudSave(bytes, filename))
        {
            var pkg = new CloudSavePackage(bytes);
            var dataMap = CloudPackageToDataMap(pkg);
            var (records, unlocks, textOpened) = ExtractStructuredFromDataMap(dataMap);
            return new ParsedSaveBundle("Phigros 云存档 (.save)", true, dataMap, records, unlocks, textOpened, pkg);
        }

        string text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF').Trim();
        if (text.StartsWith('{') || filename.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            var dataMap = ParseJsonToDataMap(text);
            var (records, unlocks, textOpened) = ExtractStructuredFromDataMap(dataMap);
            return new ParsedSaveBundle("明文 JSON (.json)", false, dataMap, records, unlocks, textOpened, null);
        }

        var xmlMap = ParseXmlToDataMap(bytes);
        var (xRecs, xUnlocks, xText) = ExtractStructuredFromDataMap(xmlMap);
        return new ParsedSaveBundle("加密 PlayerPrefs XML (.xml)", false, xmlMap, xRecs, xUnlocks, xText, null);
    }

    public static Dictionary<string, SaveEntry> ParseXmlToDataMap(byte[] xmlBytes)
    {
        using var ms = new MemoryStream(xmlBytes, writable: false);
        var doc = XDocument.Load(ms);
        var root = doc.Root ?? throw new InvalidDataException("XML save has no root element.");
        var map = new Dictionary<string, SaveEntry>(StringComparer.Ordinal);

        foreach (var child in root.Elements())
        {
            string tag = child.Name.LocalName;
            string rawName = (string?)child.Attribute("name") ?? string.Empty;
            if (tag == "string")
            {
                string rawVal = child.Value;
                var (decName, isEnc) = PhiCrypto.AesDecryptString(rawName);
                string decVal = isEnc
                    ? PhiCrypto.AesDecryptString(rawVal).Value
                    : Uri.UnescapeDataString(rawVal);
                map[decName] = new SaveEntry { Tag = "string", Name = decName, Value = decVal, IsEncrypted = isEnc };
            }
            else if (tag == "int")
            {
                string decName = Uri.UnescapeDataString(rawName);
                string val = (string?)child.Attribute("value") ?? string.Empty;
                map[decName] = new SaveEntry { Tag = "int", Name = decName, Value = val, IsEncrypted = false };
            }
            else
            {
                string decName = Uri.UnescapeDataString(rawName);
                string val = !string.IsNullOrEmpty(child.Value)
                    ? child.Value
                    : ((string?)child.Attribute("value") ?? string.Empty);
                map[decName] = new SaveEntry { Tag = tag, Name = decName, Value = val, IsEncrypted = false };
            }
        }

        return map;
    }

    public static Dictionary<string, SaveEntry> ParseJsonToDataMap(string jsonText)
    {
        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("JSON save root must be an object.");

        var map = new Dictionary<string, SaveEntry>(StringComparer.Ordinal);
        bool isNested = root.TryGetProperty("record", out _)
            || root.TryGetProperty("info", out _)
            || root.TryGetProperty("key", out _);

        if (isNested)
        {
            if (root.TryGetProperty("int", out var intObj) && intObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in intObj.EnumerateObject())
                    map[p.Name] = new SaveEntry { Tag = "int", Name = p.Name, Value = JsonElementToString(p.Value), IsEncrypted = false };
            }
            if (root.TryGetProperty("record", out var recObj) && recObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in recObj.EnumerateObject())
                {
                    string v = p.Value.ValueKind == JsonValueKind.String ? (p.Value.GetString() ?? "") : p.Value.GetRawText();
                    map[p.Name] = new SaveEntry { Tag = "string", Name = p.Name, Value = v, IsEncrypted = true };
                }
            }
            if (root.TryGetProperty("key", out var keyObj) && keyObj.ValueKind == JsonValueKind.Object)
            {
                var heads = new (string Section, string Prefix)[]
                {
                    ("single", "0key"), ("collection", "1key"), ("illustration", "2key"), ("avatar", "3key")
                };
                foreach (var (sec, prefix) in heads)
                {
                    if (keyObj.TryGetProperty(sec, out var secObj) && secObj.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var p in secObj.EnumerateObject())
                        {
                            string k = prefix + p.Name;
                            map[k] = new SaveEntry { Tag = "string", Name = k, Value = JsonElementToString(p.Value), IsEncrypted = true };
                        }
                    }
                }
            }
            if (root.TryGetProperty("open", out var openObj) && openObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in openObj.EnumerateObject())
                {
                    string k = p.Name + CollectionReadSuffix;
                    map[k] = new SaveEntry { Tag = "string", Name = k, Value = JsonElementToString(p.Value), IsEncrypted = true };
                }
            }
            if (root.TryGetProperty("grade", out var gradeObj) && gradeObj.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in gradeObj.EnumerateObject())
                {
                    string k = p.Name + "Grade";
                    map[k] = new SaveEntry { Tag = "string", Name = k, Value = JsonElementToString(p.Value), IsEncrypted = true };
                }
            }
            foreach (var sec in new[] { "info", "lock", "other" })
            {
                if (root.TryGetProperty(sec, out var secObj) && secObj.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in secObj.EnumerateObject())
                        map[p.Name] = new SaveEntry
                        {
                            Tag = "string",
                            Name = p.Name,
                            Value = JsonElementToString(p.Value),
                            IsEncrypted = p.Name is not ("unity.player_session_count" or "unity.player_sessionid"),
                        };
                }
            }
        }
        else
        {
            var intKeys = new HashSet<string>(StringComparer.Ordinal)
            {
                "__UNITY_PLAYERPREFS_VERSION__",
                "Screenmanager%20Resolution%20Width",
                "Screenmanager%20Resolution%20Height",
                "NeedUpdateSongsData",
                "setDspBuffer",
            };
            foreach (var p in root.EnumerateObject())
            {
                bool isInt = intKeys.Contains(p.Name);
                string v = p.Value.ValueKind == JsonValueKind.String ? (p.Value.GetString() ?? "") : p.Value.GetRawText();
                map[p.Name] = new SaveEntry
                {
                    Tag = isInt ? "int" : "string",
                    Name = p.Name,
                    Value = v,
                    IsEncrypted = !isInt && p.Name is not ("unity.player_session_count" or "unity.player_sessionid"),
                };
            }
        }

        return map;
    }

    public static Dictionary<string, SaveEntry> CloudPackageToDataMap(CloudSavePackage pkg)
    {
        var map = new Dictionary<string, SaveEntry>(StringComparer.Ordinal);
        void Put(string name, string value, string tag = "string", bool encrypted = true) =>
            map[name] = new SaveEntry { Tag = tag, Name = name, Value = value, IsEncrypted = encrypted };

        if (pkg.GameRecord is not null)
        {
            foreach (var (songId, diffs) in pkg.GameRecord)
            {
                string fullId = songId.EndsWith(".0", StringComparison.Ordinal) ? songId : songId + ".0";
                foreach (var (diff, rec) in diffs)
                {
                    int c = (rec.Fc != 0 || rec.Score == 1_000_000) ? 1 : 0;
                    string json = JsonSerializer.Serialize(new { s = rec.Score, a = rec.Acc, c });
                    Put($"{fullId}.Record.{diff}", json);
                }
            }
        }

        if (pkg.GameKey is { } gk)
        {
            foreach (var (name, entry) in gk.KeyList)
            {
                int[] slots = entry.ToSlots();
                for (int slot = 0; slot < slots.Length; slot++)
                {
                    if (slots[slot] > 0)
                        Put(LocalKeyName(slot, name), slots[slot].ToString(CultureInfo.InvariantCulture));
                }
            }

            Put("LanotaReadKeys", FormatIntArray(gk.LanotaReadKeys), encrypted: false);
            if (gk.CamelliaReadKey is not null) Put("CamelliaReadKey", FormatIntArray(gk.CamelliaReadKey), encrypted: false);
            if (gk.SideStory4BeginReadKey is int ss4) Put("SideStory4BeginReadKey", ss4.ToString(CultureInfo.InvariantCulture), encrypted: false);
            if (gk.OldScoreClearedV390 is int osc) Put("OldScoreClearedV390", osc.ToString(CultureInfo.InvariantCulture), encrypted: false);
        }

        if (pkg.GameProgress is { } gp)
        {
            for (int i = 0; i < 5; i++)
                Put($"NumOfMoney{i}", (i < gp.Money.Length ? gp.Money[i] : 0).ToString(CultureInfo.InvariantCulture));

            foreach (var (k, v) in LocalBridge.ProgressToLocal(gp))
                Put(k, v, encrypted: k != "ChallengeModeRank");
        }

        foreach (var (k, v) in LocalBridge.SettingsToLocal(pkg.Settings))
            Put(k, v);
        foreach (var (k, v) in LocalBridge.UserToLocal(pkg.User))
            Put(k, v);

        foreach (var (k, v) in LocalBridge.LocalScaffolding)
        {
            if (!map.ContainsKey(k))
                map[k] = new SaveEntry { Tag = "int", Name = k, Value = v, IsEncrypted = false };
        }

        return map;
    }

    public static (
        Dictionary<string, Dictionary<string, ChartScoreRecord>> Records,
        Dictionary<(string Category, string KeyName), int> Unlocks,
        Dictionary<string, int> CollectionTextOpened)
        ExtractStructuredFromDataMap(IReadOnlyDictionary<string, SaveEntry> dataMap)
    {
        var records = new Dictionary<string, Dictionary<string, ChartScoreRecord>>(StringComparer.Ordinal);
        var unlocks = new Dictionary<(string, string), int>();
        var textOpened = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var (name, item) in dataMap)
        {
            var m = RecordKeyRegex().Match(name);
            if (m.Success)
            {
                string sid = m.Groups["song"].Value;
                if (sid.EndsWith(".0", StringComparison.Ordinal)) sid = sid[..^2];
                string diff = m.Groups["diff"].Value;

                try
                {
                    using var doc = JsonDocument.Parse(item.Value);
                    var r = doc.RootElement;
                    int score = r.TryGetProperty("s", out var sp) ? sp.GetInt32() : 0;
                    float acc = r.TryGetProperty("a", out var ap) ? ap.GetSingle() : 0f;
                    int c = r.TryGetProperty("c", out var cp) ? cp.GetInt32() : 0;
                    if (score > 0 || acc > 0 || c > 0)
                    {
                        if (!records.TryGetValue(sid, out var songMap))
                            records[sid] = songMap = new(StringComparer.Ordinal);
                        songMap[diff] = new ChartScoreRecord
                        {
                            Score = Math.Clamp(score, 0, 1_000_000),
                            Acc = Math.Clamp(acc, 0f, 100f),
                            Fc = (c != 0 || score == 1_000_000) ? 1 : 0,
                        };
                    }
                }
                catch
                {
                    // Ignore malformed record JSON
                }
                continue;
            }

            if (name.StartsWith("0key", StringComparison.Ordinal) && ParsePositiveFlag(item.Value) > 0)
                unlocks[("single", name[4..])] = 1;
            else if (name.StartsWith("1key", StringComparison.Ordinal) && ParsePositiveFlag(item.Value) is int colCount and > 0)
                unlocks[("collection", name[4..])] = colCount;
            else if (name.StartsWith("2key", StringComparison.Ordinal) && ParsePositiveFlag(item.Value) > 0)
                unlocks[("illustration", name[4..])] = 1;
            else if (name.StartsWith("3key", StringComparison.Ordinal) && ParsePositiveFlag(item.Value) > 0)
                unlocks[("avatar", name[4..])] = 1;
            else if (name.EndsWith(CollectionReadSuffix, StringComparison.Ordinal) && name.Length > CollectionReadSuffix.Length)
                textOpened[name[..^CollectionReadSuffix.Length]] = ParsePositiveFlag(item.Value);
            else if (name.EndsWith("SGrade", StringComparison.Ordinal) && string.Equals(item.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                unlocks[("grade", name)] = 1;
        }

        return (records, unlocks, textOpened);
    }

    public static string LocalKeyName(int slot, string name) => slot switch
    {
        SlotCollectionRead => name + CollectionReadSuffix,
        SlotSingle => "0key" + name,
        SlotCollection => "1key" + name,
        SlotIllustration => "2key" + name,
        SlotAvatar => "3key" + name,
        _ => throw new ArgumentOutOfRangeException(nameof(slot)),
    };

    /// <summary>
    /// Matches UPSM/core/save_parser.py grade_key_title():
    /// keeps only Unicode letters (category L*) and decimal digits (category Nd).
    /// </summary>
    public static string GradeKeyTitle(string title)
    {
        if (string.IsNullOrEmpty(title)) return string.Empty;
        var sb = new StringBuilder(title.Length);
        foreach (char ch in title)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat is UnicodeCategory.UppercaseLetter
                or UnicodeCategory.LowercaseLetter
                or UnicodeCategory.TitlecaseLetter
                or UnicodeCategory.ModifierLetter
                or UnicodeCategory.OtherLetter
                or UnicodeCategory.DecimalDigitNumber)
            {
                sb.Append(ch);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Serializes a PlayerPrefs DataMap into encrypted XML matching Android's FastXmlSerializer byte-for-byte.
    /// </summary>
    public static byte[] ExportXml(IEnumerable<SaveEntry> items)
    {
        static string EscAttr(string s) => s
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);

        static string EscText(string s) => s
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

        var sb = new StringBuilder();
        sb.Append("<?xml version='1.0' encoding='utf-8' standalone='yes' ?>\n<map>\n");

        bool hasVersion = false;
        foreach (var item in items)
        {
            if (item.Name == UnityVersionKey) hasVersion = true;
            if (item.Tag == "string")
            {
                string encName = item.IsEncrypted ? PhiCrypto.AesEncryptString(item.Name) : PhiCrypto.UrlQuoteStrict(item.Name);
                string encVal = item.IsEncrypted ? PhiCrypto.AesEncryptString(item.Value) : item.Value;
                sb.Append($"    <string name=\"{EscAttr(encName)}\">{EscText(encVal)}</string>\n");
            }
            else if (item.Tag == "int")
            {
                string encName = PhiCrypto.UrlQuoteStrict(item.Name);
                sb.Append($"    <int name=\"{EscAttr(encName)}\" value=\"{EscAttr(item.Value)}\" />\n");
            }
            else
            {
                string encName = PhiCrypto.UrlQuoteStrict(item.Name);
                sb.Append($"    <{item.Tag} name=\"{EscAttr(encName)}\">{EscText(item.Value)}</{item.Tag}>\n");
            }
        }

        if (!hasVersion)
            sb.Append($"    <int name=\"{UnityVersionKey}\" value=\"1\" />\n");

        sb.Append("</map>\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static string ExportJson(IEnumerable<SaveEntry> items)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in items)
            dict[item.Name] = item.Value;
        return JsonSerializer.Serialize(dict, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    private static int ParsePositiveFlag(string? val)
    {
        if (string.IsNullOrWhiteSpace(val)) return 0;
        var s = val.Trim();
        if (int.TryParse(s, out int n)) return Math.Max(0, n);
        return s.Equals("true", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private static string FormatIntArray(int[] arr) =>
        "[" + string.Join(", ", arr) + "]";

    private static string JsonElementToString(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? string.Empty,
        _ => el.GetRawText(),
    };
}
