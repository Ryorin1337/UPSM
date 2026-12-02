using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using AssetsTools.NET.Texture;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using UPSM.Core.Data;
using UPSM.Core.Save;

namespace UPSM.Core.Apk;

public sealed record ApkImportProgress(
    int StepIndex,
    string StageName,
    string Detail,
    double Percent);

public sealed record ApkImportResult(
    int SongsCount,
    int SinglesCount,
    int CollectionsCount,
    int IllustrationsCount,
    int AvatarsCount,
    int DecodedCoversCount,
    int DecodedAvatarsCount);

/// <summary>
/// Pure C# Phigros APK extractor using AssetsTools.NET + AssetsTools.NET.Texture + SkiaSharp.
/// Extracts song metadata, unlock catalogs, and decoded cover/avatar images directly into SQLite BLOBs.
/// Zero Python dependency, zero bundled game assets, and no auto-scanning of user folders.
/// </summary>
public sealed partial class PhigrosApkImporter
{
    private readonly UpsmDbContext _db;

    [GeneratedRegex(@"^(?<base>.+)\.split(?<idx>\d+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SplitSuffixRegex();

    public PhigrosApkImporter(UpsmDbContext db)
    {
        _db = db;
    }

    public async Task<ApkImportResult> ImportAsync(
        string apkPath,
        IProgress<ApkImportProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apkPath) || !File.Exists(apkPath))
            throw new FileNotFoundException("找不到指定的 APK 文件。", apkPath);

        if (!apkPath.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"这不是 Phigros 的安装包：需要 .apk 文件，而不是 {Path.GetFileName(apkPath)}");

        return await Task.Run(() => ImportCore(apkPath, progress, ct), ct);
    }

    public async Task ClearCatalogAsync()
    {
        await Task.Run(() =>
        {
            using var conn = _db.OpenConnection();
            using (var tx = conn.BeginTransaction())
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    DELETE FROM catalog_media;
                    DELETE FROM catalog_songs;
                    DELETE FROM catalog_unlocks;
                    DELETE FROM catalog_avatars;
                    DELETE FROM app_meta WHERE key IN ('catalog_version', 'catalog_imported_at');
                    """;
                cmd.ExecuteNonQuery();
                tx.Commit();
            }
            using var vac = conn.CreateCommand();
            vac.CommandText = "VACUUM;";
            vac.ExecuteNonQuery();
        });
    }

    private ApkImportResult ImportCore(string apkPath, IProgress<ApkImportProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new ApkImportProgress(0, "校验安装包", "正在打开并校验 APK 压缩包…", 5));

        using var zip = ZipFile.OpenRead(apkPath);
        ct.ThrowIfCancellationRequested();

        // ------------------------------------------------------------------
        //  Stage 1: Extract GameInformation & GetCollectionControl metadata
        // ------------------------------------------------------------------
        progress?.Report(new ApkImportProgress(1, "解包曲库元数据", "正在读取 Unity 资产与曲目定数表…", 20));

        var typeTree = TypeTreeLoader.LoadEmbedded();
        var am = new AssetsManager();

        AssetTypeValueField? gameInfo = null;
        AssetTypeValueField? collectionsInfo = null;

        try
        {
            ExtractMetadataFromApk(zip, am, typeTree, out gameInfo, out collectionsInfo, ct);
        }
        finally
        {
            am.UnloadAllBundleFiles();
        }

        if (gameInfo is null)
            throw new InvalidDataException("无法从 APK 中解析 GameInformation 数据，请确认安装包为有效的 Phigros 官方 APK。");

        var parsedMeta = ParseGameMetadata(gameInfo, collectionsInfo);
        ct.ThrowIfCancellationRequested();

        // ------------------------------------------------------------------
        //  Stage 2: Extract & decode Illustrations + Avatars via Addressables
        // ------------------------------------------------------------------
        progress?.Report(new ApkImportProgress(2, "解码曲绘与头像", "正在解析 Addressables 资源索引并解码纹理…", 45));

        var mediaItems = ExtractMediaFromApk(zip, parsedMeta, progress, ct, out int decodedCovers, out int decodedAvatars);
        ct.ThrowIfCancellationRequested();

        // ------------------------------------------------------------------
        //  Stage 3: Persist all metadata + BLOBs into SQLite in 1 transaction
        // ------------------------------------------------------------------
        progress?.Report(new ApkImportProgress(3, "写入曲库", "正在将曲库与资源写入本地 SQLite 数据库…", 90));

        PersistCatalogToSqlite(parsedMeta, mediaItems);

        progress?.Report(new ApkImportProgress(4, "完成", $"已导入 {parsedMeta.Songs.Count} 首曲目", 100));

        return new ApkImportResult(
            parsedMeta.Songs.Count,
            parsedMeta.SingleKeys.Count,
            parsedMeta.Collections.Count,
            parsedMeta.AllIllustrationKeys.Count,
            parsedMeta.Avatars.Count,
            decodedCovers,
            decodedAvatars);
    }

    private static void ExtractMetadataFromApk(
        ZipArchive zip,
        AssetsManager am,
        TypeTreeLoader typeTree,
        out AssetTypeValueField? gameInfo,
        out AssetTypeValueField? collectionsInfo,
        CancellationToken ct)
    {
        gameInfo = null;
        collectionsInfo = null;

        var mbHeadTemplate = TypeTreeLoader.CreateMonoBehaviourHeadTemplate();
        var loadedFiles = new List<AssetsFileInstance>();
        var keptStreams = new List<Stream>();
        var seenScriptNames = new HashSet<string>(StringComparer.Ordinal);
        int totalMonoBehaviours = 0;

        try
        {
            var dataUnity3d = zip.Entries.FirstOrDefault(e =>
                e.FullName.Equals("assets/bin/Data/data.unity3d", StringComparison.OrdinalIgnoreCase));

            if (dataUnity3d is not null)
            {
                var bundleStream = CopyEntryToMemory(dataUnity3d);
                keptStreams.Add(bundleStream);
                var bundle = am.LoadBundleFile(bundleStream, dataUnity3d.FullName, unpackIfPacked: true);
                int fileCount = bundle.file.BlockAndDirInfo.DirectoryInfos.Count;
                for (int i = 0; i < fileCount; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    string entryName = bundle.file.BlockAndDirInfo.DirectoryInfos[i].Name;
                    if (entryName.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                        entryName.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
                        continue;

                    try
                    {
                        var af = am.LoadAssetsFileFromBundle(bundle, i, loadDeps: false);
                        if (af is not null) loadedFiles.Add(af);
                    }
                    catch
                    {
                        // Skip non-SerializedFile entries inside bundle
                    }
                }
            }
            else
            {
                // Collect loose .assets / level* / globalgamemanagers* (merging .split0, .split1, ...)
                var binEntries = zip.Entries
                    .Where(e => e.FullName.StartsWith("assets/bin/Data/", StringComparison.OrdinalIgnoreCase) &&
                                !string.IsNullOrEmpty(e.Name))
                    .ToList();

                if (binEntries.Count == 0)
                    throw new InvalidDataException("APK 中未找到 Unity 数据文件 (assets/bin/Data/data.unity3d 或 .assets)。");

                var splitGroups = new Dictionary<string, List<(int Index, ZipArchiveEntry Entry)>>(StringComparer.OrdinalIgnoreCase);
                var singleEntries = new List<ZipArchiveEntry>();

                foreach (var e in binEntries)
                {
                    var m = SplitSuffixRegex().Match(e.FullName);
                    if (m.Success)
                    {
                        string baseName = m.Groups["base"].Value;
                        int idx = int.Parse(m.Groups["idx"].Value);
                        if (!splitGroups.TryGetValue(baseName, out var list))
                            splitGroups[baseName] = list = new();
                        list.Add((idx, e));
                    }
                    else if (e.FullName.EndsWith(".assets", StringComparison.OrdinalIgnoreCase) ||
                             e.Name.StartsWith("level", StringComparison.OrdinalIgnoreCase) ||
                             e.Name.Equals("globalgamemanagers", StringComparison.OrdinalIgnoreCase))
                    {
                        singleEntries.Add(e);
                    }
                }

                // Load merged split files first
                foreach (var (baseName, parts) in splitGroups.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
                {
                    ct.ThrowIfCancellationRequested();
                    if (baseName.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                        baseName.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var ms = new MemoryStream();
                    foreach (var (_, part) in parts.OrderBy(p => p.Index))
                    {
                        using var s = part.Open();
                        s.CopyTo(ms);
                    }
                    ms.Position = 0;
                    keptStreams.Add(ms);
                    try
                    {
                        var af = am.LoadAssetsFile(ms, baseName, loadDeps: false);
                        if (af is not null) loadedFiles.Add(af);
                    }
                    catch
                    {
                        // Not a serialized assets file
                    }
                }

                // Load single unsplit asset files
                foreach (var e in singleEntries)
                {
                    ct.ThrowIfCancellationRequested();
                    var ms = CopyEntryToMemory(e);
                    keptStreams.Add(ms);
                    try
                    {
                        var af = am.LoadAssetsFile(ms, e.FullName, loadDeps: false);
                        if (af is not null) loadedFiles.Add(af);
                    }
                    catch
                    {
                        // Skip non-serialized entries
                    }
                }
            }

            if (loadedFiles.Count == 0)
                throw new InvalidDataException("APK 中未能加载任何有效的 Unity 序列化资产文件。");

            totalMonoBehaviours = ScanAssetsFilesForScripts(
                loadedFiles, typeTree, mbHeadTemplate,
                ref gameInfo, ref collectionsInfo, seenScriptNames, ct);
        }
        finally
        {
            am.UnloadAllAssetsFiles();
            am.UnloadAllBundleFiles();
            foreach (var s in keptStreams)
                s.Dispose();
        }

        if (gameInfo is null)
        {
            string filesSummary = string.Join(", ", loadedFiles.Select(f => Path.GetFileName(f.name)).Take(8));
            string scriptsSummary = string.Join(", ", seenScriptNames.Take(12));
            throw new InvalidDataException(
                $"无法提取 GameInformation 资产（已加载 {loadedFiles.Count} 个资产文件 [{filesSummary}]，发现 {totalMonoBehaviours} 个 MonoBehaviour，已识别脚本 [{scriptsSummary}]）。");
        }
    }

    private static int ScanAssetsFilesForScripts(
        IReadOnlyList<AssetsFileInstance> files,
        TypeTreeLoader typeTree,
        AssetTypeTemplateField mbHeadTemplate,
        ref AssetTypeValueField? gameInfo,
        ref AssetTypeValueField? collectionsInfo,
        HashSet<string> seenScriptNames,
        CancellationToken ct)
    {
        var filesByName = new Dictionary<string, AssetsFileInstance>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
            filesByName.TryAdd(Path.GetFileName(f.name), f);

        var scriptNameCache = new Dictionary<(AssetsFileInstance File, long PathId), string?>();
        int totalMb = 0;

        foreach (var af in files)
        {
            ct.ThrowIfCancellationRequested();
            var monoBehaviours = af.file.GetAssetsOfType(AssetClassID.MonoBehaviour);
            if (monoBehaviours.Count == 0) continue;
            totalMb += monoBehaviours.Count;

            foreach (var mbInfo in monoBehaviours)
            {
                long absOffset = mbInfo.GetAbsoluteByteOffset(af.file);
                AssetTypeValueField mbHead;
                try
                {
                    lock (af.LockReader)
                    {
                        af.file.Reader.Position = absOffset;
                        mbHead = mbHeadTemplate.MakeValue(af.file.Reader, null!);
                    }
                }
                catch
                {
                    continue;
                }

                var scriptPtr = mbHead["m_Script"];
                int fileId = scriptPtr["m_FileID"].AsInt;
                long pathId = scriptPtr["m_PathID"].AsLong;
                if (pathId == 0) continue;

                AssetsFileInstance? scriptFile = null;
                if (fileId == 0)
                {
                    scriptFile = af;
                }
                else if (fileId > 0 && fileId <= af.file.Metadata.Externals.Count)
                {
                    string extPath = Path.GetFileName(af.file.Metadata.Externals[fileId - 1].PathName);
                    filesByName.TryGetValue(extPath, out scriptFile);
                }

                // Fallback: locate the MonoScript across globalgamemanagers.assets or any loaded file
                AssetFileInfo? scriptInfo = scriptFile?.file.GetAssetInfo(pathId);
                if (scriptInfo is null || scriptInfo.TypeId != (int)AssetClassID.MonoScript)
                {
                    scriptFile = null;
                    scriptInfo = null;
                    foreach (var cand in files)
                    {
                        var info = cand.file.GetAssetInfo(pathId);
                        if (info is not null && info.TypeId == (int)AssetClassID.MonoScript)
                        {
                            scriptFile = cand;
                            scriptInfo = info;
                            break;
                        }
                    }
                }

                if (scriptFile is null || scriptInfo is null) continue;

                var cacheKey = (scriptFile, pathId);
                if (!scriptNameCache.TryGetValue(cacheKey, out string? scriptName))
                {
                    scriptName = ReadMonoScriptName(scriptFile, scriptInfo);
                    scriptNameCache[cacheKey] = scriptName;
                }
                if (string.IsNullOrEmpty(scriptName)) continue;
                seenScriptNames.Add(scriptName);

                if (scriptName == "GameInformation" && gameInfo is null && typeTree.TryGetTemplate("GameInformation", out var giTpl))
                {
                    lock (af.LockReader)
                    {
                        af.file.Reader.Position = absOffset;
                        gameInfo = giTpl.MakeValue(af.file.Reader, null!);
                    }
                }
                else if (scriptName == "GetCollectionControl" && collectionsInfo is null && typeTree.TryGetTemplate("GetCollectionControl", out var ccTpl))
                {
                    lock (af.LockReader)
                    {
                        af.file.Reader.Position = absOffset;
                        collectionsInfo = ccTpl.MakeValue(af.file.Reader, null!);
                    }
                }

                if (gameInfo is not null && collectionsInfo is not null)
                    return totalMb;
            }
        }

        return totalMb;
    }

    private static string? ReadMonoScriptName(AssetsFileInstance fileInst, AssetFileInfo scriptInfo)
    {
        try
        {
            long offset = scriptInfo.GetAbsoluteByteOffset(fileInst.file);
            lock (fileInst.LockReader)
            {
                var reader = fileInst.file.Reader;
                reader.Position = offset;
                // MonoScript always begins with string m_Name (Int32 len + UTF-8 bytes + 4-byte align),
                // then Int32 m_ExecutionOrder, 16-byte m_PropertiesHash, string m_ClassName.
                int nameLen = reader.ReadInt32();
                string? mName = null;
                if (nameLen > 0 && nameLen <= 512)
                {
                    byte[] nameBytes = reader.ReadBytes(nameLen);
                    mName = Encoding.UTF8.GetString(nameBytes);
                    reader.Align();
                }
                else if (nameLen == 0)
                {
                    reader.Align();
                }

                if (!string.IsNullOrEmpty(mName) && mName is "GameInformation" or "GetCollectionControl" or "TipsProvider")
                    return mName;

                // Read m_ClassName as secondary identifier
                reader.ReadInt32(); // m_ExecutionOrder
                reader.Position += 16; // m_PropertiesHash (Hash128)
                int clsLen = reader.ReadInt32();
                if (clsLen > 0 && clsLen <= 512)
                {
                    string clsName = Encoding.UTF8.GetString(reader.ReadBytes(clsLen));
                    if (!string.IsNullOrEmpty(clsName)) return clsName;
                }
                return mName;
            }
        }
        catch
        {
            return null;
        }
    }

    private static ParsedApkMetadata ParseGameMetadata(AssetTypeValueField gameInfo, AssetTypeValueField? collectionsInfo)
    {
        string[] diffNames = { "EZ", "HD", "IN", "AT" };
        var songs = new Dictionary<string, CatalogSongRecord>(StringComparer.Ordinal);
        var songAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var songContainer = gameInfo["song"];
        if (!songContainer.IsDummy)
        {
            foreach (var groupField in songContainer.Children)
            {
                if (groupField.FieldName == "otherSongs") continue;
                foreach (var s in GetArrayChildren(groupField))
                {
                    string rawId = GetStr(s, "songsId");
                    if (string.IsNullOrEmpty(rawId)) continue;
                    string sid = rawId.EndsWith(".0", StringComparison.Ordinal) ? rawId[..^2] : rawId;
                    string songsKey = GetStr(s, "songsKey");
                    string title = GetStr(s, "songsName");
                    string artist = GetStr(s, "composer");
                    string illustrator = GetStr(s, "illustrator");

                    var diffList = GetArrayChildren(s["difficulty"]).Select(c => (double)c.AsFloat).ToList();
                    var charterList = GetArrayChildren(s["charter"]).Select(c => c.AsString ?? string.Empty).ToList();

                    if (diffList.Count == 5) diffList.RemoveAt(4);
                    if (diffList.Count > 0 && Math.Abs(diffList[^1]) < 0.0001)
                    {
                        diffList.RemoveAt(diffList.Count - 1);
                        if (charterList.Count > 0) charterList.RemoveAt(charterList.Count - 1);
                    }

                    var dMap = new Dictionary<string, double>(StringComparer.Ordinal);
                    for (int i = 0; i < Math.Min(diffList.Count, diffNames.Length); i++)
                        dMap[diffNames[i]] = Math.Round(diffList[i], 1);

                    var cMap = new Dictionary<string, string>(StringComparer.Ordinal);
                    for (int i = 0; i < Math.Min(charterList.Count, diffNames.Length); i++)
                        cMap[diffNames[i]] = charterList[i];

                    var avail = dMap.Count > 0 ? dMap.Keys.ToList() : new List<string> { "EZ", "HD", "IN" };

                    songs[sid] = new CatalogSongRecord(sid, rawId, title, artist, illustrator, dMap, cMap, avail);
                    songAliases[sid] = sid;
                    songAliases[rawId] = sid;
                    if (!string.IsNullOrEmpty(songsKey)) songAliases[songsKey] = sid;
                }
            }
        }

        // KeyStore (single_keys, illustration_keys)
        var singleKeys = new HashSet<string>(StringComparer.Ordinal);
        var illustKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kitem in GetArrayChildren(gameInfo["keyStore"]))
        {
            int kind = GetInt(kitem, "kindOfKey", -1);
            string kname = GetStr(kitem, "keyName");
            if (string.IsNullOrEmpty(kname)) continue;
            if (kind == 0) singleKeys.Add(kname);
            else if (kind == 2 && kname != "Introduction") illustKeys.Add(kname);
        }

        var allIllustrationKeys = new HashSet<string>(illustKeys, StringComparer.Ordinal);
        foreach (var sk in singleKeys) allIllustrationKeys.Add(sk);
        allIllustrationKeys.Add("Introduction");

        // Collections & Avatars
        var colDict = new Dictionary<string, (string Key, string Title, int MaxSub)>(StringComparer.Ordinal);
        var avatars = new HashSet<string>(StringComparer.Ordinal);
        var avatarAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var avatarNormalizedAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (collectionsInfo is not null)
        {
            foreach (var item in GetArrayChildren(collectionsInfo["collectionItems"]))
            {
                string key = GetStr(item, "key");
                if (string.IsNullOrEmpty(key)) continue;
                int sub = Math.Max(1, GetInt(item, "subIndex", 1));
                string cnTitle = GetStr(item["multiLanguageTitle"], "chinese");
                string display = string.IsNullOrEmpty(cnTitle) ? key : cnTitle;
                if (colDict.TryGetValue(key, out var prev))
                    colDict[key] = (key, prev.Title, Math.Max(prev.MaxSub, sub));
                else
                    colDict[key] = (key, display, sub);
            }

            foreach (var av in GetArrayChildren(collectionsInfo["avatars"]))
            {
                string name = GetStr(av, "name");
                if (string.IsNullOrEmpty(name)) continue;
                avatars.Add(name);

                void RegisterAvatarAlias(string alias)
                {
                    if (string.IsNullOrWhiteSpace(alias)) return;
                    avatarAliases.TryAdd(alias, name);
                    string strippedExt = StripKnownImageExtension(alias);
                    avatarAliases.TryAdd(strippedExt, name);
                    string strippedPrefix = StripAvatarPrefix(strippedExt);
                    avatarAliases.TryAdd(strippedPrefix, name);

                    foreach (var cand in new[] { alias, strippedExt, strippedPrefix })
                    {
                        string norm = NormalizeLooseKey(cand);
                        if (!string.IsNullOrEmpty(norm))
                            avatarNormalizedAliases.TryAdd(norm, name);
                    }
                }

                RegisterAvatarAlias(name);
                RegisterAvatarAlias($"avatar.{name}");

                string addrKey = GetStr(av, "addressableKey");
                if (!string.IsNullOrEmpty(addrKey))
                {
                    RegisterAvatarAlias(addrKey);
                    RegisterAvatarAlias(LastPathSegment(addrKey));
                }
            }
        }

        return new ParsedApkMetadata(
            songs,
            songAliases,
            singleKeys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            allIllustrationKeys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            colDict.Values.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToList(),
            avatars.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            avatarAliases,
            avatarNormalizedAliases);
    }

    private static string GetStr(AssetTypeValueField parent, string childName)
    {
        if (parent.IsDummy) return string.Empty;
        var f = parent[childName];
        return (!f.IsDummy && f.Value is not null) ? (f.AsString ?? string.Empty) : string.Empty;
    }

    private static int GetInt(AssetTypeValueField parent, string childName, int fallback = 0)
    {
        if (parent.IsDummy) return fallback;
        var f = parent[childName];
        return (!f.IsDummy && f.Value is not null) ? f.AsInt : fallback;
    }

    private static IReadOnlyList<AssetTypeValueField> GetArrayChildren(AssetTypeValueField container)
    {
        if (container.IsDummy) return Array.Empty<AssetTypeValueField>();
        var arr = container["Array"];
        if (arr.IsDummy) return Array.Empty<AssetTypeValueField>();
        return arr.Children;
    }

    private static List<PendingMediaBlob> ExtractMediaFromApk(
        ZipArchive zip,
        ParsedApkMetadata meta,
        IProgress<ApkImportProgress>? progress,
        CancellationToken ct,
        out int decodedCovers,
        out int decodedAvatars)
    {
        decodedCovers = 0;
        decodedAvatars = 0;

        // 1. Locate target .bundle files via Addressables catalog.json
        var targetBundles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bestCoverBundleBySong = new Dictionary<string, (int Priority, string BundleName)>(StringComparer.Ordinal);
        var avatarBundleSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bundleCatalogMap = new Dictionary<string, List<AddressablesCatalogParser.CatalogEntryMapping>>(StringComparer.OrdinalIgnoreCase);

        var catalogEntry = zip.Entries.FirstOrDefault(e =>
            e.FullName.Equals("assets/aa/catalog.json", StringComparison.OrdinalIgnoreCase));
        if (catalogEntry is not null)
        {
            try
            {
                using var sr = new StreamReader(catalogEntry.Open());
                string catalogJson = sr.ReadToEnd();
                var mappings = AddressablesCatalogParser.Parse(catalogJson);
                foreach (var m in mappings)
                {
                    if (!bundleCatalogMap.TryGetValue(m.BundleFileName, out var list))
                        bundleCatalogMap[m.BundleFileName] = list = new();
                    list.Add(m);

                    if (IsAvatarAsset(m.AssetKey, m.InternalId, null, meta, out _) ||
                        m.AssetKey.Contains("avatar", StringComparison.OrdinalIgnoreCase))
                    {
                        targetBundles.Add(m.BundleFileName);
                        avatarBundleSet.Add(m.BundleFileName);
                    }

                    int coverPriority = GetCoverAssetPriority(m.AssetKey);
                    if (coverPriority > 0 &&
                        TryMatchSongId(m.AssetKey, m.InternalId, null, meta, out string? matchedSid) &&
                        matchedSid is not null)
                    {
                        if (!bestCoverBundleBySong.TryGetValue(matchedSid, out var existing) ||
                            coverPriority > existing.Priority)
                        {
                            bestCoverBundleBySong[matchedSid] = (coverPriority, m.BundleFileName);
                        }
                    }
                }

                foreach (var entry in bestCoverBundleBySong.Values)
                    targetBundles.Add(entry.BundleName);
            }
            catch
            {
                // Fall back to heuristic bundle name filter
            }
        }

        var aaEntries = zip.Entries
            .Where(e => e.FullName.StartsWith("assets/aa/Android/", StringComparison.OrdinalIgnoreCase) &&
                        e.FullName.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))
            .ToList();

        List<ZipArchiveEntry> bundlesToScan;
        if (targetBundles.Count > 0 && bestCoverBundleBySong.Count >= 50 && avatarBundleSet.Count >= 1)
        {
            bundlesToScan = aaEntries
                .Where(e => targetBundles.Contains(Path.GetFileName(e.FullName)))
                .ToList();
        }
        else
        {
            bundlesToScan = aaEntries
                .Where(e =>
                    !e.FullName.Contains("music", StringComparison.OrdinalIgnoreCase) &&
                    !e.FullName.Contains("chart", StringComparison.OrdinalIgnoreCase) &&
                    !e.FullName.Contains("audio", StringComparison.OrdinalIgnoreCase) &&
                    !e.FullName.Contains("bgm", StringComparison.OrdinalIgnoreCase) &&
                    !e.FullName.Contains("sound", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (bundlesToScan.Count == 0) return new List<PendingMediaBlob>();

        var am = new AssetsManager();
        var bestCovers = new Dictionary<string, (bool IsHighRes, PendingMediaBlob Thumb, PendingMediaBlob Full)>(StringComparer.Ordinal);
        var bestAvatars = new Dictionary<string, PendingMediaBlob>(StringComparer.Ordinal);

        int coverCount = 0;
        int avatarCount = 0;

        void RecordCover(string songId, bool isHighRes, SKBitmap bmp)
        {
            if (bestCovers.TryGetValue(songId, out var prev) && (prev.IsHighRes || !isHighRes))
                return;

            byte[] thumb = EncodeCenterCropJpeg(bmp, 112, 112, 88);
            byte[] full = EncodeCenterCropJpeg(bmp, 640, 338, 88);
            bool countedAlready = bestCovers.ContainsKey(songId);
            bestCovers[songId] = (
                isHighRes,
                new PendingMediaBlob(songId, "cover_thumb", "image/jpeg", 112, 112, thumb),
                new PendingMediaBlob(songId, "cover_full", "image/jpeg", 640, 338, full));
            if (!countedAlready) coverCount++;
        }

        void RecordAvatar(string avatarKey, SKBitmap bmp)
        {
            if (bestAvatars.ContainsKey(avatarKey)) return;
            byte[] png = EncodeSquarePng(bmp, 112);
            bestAvatars[avatarKey] = new PendingMediaBlob(avatarKey, "avatar", "image/png", 112, 112, png);
            avatarCount++;
        }

        for (int idx = 0; idx < bundlesToScan.Count; idx++)
        {
            ct.ThrowIfCancellationRequested();
            var bundleZipEntry = bundlesToScan[idx];
            string bundleFileName = Path.GetFileName(bundleZipEntry.FullName);

            // Compute bundle-level catalog hints
            bundleCatalogMap.TryGetValue(bundleFileName, out var catalogEntries);
            bool isAvatarBundle = avatarBundleSet.Contains(bundleFileName);
            string? bundleSongHint = ComputeBundleSongHint(catalogEntries, meta);
            string? bundleAvatarHint = ComputeBundleAvatarHint(catalogEntries, meta);

            double pct = 45.0 + 40.0 * (idx + 1) / bundlesToScan.Count;
            progress?.Report(new ApkImportProgress(
                2,
                "解码曲绘与头像",
                $"正在处理资源包 {idx + 1}/{bundlesToScan.Count}（已提取曲绘 {coverCount}、头像 {avatarCount}）…",
                pct));

            try
            {
                using var ms = CopyEntryToMemory(bundleZipEntry);
                var bundleInst = am.LoadBundleFile(ms, bundleZipEntry.FullName, unpackIfPacked: true);
                try
                {
                    int fileCount = bundleInst.file.BlockAndDirInfo.DirectoryInfos.Count;
                    for (int fi = 0; fi < fileCount; fi++)
                    {
                        AssetsFileInstance? af = null;
                        try
                        {
                            af = am.LoadAssetsFileFromBundle(bundleInst, fi, loadDeps: false);
                        }
                        catch
                        {
                            continue;
                        }
                        if (af is null || !af.file.Metadata.TypeTreeEnabled) continue;

                        var pathByPathId = new Dictionary<long, string>();
                        foreach (var abInfo in af.file.GetAssetsOfType(AssetClassID.AssetBundle))
                        {
                            try
                            {
                                var abField = am.GetBaseField(af, abInfo);
                                foreach (var pair in GetArrayChildren(abField["m_Container"]))
                                {
                                    string assetPath = GetStr(pair, "first");
                                    long pId = pair["second"]["asset"]["m_PathID"].AsLong;
                                    if (!string.IsNullOrEmpty(assetPath) && pId != 0)
                                        pathByPathId[pId] = assetPath;
                                }
                            }
                            catch { }
                        }

                        // Pre-scan Sprites so Texture2Ds inherit Sprite container paths & names
                        var parsedSprites = new List<(AssetTypeValueField Field, string Name, string ContainerPath, long TexPathId)>();
                        var texPathIdToSpriteMeta = new Dictionary<long, (string SpriteName, string ContainerPath)>();
                        foreach (var spInfo in af.file.GetAssetsOfType(AssetClassID.Sprite))
                        {
                            try
                            {
                                var spField = am.GetBaseField(af, spInfo);
                                string spName = GetStr(spField, "m_Name");
                                string cPath = pathByPathId.GetValueOrDefault(spInfo.PathId, string.Empty);
                                long texPathId = spField["m_RD"]["texture"]["m_PathID"].AsLong;
                                parsedSprites.Add((spField, spName, cPath, texPathId));
                                if (texPathId != 0 && !texPathIdToSpriteMeta.ContainsKey(texPathId))
                                    texPathIdToSpriteMeta[texPathId] = (spName, cPath);
                            }
                            catch { }
                        }

                        // Decode Texture2D assets
                        var texInfos = af.file.GetAssetsOfType(AssetClassID.Texture2D);
                        bool singleTexInFile = texInfos.Count == 1;
                        foreach (var texInfo in texInfos)
                        {
                            try
                            {
                                var texField = am.GetBaseField(af, texInfo);
                                string texName = GetStr(texField, "m_Name");
                                string containerPath = pathByPathId.GetValueOrDefault(texInfo.PathId, string.Empty);
                                if (string.IsNullOrEmpty(containerPath) &&
                                    texPathIdToSpriteMeta.TryGetValue(texInfo.PathId, out var spMeta))
                                {
                                    containerPath = spMeta.ContainerPath;
                                    if (IsGenericTextureName(texName) && !string.IsNullOrEmpty(spMeta.SpriteName))
                                        texName = spMeta.SpriteName;
                                }

                                if (IsBlurAsset(texName, containerPath)) continue;

                                string? songId = null;
                                string? avatarKey = null;
                                bool isAvatar = IsAvatarAsset(
                                    texName,
                                    containerPath,
                                    isAvatarBundle ? bundleAvatarHint : null,
                                    meta,
                                    out avatarKey,
                                    allowLoose: isAvatarBundle);

                                if (!isAvatar && singleTexInFile && !string.IsNullOrEmpty(bundleAvatarHint))
                                {
                                    isAvatar = true;
                                    avatarKey = bundleAvatarHint;
                                }

                                bool isSongCover = !isAvatar && TryMatchSongId(
                                    texName,
                                    containerPath,
                                    (IsGenericTextureName(texName) || singleTexInFile) ? bundleSongHint : null,
                                    meta,
                                    out songId);

                                if (!isAvatar && !isSongCover) continue;
                                if (isAvatar && bestAvatars.ContainsKey(avatarKey!)) continue;

                                bool isLowRes = texName.Contains("LowRes", StringComparison.OrdinalIgnoreCase) ||
                                              containerPath.Contains("LowRes", StringComparison.OrdinalIgnoreCase);
                                if (isSongCover && bestCovers.TryGetValue(songId!, out var prevCov) &&
                                    (prevCov.IsHighRes || isLowRes))
                                {
                                    continue;
                                }

                                using var decoded = DecodeTextureToBitmap(af, bundleInst, texField);
                                if (decoded is null) continue;

                                if (isAvatar && avatarKey is not null)
                                    RecordAvatar(avatarKey, decoded);
                                else if (isSongCover && songId is not null)
                                    RecordCover(songId, !isLowRes, decoded);
                            }
                            catch { }
                        }

                        // Decode Sprite assets (important for sprite sheets / atlases such as avatars)
                        foreach (var (spField, spName, containerPath, texPathId) in parsedSprites)
                        {
                            try
                            {
                                if (IsBlurAsset(spName, containerPath)) continue;

                                string? songId = null;
                                bool isAvatar = IsAvatarAsset(
                                    spName,
                                    containerPath,
                                    (isAvatarBundle && parsedSprites.Count == 1) ? bundleAvatarHint : null,
                                    meta,
                                    out string? avatarKey,
                                    allowLoose: isAvatarBundle);
                                bool isSongCover = !isAvatar && TryMatchSongId(
                                    spName,
                                    containerPath,
                                    (IsGenericTextureName(spName) || parsedSprites.Count == 1) ? bundleSongHint : null,
                                    meta,
                                    out songId);

                                if (!isAvatar && !isSongCover) continue;
                                if (isAvatar && bestAvatars.ContainsKey(avatarKey!)) continue;

                                bool isLowRes = spName.Contains("LowRes", StringComparison.OrdinalIgnoreCase) ||
                                              containerPath.Contains("LowRes", StringComparison.OrdinalIgnoreCase);
                                if (isSongCover && bestCovers.TryGetValue(songId!, out var prevCov) &&
                                    (prevCov.IsHighRes || isLowRes))
                                {
                                    continue;
                                }

                                if (texPathId == 0) continue;
                                var texInfo = af.file.GetAssetInfo(texPathId);
                                if (texInfo is null) continue;

                                var texField = am.GetBaseField(af, texInfo);
                                using var fullTex = DecodeTextureToBitmap(af, bundleInst, texField);
                                if (fullTex is null) continue;

                                var rd = spField["m_RD"];
                                var rectField = rd["textureRect"];
                                if (rectField.IsDummy || rectField["width"].AsFloat <= 1f || rectField["height"].AsFloat <= 1f)
                                    rectField = spField["m_Rect"];

                                float rx = !rectField.IsDummy ? rectField["x"].AsFloat : 0f;
                                float ry = !rectField.IsDummy ? rectField["y"].AsFloat : 0f;
                                float rw = !rectField.IsDummy ? rectField["width"].AsFloat : 0f;
                                float rh = !rectField.IsDummy ? rectField["height"].AsFloat : 0f;

                                SKBitmap? cropped = (rw > 1f && rh > 1f && (rw < fullTex.Width - 1 || rh < fullTex.Height - 1))
                                    ? CropSpriteBitmap(fullTex, rx, ry, rw, rh)
                                    : null;
                                using var ownedCrop = cropped;
                                var finalBmp = cropped ?? fullTex;

                                if (isAvatar && avatarKey is not null)
                                    RecordAvatar(avatarKey, finalBmp);
                                else if (isSongCover && songId is not null)
                                    RecordCover(songId, !isLowRes, finalBmp);
                            }
                            catch { }
                        }
                    }
                }
                finally
                {
                    am.UnloadBundleFile(bundleInst);
                }
            }
            catch { }
        }

        decodedCovers = coverCount;
        decodedAvatars = avatarCount;
        var blobs = new List<PendingMediaBlob>(bestAvatars.Count + bestCovers.Count * 2);
        blobs.AddRange(bestAvatars.Values);
        foreach (var entry in bestCovers.Values)
        {
            blobs.Add(entry.Thumb);
            blobs.Add(entry.Full);
        }
        return blobs;
    }

    private static string? ComputeBundleSongHint(
        List<AddressablesCatalogParser.CatalogEntryMapping>? entries,
        ParsedApkMetadata meta)
    {
        if (entries is null || entries.Count == 0) return null;
        string? matched = null;
        foreach (var e in entries)
        {
            if (IsBlurAsset(e.AssetKey, e.InternalId)) continue;
            if (TryMatchSongId(e.AssetKey, e.InternalId, null, meta, out string? sid) && sid is not null)
            {
                if (matched is null) matched = sid;
                else if (!string.Equals(matched, sid, StringComparison.Ordinal)) return null;
            }
        }
        return matched;
    }

    private static string? ComputeBundleAvatarHint(
        List<AddressablesCatalogParser.CatalogEntryMapping>? entries,
        ParsedApkMetadata meta)
    {
        if (entries is null || entries.Count == 0) return null;
        string? matched = null;
        foreach (var e in entries)
        {
            if (IsAvatarAsset(e.AssetKey, e.InternalId, null, meta, out string? av, allowLoose: true) && av is not null)
            {
                if (matched is null) matched = av;
                else if (!string.Equals(matched, av, StringComparison.Ordinal)) return null;
            }
        }
        return matched;
    }

    private static bool IsBlurAsset(string name, string containerPath) =>
        name.Contains("IllustrationBlur", StringComparison.OrdinalIgnoreCase) ||
        containerPath.Contains("IllustrationBlur", StringComparison.OrdinalIgnoreCase) ||
        name.Contains(".c9Locked", StringComparison.OrdinalIgnoreCase) ||
        containerPath.Contains(".c9Locked", StringComparison.OrdinalIgnoreCase);

    private static bool IsGenericTextureName(string name) =>
        string.IsNullOrWhiteSpace(name) ||
        name.StartsWith("Illustration", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("sactx-", StringComparison.OrdinalIgnoreCase);

    private static int GetCoverAssetPriority(string assetKey)
    {
        if (string.IsNullOrEmpty(assetKey) || IsBlurAsset(assetKey, string.Empty))
            return 0;

        string file = LastPathSegment(assetKey);
        if (file.Equals("Illustration.jpg", StringComparison.OrdinalIgnoreCase) ||
            file.Equals("Illustration.png", StringComparison.OrdinalIgnoreCase))
            return 40;
        if (file.StartsWith("Illustration_IN.", StringComparison.OrdinalIgnoreCase))
            return 34;
        if (file.StartsWith("Illustration_AT.", StringComparison.OrdinalIgnoreCase))
            return 33;
        if (file.StartsWith("Illustration_HD.", StringComparison.OrdinalIgnoreCase))
            return 32;
        if (file.StartsWith("Illustration_EZ.", StringComparison.OrdinalIgnoreCase))
            return 31;
        if (file.Contains("LowRes", StringComparison.OrdinalIgnoreCase) ||
            assetKey.Contains("LowRes", StringComparison.OrdinalIgnoreCase))
            return 10;
        if (file.StartsWith("Illustration", StringComparison.OrdinalIgnoreCase))
            return 20;
        return 0;
    }

    private static bool IsAvatarAsset(
        string name,
        string containerPath,
        string? bundleHint,
        ParsedApkMetadata meta,
        out string? matchedAvatar,
        bool allowLoose = false)
    {
        bool TryAlias(string candidate, out string? hit)
        {
            hit = null;
            if (string.IsNullOrWhiteSpace(candidate)) return false;

            string[] variants =
            {
                candidate,
                StripKnownImageExtension(candidate),
                StripAvatarPrefix(candidate),
                StripAvatarPrefix(StripKnownImageExtension(candidate)),
            };

            foreach (string v in variants)
            {
                if (string.IsNullOrWhiteSpace(v)) continue;
                if (meta.AvatarAliases.TryGetValue(v, out hit)) return true;
            }

            if (allowLoose ||
                containerPath.Contains("avatar", StringComparison.OrdinalIgnoreCase) ||
                candidate.Contains("avatar", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string v in variants)
                {
                    string norm = NormalizeLooseKey(v);
                    if (!string.IsNullOrEmpty(norm) && meta.AvatarNormalizedAliases.TryGetValue(norm, out hit))
                        return true;
                }
            }
            return false;
        }

        if (TryAlias(name, out matchedAvatar)) return true;

        if (!string.IsNullOrEmpty(containerPath))
        {
            if (TryAlias(containerPath, out matchedAvatar)) return true;
            foreach (string seg in containerPath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (TryAlias(seg, out matchedAvatar)) return true;
            }
        }

        if (!string.IsNullOrEmpty(bundleHint))
        {
            matchedAvatar = bundleHint;
            return true;
        }

        matchedAvatar = null;
        return false;
    }

    public static string? ResolveSongIdFromAssetPath(string assetPath, IReadOnlyDictionary<string, string> songAliases)
    {
        if (string.IsNullOrWhiteSpace(assetPath) || IsBlurAsset(assetPath, string.Empty))
            return null;

        foreach (string seg in assetPath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string v in new[] { seg, StripKnownImageExtension(seg), StripIllustrationPrefix(seg), StripIllustrationPrefix(StripKnownImageExtension(seg)) })
            {
                if (!string.IsNullOrEmpty(v) && songAliases.TryGetValue(v, out string? hit))
                    return hit;
            }
        }
        return null;
    }

    private static bool TryMatchSongId(
        string name,
        string containerPath,
        string? bundleHint,
        ParsedApkMetadata meta,
        out string? songId)
    {
        bool TryKey(string candidate, out string? hit)
        {
            hit = null;
            if (string.IsNullOrWhiteSpace(candidate)) return false;
            string[] variants =
            {
                candidate,
                StripKnownImageExtension(candidate),
                StripIllustrationPrefix(candidate),
                StripIllustrationPrefix(StripKnownImageExtension(candidate)),
            };
            foreach (string v in variants)
            {
                if (string.IsNullOrWhiteSpace(v)) continue;
                if (meta.SongAliases.TryGetValue(v, out hit)) return true;
            }
            return false;
        }

        if (TryKey(name, out songId)) return true;
        foreach (string seg in name.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (TryKey(seg, out songId)) return true;
        }

        if (!string.IsNullOrEmpty(containerPath))
        {
            if (TryKey(containerPath, out songId)) return true;
            foreach (string seg in containerPath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (TryKey(seg, out songId)) return true;
            }
        }

        if (!string.IsNullOrEmpty(bundleHint))
        {
            songId = bundleHint;
            return true;
        }

        songId = null;
        return false;
    }

    private static string LastPathSegment(string path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        int idx = path.LastIndexOfAny(new[] { '/', '\\' });
        return idx >= 0 ? path[(idx + 1)..] : path;
    }

    private static string StripKnownImageExtension(string s)
    {
        string[] exts = { ".png", ".jpg", ".jpeg", ".webp", ".tga", ".bmp", ".asset", ".sprite", ".prefab" };
        foreach (string ext in exts)
        {
            if (s.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return s[..^ext.Length];
        }
        return s;
    }

    private static string StripAvatarPrefix(string s) =>
        s.StartsWith("avatar.", StringComparison.OrdinalIgnoreCase) ? s["avatar.".Length..] : s;

    private static string StripIllustrationPrefix(string s)
    {
        if (s.StartsWith("IllustrationLowRes.", StringComparison.OrdinalIgnoreCase))
            return s["IllustrationLowRes.".Length..];
        if (s.StartsWith("Illustration.", StringComparison.OrdinalIgnoreCase))
            return s["Illustration.".Length..];
        return s;
    }

    private static string NormalizeLooseKey(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s)
        {
            if (!char.IsWhiteSpace(ch) && ch != '_' && ch != '-')
                sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    private static SKBitmap? DecodeTextureToBitmap(AssetsFileInstance af, BundleFileInstance bundleInst, AssetTypeValueField texField)
    {
        var texFile = TextureFile.ReadTextureFile(texField);
        if (texFile.m_Width <= 0 || texFile.m_Height <= 0) return null;

        byte[]? raw = null;
        try
        {
            raw = texFile.FillPictureData(af);
        }
        catch
        {
            raw = null;
        }

        if (raw is null || raw.Length == 0)
        {
            try
            {
                texFile.SetPictureDataFromBundle(bundleInst);
                raw = texFile.pictureData;
            }
            catch
            {
                raw = null;
            }
        }

        if ((raw is null || raw.Length == 0) && texFile.m_StreamData is { size: > 0 } sd)
        {
            raw = TryReadBundleStreamData(bundleInst, sd.path, sd.offset, sd.size);
        }

        if (raw is null || raw.Length == 0) return null;

        byte[] bgra = texFile.DecodeTextureRaw(raw, useBgra: true);
        if (bgra is null || bgra.Length < texFile.m_Width * texFile.m_Height * 4) return null;

        var info = new SKImageInfo(texFile.m_Width, texFile.m_Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var rawBmp = new SKBitmap(info);
        System.Runtime.InteropServices.Marshal.Copy(bgra, 0, rawBmp.GetPixels(), Math.Min(bgra.Length, info.BytesSize));

        var flipped = new SKBitmap(info);
        using var canvas = new SKCanvas(flipped);
        canvas.Scale(1, -1, 0, texFile.m_Height / 2f);
        canvas.DrawBitmap(rawBmp, 0, 0);
        return flipped;
    }

    private static byte[]? TryReadBundleStreamData(BundleFileInstance bundleInst, string streamPath, ulong offset, uint size)
    {
        try
        {
            if (size == 0 || size > 64 * 1024 * 1024) return null;
            string targetFileName = LastPathSegment(streamPath);
            var dirs = bundleInst.file.BlockAndDirInfo.DirectoryInfos;
            var match = dirs.FirstOrDefault(d =>
                d.Name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrEmpty(targetFileName) ||
                 LastPathSegment(d.Name).Equals(targetFileName, StringComparison.OrdinalIgnoreCase)));
            if (match is null) return null;

            var reader = bundleInst.file.DataReader;
            if (reader is null) return null;
            lock (reader)
            {
                reader.Position = match.Offset + (long)offset;
                return reader.ReadBytes((int)size);
            }
        }
        catch
        {
            return null;
        }
    }

    private static SKBitmap? CropSpriteBitmap(SKBitmap fullTex, float rx, float ry, float rw, float rh)
    {
        if (rw <= 1f || rh <= 1f) return null;
        int x = Math.Clamp((int)MathF.Floor(rx), 0, fullTex.Width - 1);
        int w = Math.Clamp((int)MathF.Ceiling(rw), 1, fullTex.Width - x);
        int top = Math.Clamp((int)MathF.Floor(fullTex.Height - ry - rh), 0, fullTex.Height - 1);
        int h = Math.Clamp((int)MathF.Ceiling(rh), 1, fullTex.Height - top);

        var subset = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var canvas = new SKCanvas(subset);
        canvas.DrawBitmap(fullTex, new SKRect(x, top, x + w, top + h), new SKRect(0, 0, w, h));
        return subset;
    }

    private static byte[] EncodeCenterCropJpeg(SKBitmap src, int targetW, int targetH, int quality)
    {
        float srcAspect = (float)src.Width / src.Height;
        float dstAspect = (float)targetW / targetH;
        SKRect srcRect;
        if (srcAspect > dstAspect)
        {
            float cropW = src.Height * dstAspect;
            float left = (src.Width - cropW) / 2f;
            srcRect = new SKRect(left, 0, left + cropW, src.Height);
        }
        else
        {
            float cropH = src.Width / dstAspect;
            float top = (src.Height - cropH) / 2f;
            srcRect = new SKRect(0, top, src.Width, top + cropH);
        }

        using var dst = new SKBitmap(targetW, targetH, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(dst);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        canvas.DrawBitmap(src, srcRect, new SKRect(0, 0, targetW, targetH), paint);
        using var img = SKImage.FromBitmap(dst);
        using var encoded = img.Encode(SKEncodedImageFormat.Jpeg, quality);
        return encoded.ToArray();
    }

    private static byte[] EncodeSquarePng(SKBitmap src, int size)
    {
        using var dst = new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var canvas = new SKCanvas(dst);
        canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        canvas.DrawBitmap(src, new SKRect(0, 0, src.Width, src.Height), new SKRect(0, 0, size, size), paint);
        using var img = SKImage.FromBitmap(dst);
        using var encoded = img.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private void PersistCatalogToSqlite(ParsedApkMetadata meta, List<PendingMediaBlob> mediaBlobs)
    {
        var coverSongs = new HashSet<string>(
            mediaBlobs.Where(b => b.Kind == "cover_thumb").Select(b => b.MediaKey),
            StringComparer.Ordinal);
        var avatarImages = new HashSet<string>(
            mediaBlobs.Where(b => b.Kind == "avatar").Select(b => b.MediaKey),
            StringComparer.Ordinal);

        string now = DateTime.UtcNow.ToString("O");

        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        using (var clear = conn.CreateCommand())
        {
            clear.Transaction = tx;
            clear.CommandText = """
                DELETE FROM catalog_media;
                DELETE FROM catalog_songs;
                DELETE FROM catalog_unlocks;
                DELETE FROM catalog_avatars;
                """;
            clear.ExecuteNonQuery();
        }

        using (var songCmd = conn.CreateCommand())
        {
            songCmd.Transaction = tx;
            songCmd.CommandText = """
                INSERT INTO catalog_songs(
                    song_id, raw_songs_id, title, artist, illustrator,
                    ez_const, hd_const, in_const, at_const, charters_json, available_diffs_json, has_cover
                ) VALUES(@id, @raw, @title, @artist, @ill, @ez, @hd, @in, @at, @ch, @av, @hc);
                """;

            var pId = songCmd.Parameters.Add("@id", SqliteType.Text);
            var pRaw = songCmd.Parameters.Add("@raw", SqliteType.Text);
            var pTitle = songCmd.Parameters.Add("@title", SqliteType.Text);
            var pArtist = songCmd.Parameters.Add("@artist", SqliteType.Text);
            var pIll = songCmd.Parameters.Add("@ill", SqliteType.Text);
            var pEz = songCmd.Parameters.Add("@ez", SqliteType.Real);
            var pHd = songCmd.Parameters.Add("@hd", SqliteType.Real);
            var pIn = songCmd.Parameters.Add("@in", SqliteType.Real);
            var pAt = songCmd.Parameters.Add("@at", SqliteType.Real);
            var pCh = songCmd.Parameters.Add("@ch", SqliteType.Text);
            var pAv = songCmd.Parameters.Add("@av", SqliteType.Text);
            var pHc = songCmd.Parameters.Add("@hc", SqliteType.Integer);

            foreach (var s in meta.Songs.Values)
            {
                pId.Value = s.SongId;
                pRaw.Value = s.RawSongsId;
                pTitle.Value = s.Title;
                pArtist.Value = s.Artist;
                pIll.Value = s.Illustrator;
                pEz.Value = s.Difficulties.TryGetValue("EZ", out double ez) ? ez : DBNull.Value;
                pHd.Value = s.Difficulties.TryGetValue("HD", out double hd) ? hd : DBNull.Value;
                pIn.Value = s.Difficulties.TryGetValue("IN", out double inc) ? inc : DBNull.Value;
                pAt.Value = s.Difficulties.TryGetValue("AT", out double at) ? at : DBNull.Value;
                pCh.Value = JsonSerializer.Serialize(s.Charters);
                pAv.Value = JsonSerializer.Serialize(s.AvailableDiffs);
                pHc.Value = coverSongs.Contains(s.SongId) ? 1 : 0;
                songCmd.ExecuteNonQuery();
            }
        }

        using (var unlCmd = conn.CreateCommand())
        {
            unlCmd.Transaction = tx;
            unlCmd.CommandText = """
                INSERT OR IGNORE INTO catalog_unlocks(category, key_name, display_name, max_count)
                VALUES(@cat, @key, @disp, @max);
                """;
            var pCat = unlCmd.Parameters.Add("@cat", SqliteType.Text);
            var pKey = unlCmd.Parameters.Add("@key", SqliteType.Text);
            var pDisp = unlCmd.Parameters.Add("@disp", SqliteType.Text);
            var pMax = unlCmd.Parameters.Add("@max", SqliteType.Integer);

            foreach (var k in meta.SingleKeys)
            {
                pCat.Value = "single"; pKey.Value = k; pDisp.Value = k; pMax.Value = 1;
                unlCmd.ExecuteNonQuery();
            }
            foreach (var col in meta.Collections)
            {
                pCat.Value = "collection"; pKey.Value = col.Key; pDisp.Value = col.Title; pMax.Value = col.MaxSub;
                unlCmd.ExecuteNonQuery();
            }
            foreach (var k in meta.AllIllustrationKeys)
            {
                pCat.Value = "illustration"; pKey.Value = k; pDisp.Value = k; pMax.Value = 1;
                unlCmd.ExecuteNonQuery();
            }
            foreach (var av in meta.Avatars)
            {
                pCat.Value = "avatar"; pKey.Value = av; pDisp.Value = av; pMax.Value = 1;
                unlCmd.ExecuteNonQuery();
            }
            foreach (var s in meta.Songs.Values)
            {
                string stem = LocalSaveCodec.GradeKeyTitle(s.Title);
                if (string.IsNullOrEmpty(stem)) continue;
                pCat.Value = "grade"; pKey.Value = $"{stem}INSGrade"; pDisp.Value = $"{s.Title} · IN"; pMax.Value = 1;
                unlCmd.ExecuteNonQuery();
                if (s.Difficulties.ContainsKey("AT") || s.AvailableDiffs.Contains("AT"))
                {
                    pCat.Value = "grade"; pKey.Value = $"{stem}ATSGrade"; pDisp.Value = $"{s.Title} · AT"; pMax.Value = 1;
                    unlCmd.ExecuteNonQuery();
                }
            }
        }

        using (var avCmd = conn.CreateCommand())
        {
            avCmd.Transaction = tx;
            avCmd.CommandText = "INSERT INTO catalog_avatars(name, has_image) VALUES(@n, @hi);";
            var pN = avCmd.Parameters.Add("@n", SqliteType.Text);
            var pHi = avCmd.Parameters.Add("@hi", SqliteType.Integer);
            foreach (var av in meta.Avatars)
            {
                pN.Value = av;
                pHi.Value = avatarImages.Contains(av) ? 1 : 0;
                avCmd.ExecuteNonQuery();
            }
        }

        using (var mediaCmd = conn.CreateCommand())
        {
            mediaCmd.Transaction = tx;
            mediaCmd.CommandText = """
                INSERT OR REPLACE INTO catalog_media(media_key, kind, mime_type, width, height, data, sha256, updated_at)
                VALUES(@mk, @kind, @mime, @w, @h, @data, @sha, @now);
                """;
            var pMk = mediaCmd.Parameters.Add("@mk", SqliteType.Text);
            var pKind = mediaCmd.Parameters.Add("@kind", SqliteType.Text);
            var pMime = mediaCmd.Parameters.Add("@mime", SqliteType.Text);
            var pW = mediaCmd.Parameters.Add("@w", SqliteType.Integer);
            var pH = mediaCmd.Parameters.Add("@h", SqliteType.Integer);
            var pData = mediaCmd.Parameters.Add("@data", SqliteType.Blob);
            var pSha = mediaCmd.Parameters.Add("@sha", SqliteType.Text);
            var pNow = mediaCmd.Parameters.Add("@now", SqliteType.Text);

            foreach (var blob in mediaBlobs)
            {
                pMk.Value = blob.MediaKey;
                pKind.Value = blob.Kind;
                pMime.Value = blob.MimeType;
                pW.Value = blob.Width;
                pH.Value = blob.Height;
                pData.Value = blob.Data;
                pSha.Value = Convert.ToHexString(SHA256.HashData(blob.Data)).ToLowerInvariant();
                pNow.Value = now;
                mediaCmd.ExecuteNonQuery();
            }
        }

        using (var metaCmd = conn.CreateCommand())
        {
            metaCmd.Transaction = tx;
            metaCmd.CommandText = """
                INSERT INTO app_meta(key, value) VALUES('catalog_version', 'Phigros APK Extracted')
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                INSERT INTO app_meta(key, value) VALUES('catalog_imported_at', @now)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            metaCmd.Parameters.AddWithValue("@now", now);
            metaCmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private static MemoryStream CopyEntryToMemory(ZipArchiveEntry entry)
    {
        var ms = new MemoryStream((int)Math.Min(entry.Length, int.MaxValue));
        using var s = entry.Open();
        s.CopyTo(ms);
        ms.Position = 0;
        return ms;
    }

    private sealed record CatalogSongRecord(
        string SongId,
        string RawSongsId,
        string Title,
        string Artist,
        string Illustrator,
        Dictionary<string, double> Difficulties,
        Dictionary<string, string> Charters,
        List<string> AvailableDiffs);

    private sealed record ParsedApkMetadata(
        Dictionary<string, CatalogSongRecord> Songs,
        Dictionary<string, string> SongAliases,
        List<string> SingleKeys,
        List<string> AllIllustrationKeys,
        List<(string Key, string Title, int MaxSub)> Collections,
        List<string> Avatars,
        Dictionary<string, string> AvatarAliases,
        Dictionary<string, string> AvatarNormalizedAliases);

    private sealed record PendingMediaBlob(
        string MediaKey,
        string Kind,
        string MimeType,
        int Width,
        int Height,
        byte[] Data);
}
