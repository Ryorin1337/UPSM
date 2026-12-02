using System.Text;
using System.Text.Json;
using AssetsTools.NET;

namespace UPSM.Core.Apk;

/// <summary>
/// Loads UPSM's embedded typetree.json (schema definitions only, zero game assets)
/// and converts Unity flat m_Level TypeTree node arrays into AssetsTools.NET
/// AssetTypeTemplateField hierarchies using AssetsTools.NET's native TypeTreeBlob parser.
/// </summary>
public sealed class TypeTreeLoader
{
    private readonly Dictionary<string, AssetTypeTemplateField> _templates = new(StringComparer.Ordinal);

    private TypeTreeLoader() { }

    public static TypeTreeLoader LoadEmbedded()
    {
        var asm = typeof(TypeTreeLoader).Assembly;
        string? resName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("typetree.json", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Embedded resource typetree.json not found.");

        using var stream = asm.GetManifestResourceStream(resName)!;
        return LoadFromStream(stream);
    }

    public static TypeTreeLoader LoadFromStream(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream);
        var loader = new TypeTreeLoader();
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Array) continue;
            var nodes = new List<RawNode>();
            foreach (var el in prop.Value.EnumerateArray())
            {
                nodes.Add(new RawNode(
                    el.GetProperty("m_Type").GetString() ?? string.Empty,
                    el.GetProperty("m_Name").GetString() ?? string.Empty,
                    el.GetProperty("m_MetaFlag").GetUInt32(),
                    el.GetProperty("m_Level").GetInt32()));
            }
            if (nodes.Count > 0)
            {
                loader._templates[prop.Name] = BuildFromTypeBlob(nodes);
            }
        }
        return loader;
    }

    public bool TryGetTemplate(string scriptName, out AssetTypeTemplateField template) =>
        _templates.TryGetValue(scriptName, out template!);

    public IReadOnlyCollection<string> ScriptNames => _templates.Keys;

    public static AssetTypeTemplateField CreateMonoBehaviourHeadTemplate() => BuildFromTypeBlob(new[]
    {
        new RawNode("MonoBehaviour", "Base", 0, 0),
        new RawNode("PPtr<GameObject>", "m_GameObject", 0, 1),
        new RawNode("int", "m_FileID", 0, 2),
        new RawNode("SInt64", "m_PathID", 0, 2),
        new RawNode("UInt8", "m_Enabled", 0x4000, 1),
        new RawNode("PPtr<MonoScript>", "m_Script", 0, 1),
        new RawNode("int", "m_FileID", 0, 2),
        new RawNode("SInt64", "m_PathID", 0, 2),
        new RawNode("string", "m_Name", 0, 1),
        new RawNode("Array", "Array", 0x4000, 2),
        new RawNode("int", "size", 0, 3),
        new RawNode("char", "data", 0, 3),
    });

    private static AssetTypeTemplateField BuildFromTypeBlob(IReadOnlyList<RawNode> rawNodes)
    {
        var blob = new TypeTreeBlob
        {
            Nodes = new List<TypeTreeNode>(rawNodes.Count),
        };

        using var strMs = new MemoryStream();
        var strOffsets = new Dictionary<string, uint>(StringComparer.Ordinal);

        uint InternString(string s)
        {
            if (strOffsets.TryGetValue(s, out uint existing))
                return existing;
            uint offset = (uint)strMs.Position;
            byte[] utf8 = Encoding.UTF8.GetBytes(s);
            strMs.Write(utf8, 0, utf8.Length);
            strMs.WriteByte(0);
            strOffsets[s] = offset;
            return offset;
        }

        for (int i = 0; i < rawNodes.Count; i++)
        {
            var rn = rawNodes[i];
            TypeTreeNodeFlags typeFlags = rn.Type is "Array" or "TypelessData" ? TypeTreeNodeFlags.Array : TypeTreeNodeFlags.None;
            blob.Nodes.Add(new TypeTreeNode
            {
                Level = (byte)rn.Level,
                TypeFlags = typeFlags,
                MetaFlags = rn.MetaFlag,
                TypeStrOffset = InternString(rn.Type),
                NameStrOffset = InternString(rn.Name),
                Index = (uint)i,
                ByteSize = -1,
                Version = 1,
            });
        }

        blob.StringBufferBytes = strMs.ToArray();

        var root = new AssetTypeTemplateField();
        root.FromTypeBlob(blob);
        return root;
    }

    private readonly record struct RawNode(string Type, string Name, uint MetaFlag, int Level);
}
