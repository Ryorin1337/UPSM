using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace UPSM.Core.Apk;

/// <summary>
/// Parses Unity Addressables catalog.json (ContentCatalogData) to map asset keys/paths
/// to their .bundle files inside an APK without scanning audio/chart bundles.
/// </summary>
public static class AddressablesCatalogParser
{
    public sealed record CatalogEntryMapping(string AssetKey, string InternalId, string BundleFileName);

    public static List<CatalogEntryMapping> Parse(string catalogJson)
    {
        var results = new List<CatalogEntryMapping>();
        using var doc = JsonDocument.Parse(catalogJson);
        var root = doc.RootElement;

        if (!root.TryGetProperty("m_InternalIds", out var internalIdsEl) ||
            !root.TryGetProperty("m_KeyDataString", out var keyDataEl) ||
            !root.TryGetProperty("m_BucketDataString", out var bucketDataEl) ||
            !root.TryGetProperty("m_EntryDataString", out var entryDataEl))
        {
            return results;
        }

        var rawInternalIds = internalIdsEl.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray();
        string[] prefixes = root.TryGetProperty("m_InternalIdPrefixes", out var prefixesEl)
            ? prefixesEl.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray()
            : Array.Empty<string>();
        var internalIds = ExpandInternalIdPrefixes(rawInternalIds, prefixes);
        byte[] keyData = Convert.FromBase64String(keyDataEl.GetString() ?? string.Empty);
        byte[] bucketData = Convert.FromBase64String(bucketDataEl.GetString() ?? string.Empty);
        byte[] entryData = Convert.FromBase64String(entryDataEl.GetString() ?? string.Empty);

        var buckets = ReadBuckets(bucketData);
        var entries = ReadEntries(entryData);

        var bucketKeyByEntryIndex = new Dictionary<int, string>();
        var bucketEntriesByKeyOffset = new Dictionary<int, int[]>();
        foreach (var (keyOffset, entryIndices) in buckets)
        {
            string? keyStr = ReadSerializedKeyString(keyData, keyOffset);
            if (keyStr is null) continue;
            bucketEntriesByKeyOffset[keyOffset] = entryIndices;
            foreach (int idx in entryIndices)
                bucketKeyByEntryIndex.TryAdd(idx, keyStr);
        }

        // Map each bucket key -> dependency bundle internalId
        for (int bIdx = 0; bIdx < buckets.Count; bIdx++)
        {
            var (keyOffset, entryIndices) = buckets[bIdx];
            string? keyStr = ReadSerializedKeyString(keyData, keyOffset);
            if (string.IsNullOrEmpty(keyStr)) continue;

            foreach (int entryIdx in entryIndices)
            {
                if ((uint)entryIdx >= (uint)entries.Length) continue;
                var entry = entries[entryIdx];
                if ((uint)entry.InternalIdIndex >= (uint)internalIds.Length) continue;
                string internalId = internalIds[entry.InternalIdIndex];

                // DependencyKeyIndex points to bucket index or key offset; Addressables v1 stores bucket index in dependencyIndex
                string? bundleName = ResolveBundleFromDependencies(entry.DependencyKeyIndex, buckets, entries, internalIds)
                    ?? ExtractBundleFileName(internalId);
                if (!string.IsNullOrEmpty(bundleName))
                {
                    results.Add(new CatalogEntryMapping(keyStr, internalId, bundleName));
                }
            }
        }

        return results;
    }

    private static string? ResolveBundleFromDependencies(
        int depKeyIndex,
        List<(int KeyOffset, int[] EntryIndices)> buckets,
        CatalogEntry[] entries,
        string[] internalIds)
    {
        if (depKeyIndex < 0 || depKeyIndex >= buckets.Count) return null;
        foreach (int depEntryIdx in buckets[depKeyIndex].EntryIndices)
        {
            if ((uint)depEntryIdx >= (uint)entries.Length) continue;
            int idIdx = entries[depEntryIdx].InternalIdIndex;
            if ((uint)idIdx >= (uint)internalIds.Length) continue;
            string depId = internalIds[idIdx];
            string? bundleName = ExtractBundleFileName(depId);
            if (!string.IsNullOrEmpty(bundleName))
                return bundleName;
        }
        return null;
    }

    private static string[] ExpandInternalIdPrefixes(string[] rawIds, string[] prefixes)
    {
        if (prefixes.Length == 0) return rawIds;
        var expanded = new string[rawIds.Length];
        for (int i = 0; i < rawIds.Length; i++)
        {
            string s = rawIds[i];
            int hash = s.IndexOf('#');
            if (hash > 0 && int.TryParse(s.AsSpan(0, hash), out int prefixIdx) && (uint)prefixIdx < (uint)prefixes.Length)
            {
                expanded[i] = prefixes[prefixIdx] + s[(hash + 1)..];
            }
            else
            {
                expanded[i] = s;
            }
        }
        return expanded;
    }

    private static string? ExtractBundleFileName(string id)
    {
        if (string.IsNullOrEmpty(id) || !id.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))
            return null;
        int slash = id.LastIndexOfAny(new[] { '/', '\\' });
        return slash >= 0 ? id[(slash + 1)..] : id;
    }

    private static List<(int KeyOffset, int[] EntryIndices)> ReadBuckets(byte[] data)
    {
        var list = new List<(int, int[])>();
        if (data.Length < 4) return list;

        int pos = 0;
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4));
        pos += 4;
        for (int i = 0; i < count && pos + 8 <= data.Length; i++)
        {
            int keyOffset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4));
            int entryCount = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos + 4, 4));
            pos += 8;
            if (entryCount < 0 || pos + entryCount * 4 > data.Length) break;
            var indices = new int[entryCount];
            for (int j = 0; j < entryCount; j++)
            {
                indices[j] = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4));
                pos += 4;
            }
            list.Add((keyOffset, indices));
        }
        return list;
    }

    private static CatalogEntry[] ReadEntries(byte[] data)
    {
        if (data.Length < 4) return Array.Empty<CatalogEntry>();
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0, 4));
        const int stride = 28; // 7 * int32
        int maxCount = Math.Min(count, (data.Length - 4) / stride);
        var entries = new CatalogEntry[Math.Max(0, maxCount)];
        int pos = 4;
        for (int i = 0; i < maxCount; i++)
        {
            entries[i] = new CatalogEntry(
                BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4)),
                BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos + 4, 4)),
                BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos + 8, 4)),
                BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos + 12, 4)),
                BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos + 16, 4)),
                BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos + 20, 4)),
                BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos + 24, 4)));
            pos += stride;
        }
        return entries;
    }

    private static string? ReadSerializedKeyString(byte[] data, int offset)
    {
        if ((uint)offset >= (uint)data.Length) return null;
        byte objType = data[offset];
        int pos = offset + 1;
        if (objType == 0) // AsciiString
        {
            if (pos + 4 > data.Length) return null;
            int len = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4));
            pos += 4;
            if (len < 0 || pos + len > data.Length) return null;
            return Encoding.ASCII.GetString(data, pos, len);
        }
        if (objType == 1) // UnicodeString
        {
            if (pos + 4 > data.Length) return null;
            int len = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4));
            pos += 4;
            if (len < 0 || pos + len > data.Length) return null;
            return Encoding.Unicode.GetString(data, pos, len);
        }
        return null;
    }

    private readonly record struct CatalogEntry(
        int InternalIdIndex,
        int ProviderIndex,
        int DependencyKeyIndex,
        int DepHash,
        int DataIndex,
        int PrimaryKeyIndex,
        int ResourceTypeIndex);
}
