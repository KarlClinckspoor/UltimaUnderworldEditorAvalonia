using System.Diagnostics;
using System.Text.Json;
using UltimateEditor.Games;
using Underworld.Mods;

namespace UwModManager.Core;

/// <summary>
/// The manager's operations, for the program and the command line: the targets (DOS folders and
/// Exhumed builds), the library, using a mod (one at a time per target), backing saved games up,
/// capturing changes as a mod, and starting the game. Every change of a DOS folder goes through a journal,
/// so an interrupted change is finished at the next start.
/// </summary>
public sealed class Manager
{
    public AppPaths Paths { get; }
    public ManagerState State { get; }
    public Vault Vault { get; }
    public Library Library { get; }

    public Manager(string? root = null)
    {
        Paths = new AppPaths(root);
        State = ManagerState.Load(Paths.StateFile);
        Vault = new Vault(Paths.Vault);
        Library = new Library(Paths.Library);
    }

    public void Save() => State.Save(Paths.StateFile);

    // ---- targets

    /// <summary>Takes over a DOS game folder: its files' originals into the vault.</summary>
    /// <remarks>A folder the manager took over before says so (DosGame.MarkerName): its
    /// originals and the mod in place come from there, provided this manager's vault has them;
    /// <paramref name="asItIs"/> takes the folder's files as the originals regardless.</remarks>
    public Target AddDos(string folder, string? name = null, bool asItIs = false)
    {
        folder = Path.GetFullPath(folder);
        var game = DosGame.Detect(folder) ?? throw new InvalidOperationException(folder + " holds neither UW.EXE nor UW2.EXE with a DATA folder");
        if (State.Targets.Any(t => t.Kind == TargetKind.Dos && SamePath(t.Folder, folder)))
            throw new InvalidOperationException("the manager already has " + folder);
        var t = new Target { Kind = TargetKind.Dos, Folder = folder, Game = game == GameKind.UW2 ? "uw2" : "uw1" };
        t.Name = name ?? (game == GameKind.UW2 ? "Ultima Underworld II (DOS)" : "Ultima Underworld (DOS)");
        var marker = asItIs ? null : DosGame.ReadMarker(folder);
        if (marker != null && marker.Game == t.Game)
        {
            var same = State.Targets.FirstOrDefault(x => x.Kind == TargetKind.Dos && x.Id == marker.Id);
            if (same != null) throw new InvalidOperationException("the manager already has this folder, as " + same.Name + " (" + same.Folder + ")");
            string? foreign = ForeignMarker(folder);
            if (foreign != null) throw new InvalidOperationException(foreign);
            t.Id = marker.Id;
            t.Baseline = new Dictionary<string, string>(marker.Baseline, StringComparer.Ordinal);
            t.Written = new Dictionary<string, string>(marker.Written, StringComparer.Ordinal);
            t.Displaced = new Dictionary<string, string>(marker.Displaced, StringComparer.Ordinal);
            t.ActiveMod = marker.ActiveMod;
            t.UltimaHacks = marker.UltimaHacks;
        }
        else
        {
            DosGame.Adopt(t, Vault);
            DosGame.WriteMarker(t);
        }
        State.Targets.Add(t);
        Save();
        return t;
    }

    // ---- GOG's 2025 release: the game is on a CD image (game.gog), copied out into the manager's folder

    /// <summary>Whether a folder is a GOG install that plays from game.gog, without the game's files beside it.</summary>
    public static bool IsGogImageInstall(string folder) =>
        Directory.Exists(folder) && DosGame.Detect(folder) == null && Underworld.Mods.GogImage.Find(folder) != null;

    /// <summary>
    /// Adds a game of a GOG install that plays from its CD image (game.gog): the image's hash is
    /// checked (an image the manager does not know is refused unless <paramref name="unknownImage"/>),
    /// the game is copied out of it into the manager's own folder (with the install's UNDEROM1 or
    /// UNDEROM2 files, its sound setup), and that copy becomes a DOS target like any other. The
    /// install itself is never written to: GOG's launcher still plays the original game from the
    /// image, and the mods play through the manager. <paramref name="game"/>: which of the two
    /// games on the image, else the one the install is for.
    /// </summary>
    public Target AddGog(string install, GameKind? game = null, string? name = null, bool unknownImage = false, Action<string>? step = null)
    {
        install = Path.GetFullPath(install);
        string image = Underworld.Mods.GogImage.Find(install) ?? throw new InvalidOperationException(install + " holds no " + Underworld.Mods.GogImage.FileName + " or " + Underworld.Mods.GogImage.SteamFileName);
        step?.Invoke("Checking " + Path.GetFileName(image) + "…");
        string sha = Underworld.Mods.GogImage.Sha256(image);
        if (Underworld.Mods.GogImage.Release(sha) == null && !unknownImage) throw new UnknownImageException(image, sha);
        var g = game ?? Underworld.Mods.GogImage.GameOfInstall(install)
            ?? throw new InvalidOperationException("the install does not say which game it is: choose Ultima Underworld or Ultima Underworld II (--game uw1|uw2)");
        string gameId = g == GameKind.UW2 ? "uw2" : "uw1";
        var same = State.Targets.FirstOrDefault(t => t.IsGogCopy && t.Game == gameId && SamePath(t.GogInstall!, install));
        if (same != null) throw new InvalidOperationException("the manager already has this game of " + install + ", as " + same.Name);
        if (!Underworld.Mods.GogImage.Games(image).Contains(g)) throw new InvalidDataException(image + " does not hold " + (g == GameKind.UW2 ? "Ultima Underworld II" : "Ultima Underworld"));
        var t = new Target { Kind = TargetKind.Dos, Game = gameId, GogInstall = install, GogImage = image, GogImageSha = sha };
        t.Name = name ?? (g == GameKind.UW2 ? "Ultima Underworld II (GOG)" : "Ultima Underworld (GOG)");
        t.Folder = Path.Combine(Paths.Games, t.Id);
        step?.Invoke("Copying the game out of " + Path.GetFileName(image) + "…");
        Underworld.Mods.GogImage.Extract(image, g, t.Folder, install);
        try
        {
            step?.Invoke("Keeping the originals in the vault…");
            DosGame.Adopt(t, Vault);
            DosGame.WriteMarker(t);
        }
        catch
        {
            try { Directory.Delete(t.Folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        State.Targets.Add(t);
        Save();
        return t;
    }

    /// <summary>Whether a GOG copy's game.gog is still the one it was made from (null: nothing to compare).</summary>
    public static bool? ImageUnchanged(Target t)
    {
        if (!t.IsGogCopy || string.IsNullOrEmpty(t.GogImage) || string.IsNullOrEmpty(t.GogImageSha) || !File.Exists(t.GogImage)) return null;
        return Underworld.Mods.GogImage.Sha256(t.GogImage) == t.GogImageSha;
    }

    /// <summary>Why a folder's marker cannot be used (it was taken over by a manager whose vault
    /// this one does not have), or null.</summary>
    public string? ForeignMarker(string folder)
    {
        var marker = DosGame.ReadMarker(Path.GetFullPath(folder));
        if (marker == null) return null;
        bool missing = marker.Baseline.Values.Concat(marker.Displaced.Values).Any(sha => !Vault.Has(sha));
        if (!missing) return null;
        return "A mod manager took this folder over before, and this one does not have its originals (they are in another manager folder, or in one that was lost)" +
            (marker.Written.Count > 0 ? ". The folder has a mod in place (" + (marker.ActiveMod ?? "?") + ")" : "") +
            ". Use the manager folder the game was added with (UWMM_HOME), or use the folder's files as they are now as the originals.";
    }

    /// <summary>Adds an Exhumed build. The game folder is the one given, else the one the player's
    /// own home remembers (data= in its settings).</summary>
    public Target AddExhumed(string portExe, string? folder = null, string? name = null)
    {
        portExe = Path.GetFullPath(portExe);
        string game = Path.GetFileName(portExe).ToLowerInvariant().Contains("uw2") ? "uw2" : "uw1";
        if (folder == null)
        {
            string cfg = Path.Combine(ExhumedGame.NormalHome(game), ExhumedGame.ConfigName(game));
            if (File.Exists(cfg)) folder = File.ReadAllLines(cfg).Where(l => l.StartsWith("data=")).Select(l => l[5..]).LastOrDefault();
            if (folder == null) throw new InvalidOperationException("the port's own settings do not name a game folder: choose one (--data on the command line)");
        }
        folder = Path.GetFullPath(folder);
        // a GOG install that plays from game.gog has no game files: Exhumed reads the manager's copy of it
        if (IsGogImageInstall(folder))
        {
            var copy = State.Targets.FirstOrDefault(d => d.IsGogCopy && d.Game == game && SamePath(d.GogInstall!, folder));
            if (copy == null) throw new InvalidOperationException(folder + " plays the game from GOG's image (game.gog). Add " + (game == "uw2" ? "Ultima Underworld II" : "Ultima Underworld") + " of it as a DOS game first: the manager copies the game out of the image, and Exhumed reads that copy.");
            folder = copy.Folder;
        }
        var kind = DosGame.Detect(folder);
        if (kind != null) game = kind == GameKind.UW2 ? "uw2" : "uw1";
        var t = new Target { Kind = TargetKind.Exhumed, Folder = folder, PortExe = portExe, Game = game };
        t.Name = name ?? (game == "uw2" ? "Ultima Underworld II (Exhumed)" : "Ultima Underworld (Exhumed)");
        t.Features = ExhumedGame.Probe(portExe);
        State.Targets.Add(t);
        Save();
        return t;
    }

    /// <summary>
    /// Adds Underworld Revisited: the folder of UR.exe or UR.x86_64 (with UR_Data). Its user folder
    /// is the portable UserData beside it, or Unity's folder for the platform, unless one is given.
    /// Nothing is written: a mod is only put into the user folder's Mods when it is used.
    /// </summary>
    public Target AddRevisited(string folder, string game = "uw1", string? userFolder = null, string? name = null)
    {
        folder = Path.GetFullPath(folder);
        if (game is not ("uw1" or "uw2")) throw new ArgumentException("the game is uw1 or uw2");
        string exe = RevisitedGame.FindExe(folder) ?? throw new InvalidOperationException(folder + " holds no UR.exe or UR.x86_64 with a UR_Data folder: choose the folder Underworld Revisited was unpacked into");
        var same = State.Targets.FirstOrDefault(t => t.Kind == TargetKind.Revisited && t.Game == game && SamePath(t.Folder, folder));
        if (same != null) throw new InvalidOperationException("the manager already has this game of " + folder + ", as " + same.Name);
        var t = new Target
        {
            Kind = TargetKind.Revisited, Folder = folder, PortExe = exe, Game = game,
            RevisitedUserFolder = Path.GetFullPath(userFolder ?? RevisitedGame.UserFolder(folder)),
            RevisitedFeatures = RevisitedGame.ReadFeatures(folder),
        };
        t.Name = name ?? (game == "uw2" ? "Ultima Underworld II (Revisited)" : "Ultima Underworld (Revisited)");
        // a package the manager put there before (another manager folder, or a target forgotten) counts as the one in use
        var own = RevisitedGame.OwnPackages(t);
        if (own.Count == 1)
        {
            try
            {
                var pkg = ModPackage.Load(own[0]);
                if (pkg.GameId == game) { t.ActiveMod = Library.KeyOf(pkg); t.Written[Path.GetFileName(own[0])] = Files.Sha(File.ReadAllBytes(own[0])); }
            }
            catch (Exception) { /* not a package this version reads: Use replaces it */ }
        }
        State.Targets.Add(t);
        Save();
        return t;
    }

    /// <summary>Switches Underworld Revisited to a mod (null: the original game) through its Mods folder; returns the package's path there, or null.</summary>
    public string? UseRevisited(Target t, string? modKey)
    {
        if (t.Kind != TargetKind.Revisited) throw new InvalidOperationException(t.Name + " is not Underworld Revisited");
        t.RevisitedFeatures = RevisitedGame.ReadFeatures(t.Folder) ?? t.RevisitedFeatures;
        LibraryEntry? e = modKey == null ? null : Library.Find(modKey) ?? throw new KeyNotFoundException("the library has no mod " + modKey);
        if (e != null && e.Package.GameId != t.Game) throw new ModException("it is for " + e.Package.GameName);
        string? p = RevisitedGame.Use(t, e);
        Save();
        return p;
    }

    /// <summary>Forgets a target. A DOS folder must hold the original game first (otherwise
    /// the originals of the files a mod changed would only be in the vault, unreachable). The
    /// manager's copy of a GOG install's game is deleted with it, unless it holds saved games,
    /// which keep it; returns a line saying so, or null.</summary>
    public string? Remove(Target t)
    {
        if (t.Kind == TargetKind.Dos && t.Written.Count > 0)
            throw new InvalidOperationException(t.Name + " has a mod in place: put the original game back first");
        string? note = null;
        if (t.Kind == TargetKind.Revisited && RevisitedGame.OwnPackages(t).Count > 0)
        {
            RevisitedGame.Use(t, null);
            note = "The manager's package was taken out of Underworld Revisited's Mods folder, so it plays the original game (mods you put there yourself stay).";
        }
        if (t.Kind == TargetKind.Dos && Directory.Exists(t.Folder))
        {
            DosGame.DeleteMarker(t);
            if (t.IsGogCopy && IsInside(Paths.Games, t.Folder))
            {
                var user = State.Targets.FirstOrDefault(o => o != t && SamePath(o.Folder, t.Folder));
                if (user != null) note = "The copy of the game is kept: " + user.Name + " plays from it (" + t.Folder + ")";
                else if (Saves.List(t.Folder).Any(s => s.Exists)) note = "The copy of the game holds saved games, so it is kept: " + t.Folder;
                else
                {
                    try { Directory.Delete(t.Folder, true); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    { note = "The copy of the game could not be deleted completely (" + e.Message + "): delete " + t.Folder + " yourself"; }
                }
            }
        }
        State.Targets.Remove(t);
        Save();
        return note;
    }

    static bool IsInside(string root, string path)
    {
        string r = Path.GetFullPath(root).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(r, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    public Target Get(string idOrName) => State.Find(idOrName) ?? throw new KeyNotFoundException("there is no target " + idOrName);

    /// <summary>For a DOS target: whether its original executable is the GOG release's (or GOG's with
    /// UltimaHacks), which UltimaHacks and Underworld Exhumed need.</summary>
    public bool HasGogExe(Target t)
    {
        byte[]? exe = DosGame.Original(t, Vault, t.ExeName);
        return ExeIdentity.IsGogOriginal(exe, t.GameKind) || Hacks.For(t.GameKind).IsAppliedTo(exe);
    }

    // ---- mods on a target

    public ModPackage? LoadMod(string? key) => key == null ? null : Library.Load(key);

    /// <summary>What switching a DOS target to <paramref name="modKey"/> (null: the original game) writes.</summary>
    public ApplyPlan PlanDos(Target t, string? modKey, bool ultimaHacks) => DosGame.Plan(t, Vault, LoadMod(modKey), ultimaHacks);

    /// <summary>Switches a DOS target to a mod (or to the original game), through the journal.</summary>
    public ApplyPlan UseDos(Target t, string? modKey, bool ultimaHacks, bool overwrite = false)
    {
        var plan = PlanDos(t, modKey, ultimaHacks);
        if (plan.OutsideChanges.Count > 0 && !overwrite)
            throw new ModException("these files have changed since the manager last wrote them: " + string.Join(", ", plan.OutsideChanges) +
                ". Capture them as a mod first, or overwrite them.");
        DosGame.Apply(plan, Vault, Paths.JournalFile, Save, overwrite);
        return plan;
    }

    /// <summary>Undoes a change of a DOS folder that was interrupted (the program stopped, the
    /// computer went down): its files go back to what they were, from the vault. Returns a line for
    /// the player, or null when there was nothing to do.</summary>
    public string? Recover()
    {
        foreach (var d in State.Targets.Where(x => x.Kind == TargetKind.Dos)) DosGame.CleanTemporaries(d);
        if (!File.Exists(Paths.JournalFile)) return null;
        DosJournal j;
        try { j = DosJournal.Load(Paths.JournalFile); }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException)
        {
            File.Move(Paths.JournalFile, Paths.JournalFile + ".unreadable", true);
            return "The record of an interrupted change could not be read (kept as journal.json.unreadable); check the game with Status.";
        }
        var t = State.Find(j.Target);
        string? r = t == null ? null : DosGame.Recover(t, Vault, j);
        File.Delete(Paths.JournalFile);
        return r;
    }

    /// <summary>The original of a file an Exhumed target reads: from the vault when a DOS target
    /// has the same folder (whose files may carry a DOS mod), else from the folder.</summary>
    public Func<string, byte[]?> OriginalsFor(Target t)
    {
        var dos = State.Targets.FirstOrDefault(d => d.Kind == TargetKind.Dos && SamePath(d.Folder, t.Folder));
        if (t.Kind == TargetKind.Dos || dos != null) { var d = t.Kind == TargetKind.Dos ? t : dos!; return rel => DosGame.Original(d, Vault, rel); }
        var folder = new GameDir(t.Folder, t.GameKind);
        return rel => folder.Read(rel);
    }

    /// <summary>Files of the game folder that a DOS mod changed in place, which an Exhumed home hides.</summary>
    public IEnumerable<string> ShieldFor(Target t)
    {
        foreach (var d in State.Targets.Where(d => d.Kind == TargetKind.Dos && SamePath(d.Folder, t.Folder)))
            foreach (var rel in d.Written.Keys) yield return rel;
    }

    /// <summary>Makes an Exhumed target's home for a mod (or the original game) ready; returns the home.</summary>
    public string UseExhumed(Target t, string? modKey)
    {
        if (t.Features == null && t.PortExe != null) t.Features = ExhumedGame.Probe(t.PortExe);
        string home = ExhumedGame.Prepare(Paths, t, LoadMod(modKey), OriginalsFor(t), ShieldFor(t).ToList());
        Save();
        return home;
    }

    /// <summary>
    /// Why a mod cannot be used on a target, or empty: another game, files that are not the ones
    /// it was made from (a mod applies only to its exact originals), and for Exhumed what the
    /// build cannot play.
    /// </summary>
    public List<string> Problems(Target t, ModPackage m)
    {
        var r = new List<string>();
        if (m.Game != t.GameKind) { r.Add("it is for " + m.GameName); return r; }
        if (t.Kind == TargetKind.Revisited)
        {
            r.AddRange(RevisitedGame.Problems(t, m));
            if (r.Count > 0) return r;
        }
        // Revisited before its first start has no copy of the game to check against: it checks the package itself
        var orig = t.Kind == TargetKind.Revisited ? RevisitedGame.Originals(t) : OriginalsFor(t);
        if (orig == null) return r;
        foreach (var f in m.Files)
        {
            byte[]? b = orig(f.Path);
            if (f.Added) { if (b != null) r.Add("the game already has a " + f.Path + ", which the mod adds"); }
            else if (b == null) r.Add("the game has no " + f.Path);
            else if (Files.Sha(b) != "sha256:" + f.BaseSha256) r.Add(f.Path + " is not the file the mod was made from (it is from another release, or it has been changed)");
        }
        if (r.Count == 0 && t.Kind == TargetKind.Exhumed) r.AddRange(ExhumedGame.Unsupported(m, t.Features, orig, t.GameKind));
        return r;
    }

    /// <summary>Things to know before using a mod that do not stop it.</summary>
    public List<string> Notes(Target t, ModPackage m) =>
        t.Kind == TargetKind.Revisited ? ModNotes.Warnings(m).Concat(RevisitedGame.Notes(t, m)).ToList() : ModNotes.Warnings(m);

    // ---- starting the game

    public ProcessStartInfo LaunchInfo(Target t)
    {
        if (t.Kind == TargetKind.Dos) return Launcher.DosBox(Paths, State.Settings, t);
        if (t.Kind == TargetKind.Revisited) return RevisitedGame.Launch(t);
        string home = UseExhumed(t, t.ActiveMod);
        return Launcher.Exhumed(t, home);
    }

    // ---- Exhumed's enhancements: the home's own setting (enhance=), which the game's settings menu also changes

    /// <summary>The enhancements of the home the game plays in now (its current mod's), as its settings file has them.</summary>
    public List<string> Enhancements(Target t)
    {
        string home = ExhumedGame.HomeFor(Paths, t, t.ActiveMod);
        var e = Directory.Exists(home) ? ExhumedGame.Enhancements(home, t.Game) : t.Enhancements.ToList();
        if (!e.SequenceEqual(t.Enhancements)) { t.Enhancements = e; Save(); }      // remembered for the next new home
        return e;
    }

    /// <summary>Sets the enhancements of the home the game plays in now (made if it is new), and remembers them for new homes.</summary>
    public void SetEnhancements(Target t, IEnumerable<string> names)
    {
        var list = names.Distinct().ToList();
        ExhumedGame.SetEnhancements(ExhumedGame.EnsureHome(Paths, t, t.ActiveMod), t.Game, list);
        t.Enhancements = list;
        Save();
    }

    public Process? Launch(Target t) => Process.Start(LaunchInfo(t));

    // ---- saves

    /// <summary>Where a target's saved games are: the DOS folder, or the Exhumed home of its current mod.</summary>
    /// <remarks>Underworld Revisited saves into the game's own install (UNDEROM1 or UNDEROM2 beside
    /// game.gog or game.bin), which the manager does not know: <see cref="HasSaves"/> is false, and
    /// this is its user folder, which holds no SAVE folders.</remarks>
    public string SavesFolder(Target t) => t.Kind switch
    {
        TargetKind.Dos => t.Folder,
        TargetKind.Exhumed => ExhumedGame.HomeFor(Paths, t, t.ActiveMod),
        _ => t.RevisitedUserFolder ?? t.Folder,
    };

    /// <summary>Whether the manager knows where a target's saved games are.</summary>
    public static bool HasSaves(Target t) => t.Kind != TargetKind.Revisited;

    // ---- capturing changes

    /// <summary>
    /// The changes of a DOS folder against its originals in the vault, as a mod (not yet in the
    /// library); null with the problems when there are none or they cannot be a mod.
    /// </summary>
    public (ModPackage? pkg, FolderChanges changes) Capture(Target t, ModDetails details)
    {
        if (t.Kind != TargetKind.Dos) throw new InvalidOperationException("changes can only be captured from a DOS folder");
        var dir = new GameDir(t.Folder, t.GameKind);
        var changes = ModMaker.Compare(t.Baseline.Keys, rel => DosGame.Original(t, Vault, rel)!, dir.List(), rel => dir.Read(rel)!, t.GameKind);
        if (changes.Problems.Count > 0 || changes.Changed.Count == 0) return (null, changes);
        string id = string.IsNullOrWhiteSpace(details.Id) ? IdFrom(details.Name) : details.Id.Trim();
        var pkg = ModMaker.Make(changes, id, details.Name.Trim(), details.Version.Trim(), details.Description, details.Authors, "Ultima Underworlds Mod Manager (capture)");
        return (pkg, changes);
    }

    /// <summary>An id from a name: lower case, letters and digits, the rest dashes.</summary>
    public static string IdFrom(string name)
    {
        var sb = new System.Text.StringBuilder();
        foreach (char c in name.Trim().ToLowerInvariant()) sb.Append(char.IsAsciiLetterOrDigit(c) ? c : '-');
        string id = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), "-+", "-").Trim('-');
        return id.Length == 0 ? "my-mod" : id;
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('/', '\\'), Path.GetFullPath(b).TrimEnd('/', '\\'),
            OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

/// <summary>A game.gog whose hash is not one the manager knows: another release, or a damaged copy.</summary>
public sealed class UnknownImageException : Exception
{
    public string Image { get; }
    public string Sha256 { get; }
    public UnknownImageException(string image, string sha) : base(image + " is not the GOG release the manager was checked with (SHA-256 " + sha +
        "). It may be another release, or a damaged copy. Add it anyway only if you trust it (--unknown-image).")
    { Image = image; Sha256 = sha; }
}
