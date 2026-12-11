using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UwModManager.Core;

namespace UwModManager.App.ViewModels;

/// <summary>An entry of the list on the left: a game, the library or the settings.</summary>
public sealed partial class NavItem : ObservableObject
{
    public required string Title { get; init; }
    [ObservableProperty] private string _subtitle = "";
    public required Func<ViewModelBase> Page { get; init; }
    public Target? Target { get; init; }
}

public sealed partial class MainViewModel : ViewModelBase
{
    public Manager Manager { get; }
    public IDialogs Dialogs { get; }
    public ObservableCollection<NavItem> Games { get; } = new();
    public ObservableCollection<NavItem> Other { get; } = new();

    [ObservableProperty] private NavItem? _selectedGame;
    [ObservableProperty] private NavItem? _selectedOther;
    [ObservableProperty] private ViewModelBase _page = new WelcomeViewModel();
    [ObservableProperty] private string _status = "";

    public MainViewModel(Manager manager, IDialogs dialogs)
    {
        Manager = manager;
        Dialogs = dialogs;
        try
        {
            string? r = manager.Recover();
            if (r != null) Status = r;
        }
        catch (Exception e) { Status = "An interrupted change could not be finished: " + e.Message; }
        Other.Add(new NavItem { Title = "Library", Subtitle = "Imported mods", Page = () => new LibraryViewModel(this) });
        Other.Add(new NavItem { Title = "Settings", Subtitle = "Appearance, DOSBox, credits", Page = () => new SettingsViewModel(this) });
        RefreshGames();
        if (Games.Count > 0) SelectedGame = Games[0];
    }

    public void RefreshGames(Target? select = null)
    {
        Games.Clear();
        foreach (var t in Manager.State.Targets)
        {
            var item = new NavItem { Title = t.Name, Target = t, Page = () => new TargetViewModel(this, t) };
            UpdateSubtitle(item);
            Games.Add(item);
        }
        if (select != null) SelectedGame = Games.FirstOrDefault(g => g.Target == select);
    }

    public void UpdateSubtitle(NavItem item)
    {
        var t = item.Target!;
        string mod = t.ActiveMod == null ? "original" : Manager.Library.Find(t.ActiveMod)?.Name ?? t.ActiveMod;
        item.Subtitle = t.Kind.ToString() + " · " + mod + (t.UltimaHacks ? " · UltimaHacks" : "");
    }

    public void UpdateSubtitles() { foreach (var g in Games) UpdateSubtitle(g); }

    partial void OnSelectedGameChanged(NavItem? value)
    {
        if (value == null) return;
        SelectedOther = null;
        Page = value.Page();
    }

    partial void OnSelectedOtherChanged(NavItem? value)
    {
        if (value == null) return;
        SelectedGame = null;
        Page = value.Page();
    }

    [RelayCommand]
    async Task AddDos()
    {
        string? folder = await Dialogs.PickFolder("The DOS game's folder (with UW.EXE or UW2.EXE and DATA), or the GOG install's (with game.gog)");
        if (folder == null) return;
        if (Manager.IsGogImageInstall(folder)) { await AddGog(folder); return; }
        bool asItIs = false;
        string? foreign = Manager.ForeignMarker(folder);
        if (foreign != null)
        {
            if (await Dialogs.Ask("Taken over before", foreign, "Use its files as they are", "Cancel") != 0) return;
            asItIs = true;
        }
        await Guard(async () =>
        {
            var t = Manager.AddDos(folder, null, asItIs);
            var notes = new List<string> { t.Written.Count > 0
                ? $"The manager took this folder over before; it has {t.ActiveMod} in place, and its originals are in the vault."
                : $"{t.Baseline.Count} files are kept in the vault, so the manager can always put the game back as it is now." };
            notes.Add(Manager.HasGogExe(t) ? "The executable is the GOG release's." : "The executable is not the GOG release's. UltimaHacks and Underworld Exhumed need GOG's, and mods made from GOG's files will not install.");
            foreach (var c in DosGame.CdImageConfs(t.Folder))
                notes.Add($"{c} runs the game from GOG's CD image (game.gog), which never sees files changed in the folder. Extract the image into the folder (7-Zip opens it) and change that setup to mount the folder instead.");
            RefreshGames(t);
            await Dialogs.Tell("Added " + t.Name, string.Join("\n\n", notes));
        });
    }

    /// <summary>
    /// A GOG install of the 2025 release, which plays from its CD image (game.gog): the image's
    /// hash is checked, the game is copied out of it into the manager's own folder, and that copy
    /// is the one mods go into. The install is not touched.
    /// </summary>
    async Task AddGog(string folder)
    {
        var game = Underworld.Mods.GogImage.GameOfInstall(folder);
        if (game == null)
        {
            int g = await Dialogs.Ask("Which game?", folder + " holds GOG's game.gog, which has both games on it. Which one do you want to add?",
                "Ultima Underworld", "Ultima Underworld II", "Cancel");
            if (g is < 0 or > 1) return;
            game = g == 0 ? UltimateEditor.Games.GameKind.UW1 : UltimateEditor.Games.GameKind.UW2;
        }
        await Guard(async () =>
        {
            Target t;
            Status = "Copying the game out of game.gog…";
            try { t = await Task.Run(() => Manager.AddGog(folder, game)); }
            catch (UnknownImageException u)
            {
                Status = "";
                int a = await Dialogs.Ask("An image the manager does not know",
                    "This game.gog is not the GOG release the manager was checked with (its SHA-256 is " + u.Sha256 + "). It may be another release, or a damaged copy.\n\n" +
                    "Copy the game out of it anyway? The install is not changed either way.", "Copy it anyway", "Cancel");
                if (a != 0) return;
                Status = "Copying the game out of game.gog…";
                t = await Task.Run(() => Manager.AddGog(folder, game, null, unknownImage: true));
            }
            Status = "";
            var notes = new List<string>
            {
                "GOG's install plays the game from its CD image, game.gog. The manager checked the image and copied the game out of it into its own folder; " +
                    $"the {t.Baseline.Count} original files are kept in the vault.",
                "The GOG install is left exactly as it is. GOG Galaxy and its shortcuts still play the original game from game.gog, which never sees a mod: to play a game with a mod, use Play here.",
                Manager.HasGogExe(t) ? "The executable is the GOG release's." : "The executable is not the GOG release's. UltimaHacks and Underworld Exhumed need GOG's, and mods made from GOG's files will not install.",
            };
            RefreshGames(t);
            await Dialogs.Tell("Added " + t.Name, string.Join("\n\n", notes));
        });
    }

    [RelayCommand]
    async Task AddExhumed()
    {
        string? exe = await Dialogs.PickFile("Underworld Exhumed's program (uw1port or uw2port)", "Programs", OperatingSystem.IsWindows() ? "*.exe" : "*");
        if (exe == null) return;
        string? folder = null;
        int which = await Dialogs.Ask("The game folder", "Exhumed reads your copy of the game. Use the folder its own settings remember, or choose one?", "Use the remembered one", "Choose…");
        if (which < 0) return;
        if (which == 1) { folder = await Dialogs.PickFolder("The game folder Exhumed reads"); if (folder == null) return; }
        await Guard(async () =>
        {
            var t = Manager.AddExhumed(exe, folder);
            RefreshGames(t);
            await Dialogs.Tell("Added " + t.Name, t.Features == null
                ? "This build does not report its mod features (--features). Mods that change only the game's data files play in it, but a moved start square or patches to the executable need a build from the fork's modding branch."
                : $"Start square: {(t.Features.StartSquare ? "yes" : "no")}. Executable data patches: {(t.Features.ExePatch ? "yes" : "no")}. Enhancements: {string.Join(", ", t.Features.Enhancements)}.");
        });
    }

    [RelayCommand]
    async Task AddRevisited()
    {
        string? folder = await Dialogs.PickFolder("Underworld Revisited's folder (with UR.exe or UR.x86_64 and UR_Data)");
        if (folder == null) return;
        int g = await Dialogs.Ask("Which game?", "Underworld Revisited plays both games. Which one do you want to add mods to?", "Ultima Underworld", "Ultima Underworld II", "Cancel");
        if (g is < 0 or > 1) return;
        await Guard(async () =>
        {
            var t = Manager.AddRevisited(folder, g == 0 ? "uw1" : "uw2");
            var notes = new List<string>
            {
                "A mod you use here is put into Underworld Revisited's Mods folder (" + RevisitedGame.ModsFolder(t) + "), and the game applies it itself at its next start or load. The game's files and its settings are never changed, and mods you put there yourself stay as they are.",
                t.RevisitedFeatures == null
                    ? "This build has no features.json, so it is older than the first release after 0.20.2. Releases from 0.19.0 on apply .uwmod packages."
                    : $"Underworld Revisited {t.RevisitedFeatures.Version} applies .uwmod packages (format {string.Join(", ", t.RevisitedFeatures.UwmodFormats)}).",
            };
            if (t.ActiveMod != null) notes.Add("Its Mods folder already has the manager's package of " + t.ActiveMod + ".");
            RefreshGames(t);
            await Dialogs.Tell("Added " + t.Name, string.Join("\n\n", notes));
        });
    }

    /// <summary>Runs an action, turning failures into a message.</summary>
    public async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e)
        {
            Status = e.Message;
            await Dialogs.Tell("That did not work", e.Message);
        }
    }
}
