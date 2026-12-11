using System.Text.Json;
using System.Text.Json.Serialization;

namespace UwModManager.Core;

public enum TargetKind
{
    /// <summary>The DOS game in its folder, run in DOSBox; mods are written in place, originals kept in the vault.</summary>
    Dos,
    /// <summary>Underworld Exhumed's port (uw1port / uw2port); mods go into a home folder of their own.</summary>
    Exhumed,
    /// <summary>Underworld Revisited (UR.exe / UR.x86_64); the package goes into its Mods folder and the game applies it itself.</summary>
    Revisited,
}

/// <summary>A game the manager installs mods into.</summary>
public sealed class Target
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    /// <summary>"uw1" or "uw2".</summary>
    public string Game { get; set; } = "uw1";
    public TargetKind Kind { get; set; }
    /// <summary>DOS: the game folder (UW.EXE / UW2.EXE, DATA...). Exhumed: the game folder it reads.
    /// Revisited: the folder of its program (UR.exe or UR.x86_64, with UR_Data).</summary>
    public string Folder { get; set; } = "";
    /// <summary>Exhumed: the port's program. Revisited: UR.exe or UR.x86_64.</summary>
    public string? PortExe { get; set; }
    /// <summary>Revisited: its user folder (settings, the extracted game, Mods): Unity's folder, or UserData beside the program when portable.</summary>
    public string? RevisitedUserFolder { get; set; }
    /// <summary>Revisited: what its features.json said when last read (null: no such file, a build older than the first release after 0.20.2).</summary>
    public RevisitedFeatures? RevisitedFeatures { get; set; }

    /// <summary>DOS, from GOG's 2025 release: the install, which plays from its CD image
    /// (game.gog) and is never changed. <see cref="Folder"/> is then the manager's own copy of the
    /// game, taken out of the image, which the mods are written into and DOSBox plays.</summary>
    public string? GogInstall { get; set; }
    /// <summary>The image the copy came from, and its SHA-256 then.</summary>
    public string? GogImage { get; set; }
    public string? GogImageSha { get; set; }

    /// <summary>The mod in use ("id@version"), or null for the original game. One at a time.</summary>
    public string? ActiveMod { get; set; }
    /// <summary>DOS: run with UltimaHacks' changes to the executable (built from the original).</summary>
    public bool UltimaHacks { get; set; }
    /// <summary>Exhumed: the enhancements last seen in or set on the current home (whose settings file
    /// holds the real ones: the game's settings menu changes them); a new home starts with these.</summary>
    public List<string> Enhancements { get; set; } = new();
    /// <summary>More arguments for DOSBox or the port, on one line as typed in a shell (after the manager's own).</summary>
    public string ExtraArguments { get; set; } = "";
    /// <summary>A settings file of the player's. DOS: a DOSBox .conf read after the others, so its
    /// settings win. Exhumed: key=value lines copied into the home's settings file at each start.</summary>
    public string ExtraConfig { get; set; } = "";

    /// <summary>DOS: the hash of every game file when the manager took the folder over (the originals, kept in the vault).</summary>
    public Dictionary<string, string> Baseline { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Files the manager wrote (DOS: in the folder; Exhumed: in the mod's home; Revisited: its package in the Mods folder), by hash.</summary>
    public Dictionary<string, string> Written { get; set; } = new(StringComparer.Ordinal);
    /// <summary>DOS: files that are not originals (added after the take-over) which a mod overwrote,
    /// by the hash of what was there (kept in the vault): the original game puts them back.</summary>
    public Dictionary<string, string> Displaced { get; set; } = new(StringComparer.Ordinal);
    /// <summary>DOS: changes made outside the manager that it overwrote when told to (kept in the vault).</summary>
    public List<OverwrittenFile> Overwritten { get; set; } = new();
    /// <summary>DOS: the stamp of the last change the manager finished (matched against an interrupted journal).</summary>
    public string? LastChange { get; set; }
    /// <summary>Exhumed: the home folder Written refers to.</summary>
    public string? WrittenHome { get; set; }
    /// <summary>Exhumed: what --features reported (null: not asked yet, or an old build without it).</summary>
    public PortFeatures? Features { get; set; }

    [JsonIgnore] public UltimateEditor.Games.GameKind GameKind => Game == "uw2" ? UltimateEditor.Games.GameKind.UW2 : UltimateEditor.Games.GameKind.UW1;
    /// <summary>A copy of a GOG install's game that the manager made and keeps in its own folder.</summary>
    [JsonIgnore] public bool IsGogCopy => Kind == TargetKind.Dos && !string.IsNullOrEmpty(GogInstall);
    [JsonIgnore] public string ExeName => Game == "uw2" ? "UW2.EXE" : "UW.EXE";
}

public sealed class OverwrittenFile
{
    public string File { get; set; } = "";
    public string Sha { get; set; } = "";
    public DateTime When { get; set; }
}

/// <summary>What an Exhumed build says it can do (docs/MODDING.md of the fork, --features).</summary>
public sealed class PortFeatures
{
    public bool StartSquare { get; set; }
    public bool DataOverlay { get; set; }
    /// <summary>The executable's file ranges --exe-patch can change, [start, end).</summary>
    public List<long[]> ExePatchRanges { get; set; } = new();
    public List<string> Enhancements { get; set; } = new();
    public bool ExePatch => ExePatchRanges.Count > 0;
}

public sealed class Settings
{
    /// <summary>DOSBox's program; empty: GOG's in the game folder, else dosbox on the PATH.</summary>
    public string DosBox { get; set; } = "";
    /// <summary>The editor's colour scheme: "Light" (the default) or "Dark".</summary>
    public string Theme { get; set; } = "Light";
    /// <summary>The editor's layout: "Compact" (the default, classic, with borders) or "Comfortable".</summary>
    public string Layout { get; set; } = "Compact";
}

public sealed class ManagerState
{
    public int Format { get; set; } = 1;
    public List<Target> Targets { get; set; } = new();
    public Settings Settings { get; set; } = new();

    public Target? Find(string idOrName) =>
        Targets.FirstOrDefault(t => t.Id == idOrName) ?? Targets.FirstOrDefault(t => string.Equals(t.Name, idOrName, StringComparison.OrdinalIgnoreCase));

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static ManagerState Load(string path)
    {
        if (!File.Exists(path)) return new ManagerState();
        return JsonSerializer.Deserialize<ManagerState>(File.ReadAllText(path), Json) ?? new ManagerState();
    }

    public void Save(string path) => Files.WriteAtomic(path, System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this, Json)));
}
