using System.Text;
using AssetsTools.NET;
using UPSM.Core.Apk;
using Xunit;

namespace UPSM.Core.Tests;

public sealed class TypeTreeLoaderTests
{
    [Fact]
    public void LoadEmbedded_ParsesAllThreePhigrosScriptsWithValidArrayFlags()
    {
        var loader = TypeTreeLoader.LoadEmbedded();

        Assert.True(loader.TryGetTemplate("GameInformation", out var gi));
        Assert.Equal("MonoBehaviour", gi.Type);
        Assert.Contains(gi.Children, c => c.Name == "song");
        Assert.Contains(gi.Children, c => c.Name == "keyStore");

        var songField = gi["song"];
        Assert.Contains(songField.Children, c => c.Name == "mainSongs");
        Assert.Contains(songField.Children, c => c.Name == "extraSongs");
        Assert.Contains(songField.Children, c => c.Name == "sideStorySongs");

        var mainSongsArr = songField["mainSongs"]["Array"];
        Assert.True(mainSongsArr.IsArray);
        Assert.True(mainSongsArr.HasValue);

        var keyStoreArr = gi["keyStore"]["Array"];
        Assert.True(keyStoreArr.IsArray);
        Assert.True(keyStoreArr.HasValue);

        Assert.True(loader.TryGetTemplate("GetCollectionControl", out var cc));
        var colArr = cc["collectionItems"]["Array"];
        Assert.True(colArr.IsArray);
        Assert.True(colArr.HasValue);

        Assert.True(loader.TryGetTemplate("TipsProvider", out var tp));
        Assert.NotEmpty(tp.Children);
    }

    [Fact]
    public void GetCollectionControlTemplate_DeserializesSyntheticBinaryPayload()
    {
        var loader = TypeTreeLoader.LoadEmbedded();
        Assert.True(loader.TryGetTemplate("GetCollectionControl", out var ccTpl));

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        void Align4()
        {
            while (ms.Position % 4 != 0) bw.Write((byte)0);
        }

        void WriteStr(string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s);
            bw.Write(b.Length);
            bw.Write(b);
            Align4();
        }

        // MonoBehaviour header: m_GameObject (fileId=0, pathId=10), m_Enabled=1 (+3pad), m_Script (fileId=1, pathId=20), m_Name
        bw.Write(0); bw.Write(10L);
        bw.Write((byte)1); Align4();
        bw.Write(1); bw.Write(20L);
        WriteStr("GetCollectionControl");

        // collectionItems: count = 1
        bw.Write(1);
        bw.Write(1); bw.Write(2); bw.Write(3); // getSong, getType, getPower
        WriteStr("i1"); WriteStr("i2"); WriteStr("i3");
        WriteStr("col_key_1");
        bw.Write(4); // subIndex
        WriteStr("code"); WriteStr("示例收藏品"); WriteStr("繁"); WriteStr("En"); WriteStr("Ja"); WriteStr("Ko");

        // avatars: count = 1
        bw.Write(1);
        bw.Write(0); bw.Write(0); bw.Write(0);
        WriteStr(""); WriteStr(""); WriteStr("");
        WriteStr("AvName");
        WriteStr("Avatar/AvName");

        ms.Position = 0;
        var reader = new AssetsFileReader(ms);
        var val = ccTpl.MakeValue(reader, null!);

        var colArr = val["collectionItems"]["Array"];
        var colItem = Assert.Single(colArr.Children);
        Assert.Equal("col_key_1", colItem["key"].AsString);
        Assert.Equal(4, colItem["subIndex"].AsInt);
        Assert.Equal("示例收藏品", colItem["multiLanguageTitle"]["chinese"].AsString);

        var avArr = val["avatars"]["Array"];
        var avItem = Assert.Single(avArr.Children);
        Assert.Equal("AvName", avItem["name"].AsString);
        Assert.Equal("Avatar/AvName", avItem["addressableKey"].AsString);
    }
}
