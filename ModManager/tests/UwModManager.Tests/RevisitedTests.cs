using System.Text.Json.Nodes;
using UwModManager.Core;
using Xunit;

namespace UwModManager.Tests;

/// <summary>Underworld Revisited: its features.json, its user folder, and mods switched through its Mods folder and order.json (its Docs/MOD-TOOLS.md).</summary>
public class RevisitedTests
{
    /// <summary>The example of Revisited's Docs/MOD-TOOLS.md, as its build writes it (Assets/Editor/UWFeaturesBuildFile.cs).</summary>
    const string Features = @"{
  ""featuresFormat"": 1,
  ""name"": ""Underworld Revisited"",
  ""version"": ""0.25.0"",
  ""executable"": ""UR.exe"",
  ""games"": [""uw1"", ""uw2""],
  ""preview"": [""uw2""],
  ""uwmod"": { ""formats"": [2], ""games"": [""uw1"", ""uw2""] },
  ""mods"": { ""folder"": ""Mods"", ""order"": ""Mods/order.json"", ""sameFileInTwoPackages"": ""laterRefused"", ""folderArgument"": ""-mods"" },
  ""userFolder"": { ""portable"": ""UserData"" },
  ""doc"": ""https://github.com/PQMarine/UnderworldRevisited/blob/main/Docs/MOD-TOOLS.md""
}";

    /// <summary>A Revisited folder: the program, UR_Data, features.json, and a portable UserData (so nothing outside the test folder is touched).</summary>
    static string Build(string features = Features)
    {
        string d = Env.Temp("ur");
        File.WriteAllText(Path.Combine(d, "UR.exe"), "not a program");
        Directory.CreateDirectory(Path.Combine(d, "UR_Data"));
        Directory.CreateDirectory(Path.Combine(d, "UserData"));
        if (features != null) File.WriteAllText(Path.Combine(d, "features.json"), features);
        return d;
    }

    [Fact]
    public void Features_parse()
    {
        var f = RevisitedGame.ParseFeatures(Features)!;
        Assert.Equal(1, f.FeaturesFormat);
        Assert.Equal("0.25.0", f.Version);
        Assert.Equal(new[] { "uw1", "uw2" }, f.Games);
        Assert.Equal(new[] { "uw2" }, f.Preview);
        Assert.Equal(new[] { 2 }, f.UwmodFormats);
        Assert.Equal(new[] { "uw1", "uw2" }, f.UwmodGames);
        Assert.Equal("-mods", f.FolderArgument);
        Assert.Null(RevisitedGame.ParseFeatures("not json"));
        Assert.Null(RevisitedGame.ParseFeatures("[1, 2]"));
    }

    [Fact]
    public void The_folder_and_the_portable_user_folder_are_found()
    {
        string d = Build();
        Assert.True(RevisitedGame.Detect(d));
        Assert.Equal(Path.Combine(d, "UserData"), RevisitedGame.UserFolder(d));
        Directory.Delete(Path.Combine(d, "UserData"));
        File.WriteAllText(Path.Combine(d, "portable.txt"), "");
        Assert.Equal(Path.Combine(d, "UserData"), RevisitedGame.UserFolder(d));
        Directory.Delete(Path.Combine(d, "UR_Data"));
        Assert.False(RevisitedGame.Detect(d));
    }

    [Fact]
    public void Adding_it_writes_nothing_and_a_second_time_is_refused()
    {
        string d = Build();
        var m = new Manager(Env.Temp("mgr"));
        var t = m.AddRevisited(d);
        Assert.Equal(TargetKind.Revisited, t.Kind);
        Assert.Equal("0.25.0", t.RevisitedFeatures!.Version);
        Assert.True(RevisitedGame.IsPortable(t));
        Assert.Equal(Path.Combine(d, "UserData", "Mods"), RevisitedGame.ModsFolder(t));
        Assert.False(Directory.Exists(RevisitedGame.ModsFolder(t)));
        Assert.Throws<InvalidOperationException>(() => m.AddRevisited(d));
        Assert.Throws<InvalidOperationException>(() => m.AddRevisited(Env.Temp("empty")));
        var psi = m.LaunchInfo(t);
        Assert.Equal(Path.Combine(d, "UR.exe"), psi.FileName);
        Assert.Equal(new[] { "-portable" }, psi.ArgumentList);
    }

    [Fact]
    public void Enabling_takes_only_the_id_out_of_disabled_and_keeps_the_rest()
    {
        string mods = Env.Temp("mods");
        string order = Path.Combine(mods, "order.json");
        // no file: nothing written (every mod is on)
        RevisitedGame.Enable(mods, "a.mod");
        Assert.False(File.Exists(order));
        File.WriteAllText(order, @"{ ""order"": [""x.mod"", ""a.mod""], ""disabled"": [""a.mod"", ""other.mod""], ""future"": 7 }");
        RevisitedGame.Enable(mods, "a.mod");
        var o = JsonNode.Parse(File.ReadAllText(order))!.AsObject();
        Assert.Equal(new[] { "x.mod", "a.mod" }, o["order"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(new[] { "other.mod" }, o["disabled"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(7, (int)o["future"]!);
        // a file the game cannot read either is left alone
        File.WriteAllText(order, "{ broken");
        RevisitedGame.Enable(mods, "other.mod");
        Assert.Equal("{ broken", File.ReadAllText(order));
    }

    [Theory, MemberData(nameof(Env.Games), MemberType = typeof(Env))]
    public void A_mod_goes_into_the_Mods_folder_and_the_original_game_takes_it_out(string game)
    {
        string folder = Env.Copy(game);
        if (folder == null) return;
        var kind = Env.Kind(game);
        string d = Build();
        var m = new Manager(Env.Temp("mgr"));
        var t = m.AddRevisited(d, game == "UW2" ? "uw2" : "uw1");
        // Revisited's own copy of the game, as it extracts it at its first start
        Directory.CreateDirectory(Path.Combine(d, "UserData", "GameData"));
        Directory.Move(folder, Path.Combine(d, "UserData", "GameData", game == "UW2" ? "UW2" : "UW1"));

        var one = Env.MakeMod(game, f => Env.EditLevel(f, kind, 1, 100, 1), "test.one");
        var two = Env.MakeMod(game, f => Env.EditLevel(f, kind, 1, 200, 1), "test.two");
        m.Library.Add(one);
        m.Library.Add(two);
        Assert.Empty(m.Problems(t, one));

        // a mod of the player's own, and an order.json that switched the manager's mod off in the game's window
        string mods = RevisitedGame.ModsFolder(t);
        Directory.CreateDirectory(mods);
        File.WriteAllText(Path.Combine(mods, "players.uwmod"), "the player's own");
        File.WriteAllText(Path.Combine(mods, "order.json"), @"{ ""order"": [], ""disabled"": [""test.one"", ""players.mod""] }");

        string p1 = m.UseRevisited(t, Library.KeyOf(one))!;
        Assert.Equal(Path.Combine(mods, "uwmm-test.one@1.0.0.uwmod"), p1);
        Assert.Equal(File.ReadAllBytes(m.Library.Find(Library.KeyOf(one))!.Path), File.ReadAllBytes(p1));
        Assert.Equal(Library.KeyOf(one), t.ActiveMod);
        var disabled = JsonNode.Parse(File.ReadAllText(Path.Combine(mods, "order.json")))!["disabled"]!.AsArray().Select(n => (string)n!).ToList();
        Assert.Equal(new[] { "players.mod" }, disabled);

        // switching: only the new package of the manager's stays
        string p2 = m.UseRevisited(t, Library.KeyOf(two))!;
        Assert.False(File.Exists(p1));
        Assert.True(File.Exists(p2));
        Assert.True(File.Exists(Path.Combine(mods, "players.uwmod")));

        // the original game: the manager's package out, the player's stays
        Assert.Null(m.UseRevisited(t, null));
        Assert.Empty(RevisitedGame.OwnPackages(t));
        Assert.Null(t.ActiveMod);
        Assert.True(File.Exists(Path.Combine(mods, "players.uwmod")));

        // a mod made from other files than Revisited's copy is refused before it is used
        File.WriteAllBytes(new GameDir(Path.Combine(d, "UserData", "GameData", game == "UW2" ? "UW2" : "UW1"), kind).Resolve("DATA/LEV.ARK")!, new byte[] { 1, 2, 3 });
        Assert.NotEmpty(m.Problems(t, one));
    }

    [Theory, MemberData(nameof(Env.Games), MemberType = typeof(Env))]
    public void A_build_that_does_not_apply_the_format_refuses_the_mod_and_forgetting_takes_the_package_out(string game)
    {
        string folder = Env.Copy(game);
        if (folder == null) return;
        var kind = Env.Kind(game);
        string d = Build(Features.Replace("\"formats\": [2]", "\"formats\": [3]"));
        var m = new Manager(Env.Temp("mgr"));
        var t = m.AddRevisited(d, game == "UW2" ? "uw2" : "uw1");
        var mod = Env.MakeMod(game, f => Env.EditLevel(f, kind, 1, 100, 1), "test.fmt");
        m.Library.Add(mod);
        Assert.Contains(m.Problems(t, mod), p => p.Contains("format 2"));

        // an older build without features.json: no refusal, a note
        File.Delete(Path.Combine(d, "features.json"));
        t.RevisitedFeatures = null;
        Assert.Empty(m.Problems(t, mod));
        Assert.Contains(m.Notes(t, mod), n => n.Contains("features.json"));
        m.UseRevisited(t, Library.KeyOf(mod));
        Assert.Single(RevisitedGame.OwnPackages(t));
        Assert.NotNull(m.Remove(t));
        Assert.Empty(RevisitedGame.OwnPackages(t));
    }
}
