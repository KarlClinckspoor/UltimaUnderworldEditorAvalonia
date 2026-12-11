using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Underworld.Mods;

namespace UwModManager.Core;

/// <summary>What an Underworld Revisited build says about itself in its features.json (Revisited's Docs/MOD-TOOLS.md).</summary>
public sealed class RevisitedFeatures
{
    public int FeaturesFormat { get; set; }
    public string Version { get; set; } = "";
    public List<string> Games { get; set; } = new();
    /// <summary>Games the build runs but has not completed (the second game, in beta).</summary>
    public List<string> Preview { get; set; } = new();
    /// <summary>The .uwmod formats it applies ("format" in a package's mod.json).</summary>
    public List<int> UwmodFormats { get; set; } = new();
    /// <summary>The games it applies .uwmod packages to.</summary>
    public List<string> UwmodGames { get; set; } = new();
    /// <summary>The argument that points one start at another Mods folder ("-mods"), or null.</summary>
    public string? FolderArgument { get; set; }
}

/// <summary>
/// Underworld Revisited (PQMarine's Unity reimplementation, github.com/PQMarine/UnderworldRevisited),
/// as its Docs/MOD-TOOLS.md describes it to tool makers (checked against its source at 0.31.2):
/// - the build says what it can do in features.json beside UR.exe or UR.x86_64;
/// - mods lie in the Mods folder of its user folder; a .uwmod there is applied by the game itself,
///   in memory, to its own extracted copy of the originals, and no game file is ever written;
/// - every mod in the folder is on unless Mods/order.json names it in "disabled"; the game's
///   settings.json holds nothing about mods (there is no EnabledMods);
/// - order.json is read at each start or load, so writing it while the game runs is safe.
/// So using a mod is: copy its package into Mods (as uwmm-ID@VERSION.uwmod, so the manager knows
/// its own files), take the manager's other packages out, and make sure the id is not in
/// "disabled". The original game: take the manager's packages out. Mods the player put there by
/// hand, and every other entry of order.json, are left as they are.
/// </summary>
public static class RevisitedGame
{
    public const string FeaturesFile = "features.json";
    public const string OrderFile = "order.json";
    /// <summary>The start of the file names the manager gives its packages in the Mods folder.</summary>
    public const string Prefix = "uwmm-";
    /// <summary>The editor package format these packages are (ModPackage.Format), which a build must list in uwmod.formats.</summary>
    public const int PackageFormat = ModPackage.Format;

    static readonly string[] ExeNames = { "UR.exe", "UR.x86_64" };

    /// <summary>The program in a folder (UR.exe, or UR.x86_64 on Linux, with UR_Data beside it), or null.</summary>
    public static string? FindExe(string folder)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return null;
        if (GameDir.FindDir(folder, "UR_Data") == null) return null;
        foreach (string name in ExeNames)
        {
            string? f = Directory.EnumerateFiles(folder).FirstOrDefault(p => string.Equals(Path.GetFileName(p), name, StringComparison.OrdinalIgnoreCase));
            if (f != null) return f;
        }
        return null;
    }

    /// <summary>Whether a folder holds Underworld Revisited.</summary>
    public static bool Detect(string folder) => FindExe(folder) != null;

    /// <summary>features.json beside the program, or null (a build older than the first release after 0.20.2, or a file that cannot be read).</summary>
    public static RevisitedFeatures? ReadFeatures(string folder)
    {
        string? path = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder).FirstOrDefault(p => string.Equals(Path.GetFileName(p), FeaturesFile, StringComparison.OrdinalIgnoreCase))
            : null;
        if (path == null) return null;
        try { return ParseFeatures(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The fields the manager uses from features.json's text, or null when it is not such a file.</summary>
    public static RevisitedFeatures? ParseFeatures(string text)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(text); }
        catch (JsonException) { return null; }
        if (root is not JsonObject o) return null;
        var f = new RevisitedFeatures
        {
            FeaturesFormat = Int(o["featuresFormat"]) ?? 0,
            Version = Str(o["version"]) ?? "",
            Games = Strings(o["games"]),
            Preview = Strings(o["preview"]),
        };
        if (o["uwmod"] is JsonObject u)
        {
            f.UwmodFormats = (u["formats"] as JsonArray ?? new JsonArray()).Select(Int).Where(i => i != null).Select(i => i!.Value).ToList();
            f.UwmodGames = Strings(u["games"]);
        }
        if (o["mods"] is JsonObject m) f.FolderArgument = Str(m["folderArgument"]);
        return f;
    }

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    static int? Int(JsonNode? n) => n is JsonValue v && v.TryGetValue(out int i) ? i : null;
    static List<string> Strings(JsonNode? n) => n is JsonArray a ? a.Select(Str).Where(s => s != null).Select(s => s!).ToList() : new List<string>();

    /// <summary>
    /// The user folder a build uses: UserData beside the program when a file portable.txt or a
    /// folder UserData lies there; else Unity's folder for the platform (Windows:
    /// %USERPROFILE%\AppData\LocalLow\Underworld Revisited\Underworld Revisited; Linux:
    /// ~/.config/unity3d/Underworld Revisited/Underworld Revisited). A build started with
    /// -portable also uses UserData: add the game with that folder chosen.
    /// </summary>
    public static string UserFolder(string programFolder)
    {
        string portable = Path.Combine(programFolder, "UserData");
        if (Directory.Exists(portable) || File.Exists(Path.Combine(programFolder, "portable.txt"))) return portable;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
            return Path.Combine(home, "AppData", "LocalLow", "Underworld Revisited", "Underworld Revisited");
        return Path.Combine(home, ".config", "unity3d", "Underworld Revisited", "Underworld Revisited");
    }

    /// <summary>Whether the user folder is the portable one beside the program.</summary>
    public static bool IsPortable(Target t) =>
        t.RevisitedUserFolder != null && Manager.SamePath(t.RevisitedUserFolder, Path.Combine(t.Folder, "UserData"));

    public static string ModsFolder(Target t) => Path.Combine(t.RevisitedUserFolder ?? UserFolder(t.Folder), "Mods");

    /// <summary>The game files Revisited extracted from the player's GOG or Steam image (GameData/UW1 or UW2 in the user folder), or null before its first start.</summary>
    public static string? ExtractedGame(Target t)
    {
        string d = Path.Combine(t.RevisitedUserFolder ?? UserFolder(t.Folder), "GameData", t.Game == "uw2" ? "UW2" : "UW1");
        return Directory.Exists(d) ? d : null;
    }

    /// <summary>The manager's packages in the Mods folder (top level only: it puts them nowhere else).</summary>
    public static List<string> OwnPackages(Target t)
    {
        string mods = ModsFolder(t);
        if (!Directory.Exists(mods)) return new List<string>();
        return Directory.EnumerateFiles(mods)
            .Where(p => Path.GetFileName(p).StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
                     && p.EndsWith(ModPackage.Extension, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The file name the manager gives a package in the Mods folder.</summary>
    public static string FileNameFor(ModPackage m)
    {
        string s = Prefix + m.Id + "@" + m.Version;
        foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '-');
        return s + ModPackage.Extension;
    }

    /// <summary>
    /// Switches the game to a mod (or, with null, to the original game): the manager's packages of
    /// this game out of the Mods folder, the new one in, and its id taken out of order.json's
    /// "disabled" (the player may have switched it off in the game's Mods window). Returns the
    /// package's path in the Mods folder, or null.
    /// </summary>
    public static string? Use(Target t, LibraryEntry? mod)
    {
        string mods = ModsFolder(t);
        string? keep = mod == null ? null : Path.Combine(mods, FileNameFor(mod.Package));
        if (mod != null)
        {
            Files.WriteAtomic(keep!, File.ReadAllBytes(mod.Path));
            Enable(mods, mod.Package.Id);
        }
        foreach (string p in OwnPackages(t))
            if (keep == null || !Manager.SamePath(p, keep)) File.Delete(p);
        t.ActiveMod = mod?.Key;
        t.Written.Clear();
        if (keep != null) t.Written[Path.GetFileName(keep)] = Files.Sha(File.ReadAllBytes(keep));
        return keep;
    }

    /// <summary>
    /// Takes an id out of order.json's "disabled", keeping every other key and entry as it was (the
    /// game's Mods window keeps ids it does not know; a tool should too). No file, or no such id:
    /// nothing is written. A file that cannot be read as JSON is left alone (the game ignores it,
    /// so every mod is on).
    /// </summary>
    public static void Enable(string modsFolder, string id)
    {
        string path = Path.Combine(modsFolder, OrderFile);
        if (!File.Exists(path)) return;
        JsonNode? root;
        try { root = JsonNode.Parse(File.ReadAllText(path)); }
        catch (JsonException) { return; }
        if (root is not JsonObject o || o["disabled"] is not JsonArray disabled) return;
        var off = disabled.Where(n => Str(n) == id).ToList();
        if (off.Count == 0) return;
        foreach (var n in off) disabled.Remove(n);
        string text = o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        Files.WriteAtomic(path, new UTF8Encoding(false).GetBytes(text));
    }

    /// <summary>Why a mod cannot be used in this build, or empty.</summary>
    public static List<string> Problems(Target t, ModPackage m)
    {
        var r = new List<string>();
        var f = t.RevisitedFeatures;
        if (f == null) return r;      // an older build says nothing; Notes says so
        if (!f.UwmodFormats.Contains(PackageFormat))
            r.Add($"Underworld Revisited {f.Version} does not apply editor packages of format {PackageFormat}");
        else if (!f.UwmodGames.Contains(m.GameId))
            r.Add($"Underworld Revisited {f.Version} does not apply editor packages to {m.GameName}");
        return r;
    }

    /// <summary>Things to know before using a mod here that do not stop it.</summary>
    public static List<string> Notes(Target t, ModPackage m)
    {
        var r = new List<string>();
        var f = t.RevisitedFeatures;
        if (f == null)
            r.Add("This Underworld Revisited build has no features.json, so it is older than the first release after 0.20.2. Releases from 0.19.0 on apply .uwmod packages; older ones keep the package in the Mods folder but do not apply it.");
        else if (f.Preview.Contains(m.GameId))
            r.Add($"{m.GameName} is still a preview in Underworld Revisited {f.Version}.");
        if (m.Files.Any(x => x.Path == ExeIdentity.ExeName(m.Game)))
            r.Add("Underworld Revisited reads only the start square and the 3D models from the executable, so other changes to the executable do nothing there.");
        if (ExtractedGame(t) == null)
            r.Add("Underworld Revisited has not extracted the game yet (start it once): until then the manager cannot check the mod against your copy. The game checks it itself and refuses a package made from other files.");
        r.Add("Saved games are shared with the DOS game and between mods (they are in the game's own UNDEROM folder); Revisited notes in each save which packages it was made with.");
        return r;
    }

    /// <summary>The game files to check a mod's originals against: Revisited's extracted copy, when there is one.</summary>
    public static Func<string, byte[]?>? Originals(Target t)
    {
        string? d = ExtractedGame(t);
        if (d == null) return null;
        var dir = new GameDir(d, t.GameKind);
        return rel => dir.Read(rel);
    }

    /// <summary>How the game is started: its program, from its folder, with the player's own arguments after -portable when the user folder is the portable one.</summary>
    public static ProcessStartInfo Launch(Target t)
    {
        string exe = t.PortExe ?? FindExe(t.Folder) ?? throw new InvalidOperationException(t.Folder + " holds no UR.exe or UR.x86_64");
        var psi = new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false };
        if (IsPortable(t)) psi.ArgumentList.Add("-portable");
        foreach (string a in Launcher.SplitArguments(t.ExtraArguments)) psi.ArgumentList.Add(a);
        return psi;
    }
}
