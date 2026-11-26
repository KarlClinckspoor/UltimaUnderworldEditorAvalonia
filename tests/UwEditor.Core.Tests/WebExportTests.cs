using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using UwEditor.Core.Export;
using Xunit;

namespace UwEditor.Core.Tests
{
    /// <summary>The export for the web (Export/WebExport, docs/WEB-EXPORT.md): the checks the readers' contract asks for.</summary>
    public class WebExportTests
    {
        static string Temp() { return Path.Combine(Path.GetTempPath(), "uw-web-" + Guid.NewGuid().ToString("N")); }

        static Dictionary<string, string> Hashes(string folder)
        {
            var d = new Dictionary<string, string>();
            using (var sha = SHA256.Create())
                foreach (string f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
                    d[Path.GetRelativePath(folder, f).Replace('\\', '/')] = Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(f)));
            return d;
        }

        /// <summary>Everything the files say about each other holds: counts and sizes, layers, sprite rectangles, objects and links.</summary>
        static void Check(string folder, WebExportResult res)
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")));
            var root = manifest.RootElement;
            Assert.Equal("uwweb", root.GetProperty("format").GetString());
            Assert.Equal(1, root.GetProperty("version").GetInt32());
            var tex = root.GetProperty("textures");
            int layers = tex.GetProperty("count").GetInt32();
            Assert.Equal((layers + WebExport.LayersPerStrip - 1) / WebExport.LayersPerStrip, tex.GetProperty("files").GetArrayLength());
            foreach (var a in tex.GetProperty("animated").EnumerateArray())
            {
                Assert.True(a.GetProperty("frames").GetArrayLength() > 1);
                Assert.Equal(a.GetProperty("layer").GetInt32(), a.GetProperty("frames")[0].GetInt32());
                foreach (var f in a.GetProperty("frames").EnumerateArray()) Assert.InRange(f.GetInt32(), 0, layers - 1);
            }
            int pageW = root.GetProperty("sprites").GetProperty("width").GetInt32(), pageH = root.GetProperty("sprites").GetProperty("height").GetInt32();
            var ids = root.GetProperty("levels").EnumerateArray().Select(l => l.GetProperty("id").GetInt32()).ToList();
            Assert.Equal(res.Levels, ids);
            foreach (var l in root.GetProperty("levels").EnumerateArray())
            {
                string dir = Path.Combine(folder, "levels", l.GetProperty("id").GetInt32().ToString());
                using var objects = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "objects.json")));
                var o = objects.RootElement;
                Assert.Equal(1024, o.GetArrayLength());
                Func<int, bool> real = i => i >= 0 && i < 1024 && o[i].ValueKind == JsonValueKind.Object;
                Assert.Equal(l.GetProperty("objects").GetInt32(), Enumerable.Range(0, 1024).Count(real));

                int vertices = l.GetProperty("vertices").GetInt32();
                var mesh = File.ReadAllBytes(Path.Combine(dir, "mesh.bin"));
                Assert.Equal(vertices * WebExport.MeshVertexBytes + vertices / 3 * 2, mesh.Length);
                for (int t = 0; t < vertices / 3; t++)
                {
                    var p = new float[3][];
                    for (int j = 0; j < 3; j++)
                    {
                        int at = (t * 3 + j) * WebExport.MeshVertexBytes;
                        p[j] = new[] { BitConverter.ToSingle(mesh, at), BitConverter.ToSingle(mesh, at + 4), BitConverter.ToSingle(mesh, at + 8) };
                        Assert.InRange(BitConverter.ToUInt16(mesh, at + 20), 0, layers - 1);
                        Assert.Equal(mesh[t * 3 * WebExport.MeshVertexBytes + 23], mesh[at + 23]);
                    }
                    // the cross product points away from the open space: down under a floor, up above a ceiling
                    float cy = (p[1][2] - p[0][2]) * (p[2][0] - p[0][0]) - (p[1][0] - p[0][0]) * (p[2][2] - p[0][2]);
                    int kind = mesh[t * 3 * WebExport.MeshVertexBytes + 23];
                    Assert.InRange(kind, 0, 2);
                    if (kind == 0) Assert.True(cy <= 1e-6f, "a floor faces down");
                    if (kind == 2) Assert.True(cy >= -1e-6f, "a ceiling faces up");
                    Assert.InRange(BitConverter.ToUInt16(mesh, vertices * WebExport.MeshVertexBytes + t * 2), 0, 4095);
                }

                int modelVertices = l.GetProperty("modelVertices").GetInt32();
                var models = File.ReadAllBytes(Path.Combine(dir, "models.bin"));
                Assert.Equal(modelVertices * WebExport.ModelVertexBytes, models.Length);
                Assert.Equal(0, modelVertices % 3);
                for (int i = 0; i < modelVertices; i++)
                {
                    int layer = BitConverter.ToUInt16(models, i * WebExport.ModelVertexBytes + 20);
                    Assert.True(layer == 0xFFFF || layer < layers);
                    Assert.True(real(BitConverter.ToUInt16(models, i * WebExport.ModelVertexBytes + 24)));
                    if (layer != 0xFFFF)
                    {
                        Assert.InRange(BitConverter.ToSingle(models, i * WebExport.ModelVertexBytes + 12), -1e-4f, 1.0001f);
                        Assert.InRange(BitConverter.ToSingle(models, i * WebExport.ModelVertexBytes + 16), -1e-4f, 1.0001f);
                    }
                }

                int sprites = l.GetProperty("sprites").GetInt32();
                var sp = File.ReadAllBytes(Path.Combine(dir, "sprites.bin"));
                Assert.Equal(sprites * WebExport.SpriteBytes, sp.Length);
                for (int i = 0; i < sprites; i++)
                {
                    int at = i * WebExport.SpriteBytes;
                    int x = BitConverter.ToUInt16(sp, at + 22), y = BitConverter.ToUInt16(sp, at + 24), w = BitConverter.ToUInt16(sp, at + 26), h = BitConverter.ToUInt16(sp, at + 28);
                    Assert.True(w > 0 && h > 0 && x + w <= pageW && y + h <= pageH);
                    Assert.True(real(BitConverter.ToUInt16(sp, at + 30)));
                }

                var tiles = File.ReadAllBytes(Path.Combine(dir, "tiles.bin"));
                Assert.Equal(64 * 64 * WebExport.TileBytes, tiles.Length);
                for (int i = 0; i < 4096; i++)
                {
                    Assert.InRange(tiles[i * 8], 0, 9);
                    Assert.InRange(tiles[i * 8 + 1], 0, 15);
                    Assert.InRange(BitConverter.ToUInt16(tiles, i * 8 + 2), 0, layers - 1);
                    Assert.InRange(BitConverter.ToUInt16(tiles, i * 8 + 4), 0, layers - 1);
                }

                foreach (var e in o.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object) continue;
                    Assert.False(string.IsNullOrEmpty(e.GetProperty("name").GetString()));
                    if (e.TryGetProperty("in", out var holder)) Assert.True(real(holder.GetInt32()));
                    if (!e.TryGetProperty("link", out var link)) continue;
                    foreach (var k in link.TryGetProperty("does", out var does) ? new[] { link, does } : new[] { link })
                    {
                        if (k.TryGetProperty("level", out var to)) Assert.Contains(to.GetInt32(), ids);
                        else Assert.True(real(k.GetProperty("object").GetInt32()));
                        if (k.TryGetProperty("via", out var via)) foreach (var v in via.EnumerateArray()) Assert.True(real(v.GetInt32()));
                    }
                }
                Assert.True(new FileInfo(Path.Combine(dir, "map.png")).Length > 1000);
            }
            Assert.Equal(res.Files.Keys.OrderBy(x => x, StringComparer.Ordinal), Hashes(folder).Keys.OrderBy(x => x, StringComparer.Ordinal));
            foreach (var f in res.Files) Assert.Equal(f.Value, new FileInfo(Path.Combine(folder, f.Key)).Length);
            Assert.Contains("Total: " + res.Files.Count + " files", res.Report());
        }

        [Fact]
        public void Two_levels_of_UW1_pass_the_checks_and_come_out_the_same_twice()
        {
            string g = GameData.Game("UW"); if (g == null) return;
            string a = Temp(), b = Temp();
            try
            {
                var first = WebExport.Run(GameSession.Open(g), a, new[] { 1, 2 });
                Check(a, first);
                WebExport.Run(GameSession.Open(g), b, new[] { 1, 2 });
                Assert.Equal(Hashes(a), Hashes(b));

                // level 1 leads to level 2 by a teleport with the height of the floor it lands on
                using (var objects = JsonDocument.Parse(File.ReadAllText(Path.Combine(a, "levels", "1", "objects.json"))))
                    Assert.Contains(objects.RootElement.EnumerateArray(), e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("link", out var l)
                        && l.GetProperty("kind").GetString() == "teleport" && l.GetProperty("level").GetInt32() == 2 && l.TryGetProperty("z", out _));
                using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(a, "manifest.json"))))
                    Assert.True(manifest.RootElement.GetProperty("levels")[0].TryGetProperty("start", out _));

                // an export over an older one takes the older one's files away and leaves what is not its own
                File.WriteAllText(Path.Combine(a, "notes.txt"), "mine");
                File.WriteAllText(Path.Combine(a, "levels", "2", "mine.txt"), "mine");
                var again = WebExport.Run(GameSession.Open(g), a, new[] { 1 });
                Assert.True(File.Exists(Path.Combine(a, "notes.txt")));
                Assert.True(File.Exists(Path.Combine(a, "levels", "2", "mine.txt")));
                Assert.False(File.Exists(Path.Combine(a, "levels", "2", "mesh.bin")));
                Assert.Equal(new[] { 1 }, again.Levels);
                Assert.Throws<ArgumentException>(() => WebExport.Run(GameSession.Open(g), b, new[] { 77 }));
            }
            finally
            {
                foreach (string d in new[] { a, b }) if (Directory.Exists(d)) Directory.Delete(d, true);
            }
        }

        [Fact]
        public void A_level_of_UW2_passes_the_checks()
        {
            string g = GameData.Game("UW2"); if (g == null) return;
            string a = Temp();
            try
            {
                var res = WebExport.Run(GameSession.Open(g), a, new[] { 1, 2 });
                Check(a, res);
                using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(a, "manifest.json")));
                Assert.Equal("uw2", manifest.RootElement.GetProperty("game").GetString());
                Assert.Equal("Britannia", manifest.RootElement.GetProperty("levels")[0].GetProperty("realm").GetString());
            }
            finally { if (Directory.Exists(a)) Directory.Delete(a, true); }
        }

        [Theory]
        [InlineData("UW", 9)]
        [InlineData("UW2", 40)]
        public void Every_level_exports(string game, int atLeast)
        {
            string g = GameData.Game(game); if (g == null) return;
            string a = Temp();
            try
            {
                var res = WebExport.Run(GameSession.Open(g), a);
                Assert.True(res.Levels.Count >= atLeast);
                Check(a, res);

                // identified names: enchanted objects say what they are, and wands their charges
                var all = res.Levels.SelectMany(n => JsonDocument.Parse(File.ReadAllText(Path.Combine(a, "levels", n.ToString(), "objects.json"))).RootElement
                    .EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).ToList()).ToList();
                Assert.Contains(all, e => e.TryGetProperty("of", out var of) && of.GetString().Length > 0 && of.GetString() != "UNNAMED");
                Assert.Contains(all, e => e.TryGetProperty("charges", out _));
                if (game == "UW2") Assert.Contains(all, e => e.TryGetProperty("note", out _));

                // the gravestone and door models are mapped onto their pictures, not the see-through margin
                int moved = 0;
                foreach (int n in res.Levels)
                {
                    var models = File.ReadAllBytes(Path.Combine(a, "levels", n.ToString(), "models.bin"));
                    for (int i = 0; i * WebExport.ModelVertexBytes < models.Length; i++)
                    {
                        int at = i * WebExport.ModelVertexBytes;
                        if (BitConverter.ToUInt16(models, at + 20) == 0xFFFF) continue;
                        float v = BitConverter.ToSingle(models, at + 16);
                        if (v > 0.2f && v < 0.3f) moved++;
                    }
                }
                Assert.True(moved > 0, "some model's top edge starts below the layer's top (the gravestone's 16 empty rows)");
            }
            finally { if (Directory.Exists(a)) Directory.Delete(a, true); }
        }
    }
}
