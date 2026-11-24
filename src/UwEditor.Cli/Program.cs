using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Underworld.Mods;
using UltimateEditor.Games;
using UwEditor.Core;
using UwEditor.Core.Export;

namespace UwEditor.Cli
{
    /// <summary>
    /// The editor's commands without a window. export-arx writes the ArxStructor export (Core's
    /// Export/ArxExport, docs/ARX-EXPORT.md); export-web the export for the web (Export/WebExport,
    /// docs/WEB-EXPORT.md). Exit code 0 when it is written, 1 for a failure while exporting, 2 for
    /// a wrong command line; the reason goes to standard error.
    /// </summary>
    public static class Program
    {
        const string Usage =
            "Usage: UwEditor.Cli export-arx --game <UW folder> --out <folder> [--level N]\n" +
            "       UwEditor.Cli export-web --game <uw1|uw2> --data <game folder or game.gog> --out <folder> [--level 1,2,...] [--save <SAVEn folder>]";

        public static int Main(string[] args)
        {
            if (args.Length == 0 || args[0] == "--help" || args[0] == "-h" || args[0] == "help")
            {
                Console.Error.WriteLine(Usage);
                return args.Length == 0 ? 2 : 0;
            }
            if (args[0] != "export-arx" && args[0] != "export-web")
            {
                Console.Error.WriteLine("Unknown command \"" + args[0] + "\".");
                Console.Error.WriteLine(Usage);
                return 2;
            }
            var known = args[0] == "export-arx" ? new[] { "--game", "--out", "--level" } : new[] { "--game", "--data", "--out", "--level", "--save" };
            var opt = new Dictionary<string, string>();
            for (int i = 1; i < args.Length; i += 2)
            {
                if (Array.IndexOf(known, args[i]) < 0)
                {
                    Console.Error.WriteLine("Unknown option \"" + args[i] + "\".");
                    Console.Error.WriteLine(Usage);
                    return 2;
                }
                if (i + 1 >= args.Length)
                {
                    Console.Error.WriteLine(args[i] + " needs a value.");
                    return 2;
                }
                opt[args[i]] = args[i + 1];
            }
            var levels = new List<int>();
            string levelText;
            if (opt.TryGetValue("--level", out levelText))
                foreach (string part in levelText.Split(','))
                {
                    int n;
                    if (!int.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                    {
                        Console.Error.WriteLine("--level needs a level number" + (args[0] == "export-web" ? ", or several with commas between." : "."));
                        return 2;
                    }
                    levels.Add(n);
                }
            return args[0] == "export-arx" ? Arx(opt, levels) : Web(opt, levels);
        }

        static int Arx(Dictionary<string, string> opt, List<int> levels)
        {
            if (!opt.ContainsKey("--game") || !opt.ContainsKey("--out") || levels.Count > 1)
            {
                Console.Error.WriteLine(levels.Count > 1 ? "export-arx takes one level, or none for all." : "Both --game and --out are needed.");
                Console.Error.WriteLine(Usage);
                return 2;
            }
            try
            {
                var session = GameSession.Open(opt["--game"]);
                var result = ArxExport.Run(session, opt["--out"], levels.Count == 1 ? (int?)levels[0] : null);
                foreach (var kv in result.Summaries)
                {
                    var tri = (JObj)kv.Value["triangles"];
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "level {0}: {1} open tiles, {2} triangles, {3} objects",
                        kv.Key, kv.Value["openTiles"], tri["total"], kv.Value["objects"]));
                }
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0} files, {1:N0} bytes, in {2}", result.Files.Count, result.TotalBytes, Path.GetFullPath(opt["--out"])));
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("export-arx failed: " + e.Message);
                return 1;
            }
        }

        static int Web(Dictionary<string, string> opt, List<int> levels)
        {
            string game, data, output, save;
            opt.TryGetValue("--game", out game);
            opt.TryGetValue("--data", out data);
            opt.TryGetValue("--out", out output);
            opt.TryGetValue("--save", out save);
            game = (game ?? "").ToLowerInvariant();
            if ((game != "uw1" && game != "uw2") || data == null || output == null)
            {
                Console.Error.WriteLine("--game (uw1 or uw2), --data and --out are needed.");
                Console.Error.WriteLine(Usage);
                return 2;
            }
            var kind = game == "uw2" ? GameKind.UW2 : GameKind.UW1;
            string temp = null;
            try
            {
                // GOG's game.gog holds both games: the one asked for is copied out to a temporary folder and read there
                if (data.EndsWith(".gog", StringComparison.OrdinalIgnoreCase) && File.Exists(data))
                {
                    temp = Path.Combine(Path.GetTempPath(), "uweditor-web-" + Guid.NewGuid().ToString("N").Substring(0, 12));
                    GogImage.Extract(data, kind, temp);
                    data = temp;
                }
                var session = save != null ? GameSession.Open(save, data) : GameSession.Open(data);
                if (session.Kind != kind)
                    throw new InvalidOperationException(data + " holds " + (session.IsUw2 ? "Ultima Underworld II" : "Ultima Underworld") + ", not " + game + ".");
                var result = WebExport.Run(session, output, levels);
                Console.WriteLine(result.Report());
                Console.WriteLine("Written to " + Path.GetFullPath(output));
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("export-web failed: " + e.Message);
                return 1;
            }
            finally
            {
                if (temp != null)
                    try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch (Exception) { }
            }
        }
    }
}
