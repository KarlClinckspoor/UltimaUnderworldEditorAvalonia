using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UltimateEditor.Games;
using UltimateEditor.Uw1;
using UwEditor.Core.Editing;
using UwEditor.Core.Graphics;

namespace UwEditor.Core.Export
{
    /// <summary>What a web export wrote: each file with its size, and the levels.</summary>
    public sealed class WebExportResult
    {
        public readonly List<int> Levels = new List<int>();
        /// <summary>Every file written, by its path under the output folder ('/' between parts), with its size.</summary>
        public readonly SortedDictionary<string, long> Files = new SortedDictionary<string, long>(StringComparer.Ordinal);
        public long TotalBytes { get { return Files.Values.Sum(); } }

        /// <summary>The size report: bytes for each kind of file, for each level, and in all.</summary>
        public string Report()
        {
            var sb = new StringBuilder();
            Func<string, string> kind = f =>
            {
                string n = f.Substring(f.LastIndexOf('/') + 1);
                if (n.StartsWith("tex-")) return "tex-*.png";
                if (n.StartsWith("sprites-")) return "sprites-*.png";
                return n;
            };
            sb.AppendLine("By kind of file:");
            foreach (var g in Files.GroupBy(f => kind(f.Key)).OrderBy(g => g.Key, StringComparer.Ordinal))
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  {0,-16} {1,4} file{2} {3,12:N0} bytes", g.Key, g.Count(), g.Count() == 1 ? " " : "s", g.Sum(f => f.Value)));
            sb.AppendLine("By level:");
            foreach (int level in Levels)
            {
                string p = "levels/" + level + "/";
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  level {0,-3} {1,12:N0} bytes", level, Files.Where(f => f.Key.StartsWith(p, StringComparison.Ordinal)).Sum(f => f.Value)));
            }
            sb.Append(string.Format(CultureInfo.InvariantCulture, "Total: {0} files, {1:N0} bytes", Files.Count, TotalBytes));
            return sb.ToString();
        }
    }

    /// <summary>
    /// The export for the web (docs/WEB-EXPORT.md; asked for by UltimaCartographer's
    /// docs/uw-export.md): each level as the 3D view builds it (LevelScene: the surfaces, the
    /// models, the sprites), the 2D map (MapPicture), the tile grid and what each object is, with
    /// the wall and floor textures of all the levels in one set and the game's light tables.
    /// Nothing here knows the game beyond what those classes give: it writes them out. The same
    /// game files give the same bytes.
    /// </summary>
    public static class WebExport
    {
        public const string Format = "uwweb";
        public const int Version = 1;
        /// <summary>The most layers one texture strip holds (64 × 16384 pixels).</summary>
        public const int LayersPerStrip = 256;
        /// <summary>The sizes of the records in the .bin files.</summary>
        public const int MeshVertexBytes = 24, ModelVertexBytes = 28, SpriteBytes = 36, TileBytes = 8;
        const int Edge = LevelScene.LayerEdge;

        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        static readonly string[] AttitudeNames = { "hostile", "upset", "mellow", "friendly" };
        static readonly string[] LevelFiles = { "mesh.bin", "models.bin", "sprites.bin", "tiles.bin", "objects.json", "map.png" };

        /// <summary>The textures of all the levels, each picture once (by its pixels).</summary>
        sealed class TextureSet
        {
            public readonly List<RgbaImage> Layers = new List<RgbaImage>();
            readonly Dictionary<string, int> byPixels = new Dictionary<string, int>(StringComparer.Ordinal);
            /// <summary>The game texture a layer came from (wall or floor, and its number), where it is known: the animation needs its palette entries.</summary>
            public readonly Dictionary<int, KeyValuePair<bool, int>> Source = new Dictionary<int, KeyValuePair<bool, int>>();

            public int Add(RgbaImage img, bool? wall = null, int number = -1)
            {
                if (img.Width != Edge || img.Height != Edge) img = ObjectModels.Resample(img, Edge);
                string key;
                using (var sha = SHA256.Create()) key = Convert.ToBase64String(sha.ComputeHash(img.Pixels));
                int layer;
                if (!byPixels.TryGetValue(key, out layer))
                {
                    layer = Layers.Count;
                    Layers.Add(img);
                    byPixels[key] = layer;
                }
                if (wall != null && number >= 0 && !Source.ContainsKey(layer)) Source[layer] = new KeyValuePair<bool, int>(wall.Value, number);
                return layer;
            }
        }

        sealed class Ctx
        {
            public GameSession S;
            public string Out;
            public readonly WebExportResult Result = new WebExportResult();
            public readonly TextureSet Textures = new TextureSet();
            public SpriteAtlas Atlas;
            public GameLight Light;
            /// <summary>Every level there is, read once: a teleport's height comes from the level it leads to.</summary>
            public readonly SortedDictionary<int, LevelModel> All = new SortedDictionary<int, LevelModel>();
            public readonly Dictionary<int, string> KeyNames = new Dictionary<int, string>();
        }

        /// <summary>
        /// Writes the export for the levels given (all that are there when null) into outFolder,
        /// in place of what an earlier export wrote there; other files are left alone.
        /// </summary>
        public static WebExportResult Run(GameSession s, string outFolder, IList<int> levels = null)
        {
            if (s == null) throw new ArgumentNullException("s");
            var c = new Ctx { S = s, Out = Path.GetFullPath(outFolder) };
            foreach (var slot in s.LevelSlots())
            {
                if (!slot.Present) continue;
                try { c.All[slot.Level] = s.LoadLevel(slot.Level); } catch (Exception) { }
            }
            var wanted = (levels == null || levels.Count == 0 ? c.All.Keys.ToList() : levels.Distinct().OrderBy(x => x).ToList());
            foreach (int n in wanted)
                if (!c.All.ContainsKey(n)) throw new ArgumentException("There is no level " + n + " in this game (it has " + string.Join(", ", c.All.Keys) + ").");
            if (s.Graphics == null) throw new InvalidOperationException("The game's graphics could not be read.");
            c.Atlas = SpriteAtlas.Build(s.Graphics.ObjectPictures);
            c.Light = GameLight.Load(s.DataFolder, s.Graphics.Palette);
            try
            {
                foreach (var g in KeyIndex.Build(s, n => { LevelModel m; return c.All.TryGetValue(n, out m) ? m : null; }))
                {
                    string name = !string.IsNullOrWhiteSpace(g.Text) ? g.Text.Trim() : null;
                    if (name != null) c.KeyNames[g.Id] = name;
                }
            }
            catch (Exception) { }

            Clean(c);
            var entries = new List<object>();
            foreach (int n in wanted)
            {
                entries.Add(Level(c, c.All[n], wanted));
                c.Result.Levels.Add(n);
            }
            var animated = Animate(c);
            var strips = WriteStrips(c);
            Write(c, "sprites-0.png", Png.EncodeRgba(c.Atlas.Image.Width, c.Atlas.Image.Height, c.Atlas.Image.Pixels));
            Write(c, "light.json", Utf8.GetBytes(ArxJson.Write(LightDocument(c, wanted))));

            var manifest = new JObj()
                .Add("format", Format).Add("version", Version).Add("game", s.IsUw2 ? "uw2" : "uw1")
                .Add("axes", "x east, y up, z north, in tiles; tile (tx, ty) covers x tx..tx+1 and z ty..ty+1")
                .Add("winding", "every level triangle's front faces the open space: counter-clockwise seen from inside when drawn unmirrored (x east to the right, z north away); cross(v1 - v0, v2 - v0) on the plain numbers points away from the open space. Models are not wound consistently: draw both sides.")
                .Add("bytes", new JObj().Add("meshVertex", MeshVertexBytes).Add("modelVertex", ModelVertexBytes).Add("sprite", SpriteBytes).Add("tile", TileBytes))
                .Add("textures", new JObj().Add("files", strips).Add("count", c.Textures.Layers.Count).Add("size", Edge).Add("perFile", LayersPerStrip).Add("animated", animated))
                .Add("sprites", new JObj().Add("files", new List<object> { "sprites-0.png" }).Add("width", c.Atlas.Image.Width).Add("height", c.Atlas.Image.Height))
                .Add("levels", entries);
            Write(c, "manifest.json", Utf8.GetBytes(ArxJson.Write(manifest)));
            return c.Result;
        }

        // ---- files

        static void Write(Ctx c, string rel, byte[] bytes)
        {
            string path = Path.Combine(c.Out, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, bytes);
            c.Result.Files[rel] = bytes.Length;
        }

        /// <summary>Takes away what an earlier export wrote: its own file names only.</summary>
        static void Clean(Ctx c)
        {
            if (!Directory.Exists(c.Out)) return;
            foreach (string f in Directory.GetFiles(c.Out))
            {
                string n = Path.GetFileName(f);
                bool ours = n == "manifest.json" || n == "light.json"
                    || ((n.StartsWith("tex-", StringComparison.Ordinal) || n.StartsWith("sprites-", StringComparison.Ordinal)) && n.EndsWith(".png", StringComparison.Ordinal));
                if (ours) File.Delete(f);
            }
            string levels = Path.Combine(c.Out, "levels");
            if (!Directory.Exists(levels)) return;
            foreach (string d in Directory.GetDirectories(levels))
            {
                int n;
                if (!int.TryParse(Path.GetFileName(d), NumberStyles.None, CultureInfo.InvariantCulture, out n)) continue;
                foreach (string f in LevelFiles)
                {
                    string p = Path.Combine(d, f);
                    if (File.Exists(p)) File.Delete(p);
                }
                if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
            }
        }

        static List<object> WriteStrips(Ctx c)
        {
            var files = new List<object>();
            var layers = c.Textures.Layers;
            for (int k = 0; k * LayersPerStrip < layers.Count; k++)
            {
                int count = Math.Min(LayersPerStrip, layers.Count - k * LayersPerStrip);
                var px = new byte[Edge * Edge * 4 * count];
                for (int i = 0; i < count; i++) Array.Copy(layers[k * LayersPerStrip + i].Pixels, 0, px, i * Edge * Edge * 4, Edge * Edge * 4);
                string name = "tex-" + k + ".png";
                Write(c, name, Png.EncodeRgba(Edge, Edge * count, px));
                files.Add(name);
            }
            return files;
        }

        /// <summary>
        /// The layers whose palette entries the game rotates (Graphics/PaletteCycles.InGame: water,
        /// lava and the like), each with its further frames added to the set. A layer's frames are
        /// as many as the least common multiple of its cycles' lengths.
        /// </summary>
        static List<object> Animate(Ctx c)
        {
            var list = new List<object>();
            var g = c.S.Graphics;
            var cycles = PaletteCycles.InGame(c.S.IsUw2);
            int count = c.Textures.Layers.Count;
            for (int layer = 0; layer < count; layer++)
            {
                KeyValuePair<bool, int> src;
                if (!c.Textures.Source.TryGetValue(layer, out src)) continue;
                byte[] tex = src.Key ? g.WallTexture(src.Value) : g.FloorTexture(src.Value);
                int edge = src.Key ? g.WallEdge : g.FloorEdge;
                if (tex == null || edge <= 0) continue;
                var used = cycles.Where(cy => tex.Take(edge * edge).Any(i => cy.Contains(i))).ToList();
                if (used.Count == 0) continue;
                int frames = 1;
                foreach (var cy in used) frames = Lcm(frames, cy.Count);
                if (frames < 2 || frames > 64) continue;
                var ids = new List<object> { layer };
                for (int k = 1; k < frames; k++)
                {
                    var img = new RgbaImage(Edge, Edge);
                    for (int y = 0; y < Edge; y++)
                        for (int x = 0; x < Edge; x++)
                        {
                            int i = tex[(y * edge / Edge) * edge + x * edge / Edge];
                            var cy = PaletteCycles.Find(used, i);
                            if (cy != null) i = cy.SourceAfter(i, k);
                            uint p = g.Palette[i];
                            int at = (y * Edge + x) * 4;
                            img.Pixels[at] = (byte)(p >> 16); img.Pixels[at + 1] = (byte)(p >> 8); img.Pixels[at + 2] = (byte)p; img.Pixels[at + 3] = (byte)(p >> 24);
                        }
                    ids.Add(c.Textures.Add(img));
                }
                list.Add(new JLine(new JObj().Add("layer", layer).Add("frames", ids).Add("ms", (int)Math.Round(used[0].Period * 1000))));
            }
            return list;
        }

        static int Lcm(int a, int b) { int x = a, y = b; while (y != 0) { int t = x % y; x = y; y = t; } return a / x * b; }

        // ---- one level

        static JObj Level(Ctx c, LevelModel m, List<int> wanted)
        {
            var s = c.S;
            string dir = "levels/" + m.Level + "/";
            // the scene of a fresh 3D view, with the ceiling and with what the view hides by default (the readers switch those)
            var scene = LevelScene.Build(m, c.Atlas, new SceneOptions { Ceiling = true, Objects = true, Models = true, Invisible = true, TrapsAndTriggers = true });

            // the level's own layers (its walls, its 16 floor slots, the checkerboard) in the set of all levels
            var map = new int[scene.Layers.Count];
            for (int i = 0; i < map.Length; i++)
            {
                int walls = m.WallMap.Length;
                if (i < walls) map[i] = c.Textures.Add(scene.Layers[i], true, m.WallMap[i]);
                else if (i < walls + LevelGeometry.FloorLayers) map[i] = c.Textures.Add(scene.Layers[i], false, m.FloorTextureNumber(i - walls));
                else map[i] = c.Textures.Add(scene.Layers[i]);
            }
            int missing = map[map.Length - 1];
            Func<int, int> global = l => l >= 0 && l < map.Length ? map[l] : missing;

            // mesh.bin
            var mesh = scene.Mesh;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                for (int i = 0; i < mesh.TriangleCount; i++)
                {
                    int kind = mesh.TriangleKind[i], tile = mesh.TriangleTile[i], edge = mesh.TriangleEdge[i];
                    // the walls on the east and south edges and the diagonal walls of OpenNE and OpenNW tiles are built
                    // the other way round (the 3D view draws both sides): turned here, so every front faces the open space
                    var tt = m.Tiles[tile & 63, tile >> 6].Type;
                    bool turn = kind == 1 && (edge == 1 || edge == 2 || (edge == 4 && (tt == TileType.OpenNE || tt == TileType.OpenNW)));
                    foreach (int j in turn ? new[] { 0, 2, 1 } : new[] { 0, 1, 2 })
                    {
                        var v = mesh.Vertices[3 * i + j];
                        w.Write(v.X); w.Write(v.Y); w.Write(v.Z); w.Write(v.U); w.Write(v.V);
                        w.Write((ushort)global((int)v.Layer));
                        w.Write((byte)Math.Max(0, Math.Min(255, (int)Math.Round(v.Shade * 255))));
                        w.Write((byte)kind);
                    }
                }
                for (int i = 0; i < mesh.TriangleCount; i++) w.Write((ushort)mesh.TriangleTile[i]);
                w.Flush();
                Write(c, dir + "mesh.bin", ms.ToArray());
            }

            // models.bin
            var models = scene.Models;
            var modelMap = models.Layers.Select(l => c.Textures.Add(l)).ToArray();
            // a picture smaller than its layer (the gravestone's 64 x 48, some doors) has see-through rows or
            // columns around it: each textured face is mapped onto the picture itself, not the whole layer
            var modelRect = models.Layers.Select(OpaqueRect).ToArray();
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                foreach (var v in models.Vertices)
                {
                    int layer = (int)Math.Round(v.Layer), obj = (int)Math.Round(v.Object);
                    float u = v.U, vv = v.V;
                    if (layer >= 0 && layer < modelRect.Length)
                    {
                        var r = modelRect[layer];
                        u = (r[0] + u * r[2]) / Edge; vv = (r[1] + vv * r[3]) / Edge;
                    }
                    w.Write(v.Position.X); w.Write(v.Position.Y); w.Write(v.Position.Z); w.Write(u); w.Write(vv);
                    w.Write((ushort)(layer >= 0 && layer < modelMap.Length ? modelMap[layer] : 0xFFFF));
                    w.Write((ushort)(To(v.R, 31) << 11 | To(v.G, 63) << 5 | To(v.B, 31)));
                    w.Write((ushort)obj);
                    w.Write((ushort)(obj >= 0 && obj < m.Objects.Length && m.Objects[obj].Invisible ? 1 : 0));
                }
                w.Flush();
                Write(c, dir + "models.bin", ms.ToArray());
            }

            // sprites.bin
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                foreach (var sp in scene.Sprites)
                {
                    var o = m.Objects[sp.Object];
                    w.Write(sp.Base.X); w.Write(sp.Base.Y); w.Write(sp.Base.Z); w.Write(sp.Width); w.Write(sp.Height);
                    w.Write((byte)0);
                    w.Write((byte)Math.Max(0, Math.Min(255, (int)Math.Round(sp.Alpha * 255))));
                    w.Write((ushort)sp.Rect.X); w.Write((ushort)sp.Rect.Y); w.Write((ushort)sp.Rect.W); w.Write((ushort)sp.Rect.H);
                    w.Write((ushort)sp.Object);
                    w.Write((byte)((o.Invisible ? 1 : 0) | (o.IsTrapOrTrigger ? 2 : 0) | (o.IsCritter ? 4 : 0)));
                    w.Write((byte)0);
                    // the fields are 34 bytes: two more, so that every record's floats start on a multiple of 4
                    w.Write((ushort)0);
                }
                w.Flush();
                Write(c, dir + "sprites.bin", ms.ToArray());
            }

            // tiles.bin
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                for (int y = 0; y < 64; y++)
                    for (int x = 0; x < 64; x++)
                    {
                        var t = m.Tiles[x, y];
                        w.Write((byte)t.Type);
                        w.Write((byte)t.Height);
                        w.Write((ushort)global(m.WallMap.Length + t.FloorIndex));
                        w.Write((ushort)global(t.WallIndex < m.WallMap.Length ? t.WallIndex : -1));
                        w.Write((byte)((t.DoorBit ? 1 : 0) | (t.FirstObject != 0 ? 2 : 0) | (t.NoMagic ? 4 : 0) | (t.Light != 0 ? 8 : 0)));
                        w.Write((byte)0);
                    }
                w.Flush();
                Write(c, dir + "tiles.bin", ms.ToArray());
            }

            int objects;
            Write(c, dir + "objects.json", Utf8.GetBytes(ArxJson.Write(Objects(c, m, wanted, out objects))));
            Write(c, dir + "map.png", MapPicture.Png(m, 16));

            int min = c.Light.MinimumLight(m.Level);
            var e = new JObj()
                .Add("id", m.Level).Add("name", s.Profile.LevelName(m.Level))
                .Add("realm", s.IsUw2 ? s.Profile.WorldName(s.Profile.WorldOf(m.Level)) : null)
                .Add("vertices", mesh.TriangleCount * 3).Add("triangles", mesh.TriangleCount)
                .Add("modelVertices", models.Vertices.Count).Add("sprites", scene.Sprites.Count).Add("objects", objects)
                .Add("light", min >= 0 ? (object)min : null).Add("minLight", min);
            var st = s.NewGameStart;
            if (st != null && st.Level == m.Level)
            {
                int tx = (int)Math.Floor(st.X), ty = (int)Math.Floor(st.Y);
                double h = tx >= 0 && ty >= 0 && tx < 64 && ty < 64 ? m.FloorAt(tx, ty, st.X - tx, st.Y - ty) : 0;
                e.Add("start", new JObj().Add("x", st.X).Add("y", h).Add("z", st.Y).Add("heading", st.FacingDegrees));
            }
            return e;
        }

        static int To(float f, int max) { return Math.Max(0, Math.Min(max, (int)Math.Round(f * max))); }

        /// <summary>The rectangle (x, y, w, h in pixels) of a layer that is not see-through; the whole layer when all or none of it is.</summary>
        static int[] OpaqueRect(RgbaImage img)
        {
            int x0 = img.Width, y0 = img.Height, x1 = -1, y1 = -1;
            for (int y = 0; y < img.Height; y++)
                for (int x = 0; x < img.Width; x++)
                    if (img.Pixels[(y * img.Width + x) * 4 + 3] != 0)
                    {
                        if (x < x0) x0 = x; if (x > x1) x1 = x;
                        if (y < y0) y0 = y; if (y > y1) y1 = y;
                    }
            if (x1 < 0) return new[] { 0, 0, Edge, Edge };
            // the layer is Edge pixels; scale in case a layer is ever another size
            return new[] { x0 * Edge / img.Width, y0 * Edge / img.Height, (x1 - x0 + 1) * Edge / img.Width, (y1 - y0 + 1) * Edge / img.Height };
        }

        /// <summary>
        /// The words LookAt adds for an identified object (obj/LOOK.C do_of, both games; the spell
        /// as obj/USEITEMS.C or OBJUSE.C decode_obj_spell finds it) into e: "of" the enchantment's
        /// name, "charges" when the spell object inside has charges (a UW2 potion shows 1),
        /// "cursed" for a curse (which do_of does not name), and "note" what a UW2 melee weapon's
        /// swapped Accuracy or Damage enchantment really does.
        /// </summary>
        static void Enchantment(GameSession s, LevelModel m, ObjectInfo o, JObj e)
        {
            if (o.IsTrapOrTrigger) return;
            Func<int, ObjectInfo> child = item => o.IsQuantity ? null : o.Children.Select(i => m.Objects[i]).FirstOrDefault(x => !x.Free && x.Item == item);
            bool potion = s.IsUw2 && o.Item >= 0xE1 && o.Item <= 0xE7;
            if (potion && child(0x180) != null) { e.Add("of", "Poison"); return; }
            ObjectInfo spell = null;
            if (!o.IsQuantity && o.Link > 0) spell = child(0x120);
            else if (o.IsQuantity && o.Enchanted && (o.Item >> 6) != 5) spell = o;
            if (spell == null) return;
            bool flag11 = ((spell.Record[1] >> 3) & 1) != 0;
            int link = spell.Link & 0x1FF, major, effect;
            if (flag11) { major = link >> 6; major = major == 0 ? -1 : major + 12; effect = link & 0x3F; }
            else { major = link >> 4; effect = link & 0xF; }
            if (major == 9) { e.Add("cursed", true); return; }
            int minor = (o.Item >> 4) & 3, nameIndex;
            if (major == 12) nameIndex = 0x1C0 + (minor > 1 ? 0x10 : 0) + effect;
            else if (flag11 && major <= 0) nameIndex = 0x100 + effect;
            else nameIndex = effect + (major << 4);
            string name = s.Strings.Get(6, nameIndex);
            e.Add("of", string.IsNullOrWhiteSpace(name) ? "UNNAMED" : name.Trim());
            if (!o.IsQuantity && spell != o && flag11)
                e.Add("charges", potion && spell.Quality > 0 ? 1 : spell.Quality);
            // melee weapons only (major 0, minor 0): combat/COMBAT.C DoPlayerWeapon is where the halves are swapped
            if (s.IsUw2 && major == 12 && (o.Item >> 6) == 0 && minor == 0 && effect < 8)
                e.Add("note", EnchantmentEffects.Describe(GameKind.UW2, nameIndex));
        }

        // ---- objects.json

        static int Flags(ObjectInfo o) { return ((o.Record[0] | o.Record[1] << 8) >> 9) & 15; }

        /// <summary>The name as the game says it, with its article ("a_goblin&amp;goblins" gives "a goblin"); a stack as its count and plural name.</summary>
        static string Named(GameSession s, ObjectInfo o)
        {
            string raw = s.Names.Raw(o.Item);
            if (string.IsNullOrEmpty(raw)) return s.Names.Get(o.Item);
            int amp = raw.IndexOf('&');
            string one = (amp >= 0 ? raw.Substring(0, amp) : raw).Replace('_', ' ').Trim();
            string many = amp >= 0 ? raw.Substring(amp + 1).Replace('_', ' ').Trim() : "";
            bool stack = o.IsQuantity && o.Link > 1 && o.Link < 0x200 && !o.IsCritter && !o.IsTrapOrTrigger && o.Item < 0x140;
            if (stack && many.Length > 0) return o.Link + " " + many;
            return one.Length == 0 ? s.Names.Get(o.Item) : one;
        }

        static bool IsContent(ObjectInfo o) { return !o.Free && o.Item != 0x10F && !o.IsTrapOrTrigger; }

        static object Content(GameSession s, LevelModel m, ObjectInfo o, int depth)
        {
            string name = Named(s, o);
            var inside = depth < 8 ? o.Children.Select(i => m.Objects[i]).Where(IsContent).ToList() : new List<ObjectInfo>();
            if (inside.Count == 0) return name;
            return new JObj().Add("name", name).Add("contents", inside.Select(x => Content(s, m, x, depth + 1)).ToList());
        }

        /// <summary>The floor's height (in tiles) at the middle of a square of a level, or null.</summary>
        static object FloorOf(Ctx c, int level, int x, int y)
        {
            LevelModel m;
            if (!c.All.TryGetValue(level, out m) || x < 0 || y < 0 || x > 63 || y > 63) return null;
            return m.FloorAt(x, y, 0.5, 0.5);
        }

        /// <summary>A teleport trap as a link, or null when it leads nowhere there is.</summary>
        static JObj Teleport(Ctx c, LevelModel m, ObjectInfo tp, List<int> wanted)
        {
            int to = tp.Z == 0 ? m.Level : tp.Z;
            if (!wanted.Contains(to) || tp.Quality > 63 || tp.Owner > 63) return null;
            var l = new JObj().Add("kind", "teleport").Add("level", to).Add("x", tp.Quality).Add("y", tp.Owner);
            object z = FloorOf(c, to, tp.Quality, tp.Owner);
            if (z != null) l.Add("z", z);
            return l;
        }

        /// <summary>
        /// What a trigger does, as far as its chain (Triggers.Chain) says: where its teleport
        /// trap leads; else the door its door trap works (the door on the square the chain runs
        /// on); else the first trap it fires. `via` lists the objects of the chain up to there.
        /// </summary>
        static JObj TriggerLink(Ctx c, LevelModel m, TrapChain ch, List<int> wanted)
        {
            var s = c.S;
            for (int k = 0; k < ch.Steps.Count; k++)
            {
                var st = ch.Steps[k];
                if (!Triggers.IsTeleport(st.Item)) continue;
                var l = Teleport(c, m, st, wanted);
                if (l == null) continue;
                return l.Add("via", ch.Steps.Take(k + 1).Select(x => (object)x.Index).ToList());
            }
            for (int k = 0; k < ch.Steps.Count; k++)
            {
                var st = ch.Steps[k];
                if (st.Item != 0x188) continue;
                var door = m.Objects.FirstOrDefault(o => !o.Free && o.OnTile && o.TileX == ch.TargetX && o.TileY == ch.TargetY && o.Item >= 0x140 && o.Item <= 0x14F);
                if (door == null) continue;
                return new JObj().Add("kind", "door").Add("object", door.Index).Add("text", Triggers.Short(s, st))
                    .Add("via", ch.Steps.Take(k + 1).Select(x => (object)x.Index).ToList());
            }
            if (ch.Steps.Count == 0) return null;
            var first = ch.Steps[0];
            return new JObj().Add("kind", "trap").Add("object", first.Index).Add("trap", s.Names.Get(first.Item)).Add("text", Triggers.Short(s, first))
                .Add("via", ch.Steps.Skip(1).Select(x => (object)x.Index).ToList());
        }

        /// <summary>The array of objects.json: an entry for each object in use at its own index, null elsewhere.</summary>
        static List<object> Objects(Ctx c, LevelModel m, List<int> wanted, out int count)
        {
            var s = c.S;
            var links = new Dictionary<int, JObj>();
            foreach (var ch in Triggers.Chains(m))
            {
                var l = TriggerLink(c, m, ch, wanted);
                if (l != null) links[ch.Trigger.Index] = l;
            }
            foreach (var o in m.Objects)
            {
                if (o.Free || links.ContainsKey(o.Index)) continue;
                if (Triggers.IsTeleport(o.Item))
                {
                    var l = Teleport(c, m, o, wanted);
                    if (l != null) links[o.Index] = l;
                }
                else if (Triggers.IsTrap(o.Item))
                {
                    var next = Triggers.LinksTo(m, o);
                    if (next != null && !next.Free && next.IsTrapOrTrigger)
                        links[o.Index] = new JObj().Add("kind", "trap").Add("object", next.Index).Add("trap", s.Names.Get(next.Item)).Add("text", Triggers.Short(s, next));
                }
            }
            // a lever, button or switch works the trigger it links to: what that trigger does goes with it
            foreach (var o in m.Objects)
            {
                if (o.Free || !Triggers.IsControl(o.Item)) continue;
                var t = Triggers.LinksTo(m, o);
                if (t == null || t.Free || !t.IsTrapOrTrigger) continue;
                var l = new JObj().Add("kind", "lever").Add("object", t.Index).Add("trigger", s.Names.Get(t.Item)).Add("text", Triggers.Short(s, t));
                JObj does;
                if (links.TryGetValue(t.Index, out does)) l.Add("does", does);
                links[o.Index] = l;
            }

            count = 0;
            var list = new List<object>(m.Objects.Length);
            foreach (var o in m.Objects)
            {
                if (o == null || o.Free) { list.Add(null); continue; }
                count++;
                var e = new JObj().Add("name", Named(s, o)).Add("item", o.Item)
                    .Add("x", o.TileX).Add("y", o.TileY).Add("fine", new List<object> { o.FineX, o.FineY })
                    .Add("z", o.Z).Add("h", o.WorldZ).Add("heading", o.Heading).Add("quality", o.Quality).Add("owner", o.Owner);
                var flags = new List<object>();
                if (o.Invisible) flags.Add("invisible");
                if (o.Enchanted) flags.Add("enchanted");
                if (o.IsTrapOrTrigger) flags.Add(Triggers.IsTrigger(o.Item) ? "trigger" : "trap");
                if (flags.Count > 0) e.Add("flags", flags);
                if (o.Parent >= 0) e.Add("in", o.Parent);
                Enchantment(s, m, o, e);
                if (o.IsTrapOrTrigger)
                {
                    string d = Triggers.Short(s, o);
                    if (!string.IsNullOrEmpty(d)) e.Add("desc", d);
                }
                var lk = o.Children.Select(i => m.Objects[i]).FirstOrDefault(x => !x.Free && x.Item == 0x10F);
                if (lk != null)
                {
                    var lo = new JObj().Add("locked", (Flags(lk) & 1) != 0);
                    if (lk.IsQuantity)
                    {
                        int number = lk.Link & 0x1FF;
                        lo.Add("number", number);
                        string key;
                        if (c.KeyNames.TryGetValue(number, out key)) lo.Add("key", key);
                    }
                    e.Add("lock", lo);
                }
                var inside = o.Children.Select(i => m.Objects[i]).Where(IsContent).ToList();
                if (inside.Count > 0) e.Add("contents", inside.Select(x => Content(s, m, x, 0)).ToList());
                if (o.IsCritter && o.IsMobile)
                {
                    var cr = new JObj().Add("name", s.Names.Get(o.Item))
                        .Add("hp", Uw1Schemas.MobileObject["HP"].Get(o.Record))
                        .Add("attitude", AttitudeNames[Uw1Schemas.MobileObject["Attitude"].Get(o.Record) & 3]);
                    int whoami = o.Record.Length > 0x1A ? o.Record[0x1A] : 0;
                    if (whoami > 0) cr.Add("whoami", whoami);
                    string talks = ObjectTexts.NpcName(s, o);
                    if (talks != null) cr.Add("talksAs", talks);
                    e.Add("critter", cr);
                }
                string text = ObjectTexts.TextOf(s, o);
                if (!string.IsNullOrEmpty(text)) e.Add("text", text);
                JObj link;
                if (links.TryGetValue(o.Index, out link)) e.Add("link", link);
                list.Add(new JLine(e));
            }
            return list;
        }

        // ---- light.json

        static JObj LightDocument(Ctx c, List<int> wanted)
        {
            var g = c.Light;
            var shades = new List<object>();
            for (int level = 0; level < 8; level++)
            {
                var row = new List<object>();
                // one past the longest range (7 squares), so the last entry of every row is 15: not drawn
                for (int d = 0; d <= 8; d++) row.Add(g.ShadeAt(level, d));
                shades.Add(new JLine(row));
            }
            var min = new JObj();
            foreach (int n in wanted)
            {
                int v = g.MinimumLight(n);
                if (v >= 0) min.Add(n.ToString(CultureInfo.InvariantCulture), v);
            }
            return new JObj()
                .Add("brightness", new JLine(g.Factors.Select(f => (object)Math.Round(f, 4)).ToList()))
                .Add("mono", new JLine(g.MonoFactors.Select(f => (object)Math.Round(f, 4)).ToList()))
                .Add("monoAtLevel", 5)
                .Add("shades", shades)
                .Add("range", new JLine(g.Rows.Select(r => (object)r.Range).ToList()))
                .Add("names", GameLight.LevelNames.Cast<object>().ToList())
                .Add("levelLight", min);
        }
    }
}
