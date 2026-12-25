// The game-data commands (behaviour, raids, spawns, trainers, messages, movefx, pokesizes, swsh-movefx, swsh-dynamax) as one
// reusable entry point: the CLI dispatches to it, and another program can compile Cli/GameData/*.cs +
// Cli/SwshMoveFxCommand.cs + Runtime/** and call GameDataCommands.Run with the same arguments (README "Game data").
// Run one command per process: the converters keep process-wide state (SvShaderGen's made shaders, SvMoveFx's flags).
//   --games <root>: the games folder (default Documents/PokeSim/Games): Scarlet/Violet = <root>/scarlet-violet,
//                   Sword/Shield = <root>/sword-shield, Oodle = the newest oo2core in <root>
//   --game <folder> / --oodle <file>: override one
//   --keys-only (movefx, swsh-movefx): name the translated shaders' keys in the JSON without writing the .shader files

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Formats;
using PokeModelExporter.Export;
using PokeModelExporter.Model;
using PokeModelExporter.Scarlet;
using PokeModelExporter.Sword;

public static class GameDataCommands
{
    static readonly string[] Commands = { "behaviour", "raids", "spawns", "trainers", "za-trainers", "trainers-swsh", "trainers-lgpe", "trainers-usum", "messages", "movefx", "pokesizes", "swsh-movefx", "swsh-dynamax" };

    // The command an argument list runs: its first word that isn't one of the options above (or an option's value).
    public static string Command(IReadOnlyList<string> args)
    {
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] == "--game" || args[i] == "--oodle" || args[i] == "--games") { i++; continue; }
            if (args[i] == "--keys-only") continue;
            return args[i];
        }
        return null;
    }

    // (2026-12-16) PokeSim's dex lists every cosmetic forme since its cosmetic-forms change (Furfrou's trims, Flabebe's colours ...,
    // "addedCosmetic": true; Deerling's seasons and the East seas were entries before). The game data keeps mapping the added ones to their base species, as before: they changed the
    // spawn table (541 -> 556 entries, a new spawn key: every player's world) and refused the deploy of 0.7.27.
    static bool Cosmetic(System.Text.Json.JsonElement species) => species.TryGetProperty("addedCosmetic", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.True;

    public static bool Handles(string command) => command != null && Array.IndexOf(Commands, command) >= 0;

    public static string DefaultGames => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PokeSim", "Games");

    public static int Run(string[] args)
    {
        string games = DefaultGames, gameFolder = null, oodlePath = null;
        bool keysOnly = false;
        var rest = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--game") gameFolder = args[++i];
            else if (args[i] == "--oodle") oodlePath = args[++i];
            else if (args[i] == "--games") games = args[++i];
            else if (args[i] == "--keys-only") keysOnly = true;
            else rest.Add(args[i]);
        }
        gameFolder ??= Path.Combine(games, "scarlet-violet");
        oodlePath ??= Oodle.FindDll(games);
        if (rest.Count == 0 || !Handles(rest[0])) { Console.Error.WriteLine("game-data commands: " + string.Join(" | ", Commands)); return 1; }
        if (keysOnly)
        {
            SvShaderGen.WriteFiles = false;
            // (the translated shaders' keys are only named while OutDir is set; nothing is written there)
            if (!rest.Contains("--svshaders")) SvShaderGen.OutDir = Path.GetFullPath("svshaders-keys-only");
        }

        if (rest[0] == "trainers-swsh" || rest[0] == "trainers-lgpe") return GfTrainersCommand.Run(rest, games); // Sword/Shield's / Let's Go's trainers in PokeSim's trainer format (Cli/GameData/GfTrainersCommand.cs; Boss Rush)
        if (rest[0] == "trainers-usum") return UsumTrainersCommand.Run(rest, games); // Ultra Sun/Moon's trainers in PokeSim's trainer format (Cli/GameData/UsumTrainersCommand.cs, UsumTrainerImport; Boss Rush)
        if (rest[0] == "swsh-movefx") return SwshMoveFxCommand.Run(rest, rest.Contains("--swsh") ? rest[rest.IndexOf("--swsh") + 1] : Path.Combine(games, "sword-shield"), oodlePath); // Sword/Shield move effects as MoveFx JSON (Cli/SwshMoveFxCommand.cs)
        if (rest[0] == "swsh-dynamax") // swsh-dynamax <sword-shield folder> --out <file.json>: every species' Dynamax scale and column, with the stage's places and waiting cameras (SwshDynamax; PokeSim's GameData writes it as movefx/swsh_dynamax.json)
        {
            using var game = SwshGame.TryOpen(rest[1], oodlePath) ?? throw new InvalidOperationException("no Sword/Shield files in " + rest[1]);
            var entries = SwshDynamax.Read(game, Console.Error.WriteLine);
            string json = SwshDynamax.ToJson(game, entries);
            if (rest.Contains("--out"))
            {
                string path = rest[rest.IndexOf("--out") + 1];
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                File.WriteAllText(path + ".tmp", json);
                File.Move(path + ".tmp", path, true);
                Console.WriteLine($"{entries.Count} entries ({entries.Count(e => e.Gmax)} G-Max) -> {path}");
            }
            else Console.WriteLine(json);
            return 0;
        }

        string arc = SvExporter.FindArc(gameFolder);
        if (arc == null) { Console.Error.WriteLine($"No arc/data.trpfd under {gameFolder}"); return 1; }
        if (oodlePath == null) { Console.Error.WriteLine($"No oo2core_*_win64.dll in {games} (README step 5b) and no --oodle given"); return 1; }

        using var oodle = new Oodle(oodlePath);
        using var archive = new TrinityArchive(arc, oodle);

        switch (rest[0])
        {
        case "behaviour": // behaviour --hashes <list> --dex <dex.json> --out <dir>: the overworld AI in PokeSim's behaviour format (SvBehaviourImport)
        {
            int h = rest.IndexOf("--hashes"), dx = rest.IndexOf("--dex"), o = rest.IndexOf("--out");
            if (h < 0 || dx < 0 || o < 0) { Console.Error.WriteLine("behaviour --hashes <list> --dex <dex.json> --out <dir>"); return 1; }
            var names = File.ReadLines(rest[h + 1]).Select(l => l.Split(' ')).Where(p => p.Length >= 2).Select(p => p[1].Trim())
                .Where(n => n.StartsWith("world/data/pokemon/", StringComparison.Ordinal)).ToList();
            // Showdown ids by (national dex, forme index) from PokeSim's dex.json.
            var ids = new Dictionary<(int, int), string>();
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(rest[dx + 1])))
                foreach (var sp in doc.RootElement.GetProperty("species").EnumerateObject())
                {
                    int num = sp.Value.TryGetProperty("num", out var n) ? n.GetInt32() : 0;
                    int forme = sp.Value.TryGetProperty("formeIndex", out var fi) ? fi.GetInt32() : 0;
                    if (num > 0 && !ids.ContainsKey((num, forme)) && !Cosmetic(sp.Value)) ids[(num, forme)] = sp.Name;
                }
            // The game's internal species numbers -> national dex, from its own personal table.
            var personal = new SvPersonal(archive.Read(SvPersonal.Path), SvPersonal.FieldShift(SvCatalog.Open(archive.Read)?.Game));
            var nationalOf = new Dictionary<int, int>();
            for (int national = 1; national <= 1025; national++)
            {
                int internalNo = personal.CatalogSpecies(national, 0);
                if (internalNo > 0 && !nationalOf.ContainsKey(internalNo)) nationalOf[internalNo] = national;
            }
            var import = new SvBehaviourImport(archive.Read, names,
                (national, form) => ids.TryGetValue((national, form), out var id) ? id : form != 0 && ids.TryGetValue((national, 0), out var baseId) ? baseId + "-form" + form : null,
                internalNo => nationalOf.TryGetValue(internalNo, out int nat) ? nat : 0);
            import.Run();
            string outDir = Path.GetFullPath(rest[o + 1]);
            foreach (var kv in import.Files)
            {
                string file = Path.Combine(outDir, kv.Key.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, BfbsSchema.ToJson(kv.Value) + "\n");
            }
            foreach (var line in import.Log) Console.WriteLine(line);
            Console.WriteLine($"{import.Files.Count} files -> {outDir}");
            break;
        }

        case "raids": // raids --dex <dex.json> --out <file.json>: the Tera Raid tables in PokeSim's raid format (SvRaidImport)
        {
            int dx = rest.IndexOf("--dex"), o = rest.IndexOf("--out");
            if (dx < 0 || o < 0) { Console.Error.WriteLine("raids --dex <dex.json> --out <file.json>"); return 1; }
            var ids = new Dictionary<(int, int), string>();
            var moves = new Dictionary<int, string>();
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(rest[dx + 1])))
            {
                foreach (var sp in doc.RootElement.GetProperty("species").EnumerateObject())
                {
                    int num = sp.Value.TryGetProperty("num", out var n) ? n.GetInt32() : 0;
                    int forme = sp.Value.TryGetProperty("formeIndex", out var fi) ? fi.GetInt32() : 0;
                    if (num > 0 && !ids.ContainsKey((num, forme)) && !Cosmetic(sp.Value)) ids[(num, forme)] = sp.Name;
                }
                foreach (var mv in doc.RootElement.GetProperty("moves").EnumerateObject())
                {
                    int num = mv.Value.TryGetProperty("num", out var n) ? n.GetInt32() : 0;
                    string name = mv.Value.TryGetProperty("name", out var nm) ? nm.GetString() : null;
                    // (the Z-Moves and Max Moves share numbers with nothing ordinary; the first plain one wins)
                    if (num > 0 && name != null && !moves.ContainsKey(num) && !mv.Name.StartsWith("max", StringComparison.Ordinal)) moves[num] = name;
                }
            }
            // (DevID is the game's internal species number: mapped through its own personal table, as the trainers)
            var personal = new SvPersonal(archive.Read(SvPersonal.Path), SvPersonal.FieldShift(SvCatalog.Open(archive.Read)?.Game));
            var nationalOf = new Dictionary<int, int>();
            for (int national = 1; national <= 1025; national++)
            {
                int internalNo = personal.CatalogSpecies(national, 0);
                if (internalNo > 0 && !nationalOf.ContainsKey(internalNo)) nationalOf[internalNo] = national;
            }
            var import = new SvRaidImport(archive.Read,
                (national, form) => ids.TryGetValue((national, form), out var id) ? id : ids.TryGetValue((national, 0), out var baseId) ? baseId : null,
                move => moves.TryGetValue(move, out var name) ? name : null,
                internalNo => nationalOf.TryGetValue(internalNo, out int nat) ? nat : 0);
            var result = import.Run();
            string outFile = Path.GetFullPath(rest[o + 1]);
            Directory.CreateDirectory(Path.GetDirectoryName(outFile));
            File.WriteAllText(outFile, BfbsSchema.ToJson(result) + "\n"); // (LF on every machine: the same bytes from a Linux server)
            // --frames <file>: the moves' raid lengths on their own too (beside the move effects, for the clients).
            int fr = rest.IndexOf("--frames");
            if (fr >= 0)
            {
                string framesFile = Path.GetFullPath(rest[fr + 1]);
                Directory.CreateDirectory(Path.GetDirectoryName(framesFile));
                File.WriteAllText(framesFile, BfbsSchema.ToJson(result["raidFrames"], indent: false));
            }
            foreach (var line in import.Log) Console.WriteLine(line);
            Console.WriteLine($"raids -> {outFile}");
            break;
        }

        case "spawns": // spawns --dex <dex.json> --out <file.json>: where the wild Pokemon live (biome tags, media, which biomes border which) in PokeSim's spawn format (SvSpawnImport)
        {
            int dx = rest.IndexOf("--dex"), o = rest.IndexOf("--out");
            if (dx < 0 || o < 0) { Console.Error.WriteLine("spawns --dex <dex.json> --out <file.json>"); return 1; }
            var ids = new Dictionary<(int, int), string>();
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(rest[dx + 1])))
                foreach (var sp in doc.RootElement.GetProperty("species").EnumerateObject())
                {
                    int num = sp.Value.TryGetProperty("num", out var n) ? n.GetInt32() : 0;
                    int forme = sp.Value.TryGetProperty("formeIndex", out var fi) ? fi.GetInt32() : 0;
                    if (num > 0 && !ids.ContainsKey((num, forme)) && !Cosmetic(sp.Value)) ids[(num, forme)] = sp.Name;
                }
            var personal = new SvPersonal(archive.Read(SvPersonal.Path), SvPersonal.FieldShift(SvCatalog.Open(archive.Read)?.Game));
            var nationalOf = new Dictionary<int, int>();
            for (int national = 1; national <= 1025; national++)
            {
                int internalNo = personal.CatalogSpecies(national, 0);
                if (internalNo > 0 && !nationalOf.ContainsKey(internalNo)) nationalOf[internalNo] = national;
            }
            // (a form Showdown has no entry for, such as Deerling's seasons, is its base species)
            var import = new SvSpawnImport(archive.Read,
                (national, form) => ids.TryGetValue((national, form), out var id) ? id : ids.TryGetValue((national, 0), out var baseId) ? baseId : null,
                internalNo => nationalOf.TryGetValue(internalNo, out int nat) ? nat : 0);
            var result = import.Run();
            string outFile = Path.GetFullPath(rest[o + 1]);
            Directory.CreateDirectory(Path.GetDirectoryName(outFile));
            File.WriteAllText(outFile, BfbsSchema.ToJson(result, indent: false) + "\n");
            foreach (var line in import.Log) Console.WriteLine(line);
            Console.WriteLine($"spawns -> {outFile}");
            break;
        }

        case "trainers": // trainers --dex <dex.json> --out <file.json>: every trainer's team, class, name and battle lines in PokeSim's trainer format (SvTrainerImport; Boss Rush)
        {
            int dx = rest.IndexOf("--dex"), o = rest.IndexOf("--out");
            if (dx < 0 || o < 0) { Console.Error.WriteLine("trainers --dex <dex.json> --out <file.json>"); return 1; }
            var ids = new Dictionary<(int, int), string>();
            var moves = new Dictionary<int, string>();
            var items = new Dictionary<string, string>();
            var abilities = new Dictionary<string, string>();
            static string ToId(string s) => new string(s.Normalize(System.Text.NormalizationForm.FormD).ToLowerInvariant().Where(c => c >= 'a' && c <= 'z' || c >= '0' && c <= '9').ToArray());
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(rest[dx + 1])))
            {
                foreach (var sp in doc.RootElement.GetProperty("species").EnumerateObject())
                {
                    int num = sp.Value.TryGetProperty("num", out var n) ? n.GetInt32() : 0;
                    int forme = sp.Value.TryGetProperty("formeIndex", out var fi) ? fi.GetInt32() : 0;
                    string name = sp.Value.TryGetProperty("name", out var nm) ? nm.GetString() : sp.Name;
                    if (num > 0 && !ids.ContainsKey((num, forme))) ids[(num, forme)] = name;
                }
                foreach (var mv in doc.RootElement.GetProperty("moves").EnumerateObject())
                {
                    int num = mv.Value.TryGetProperty("num", out var n) ? n.GetInt32() : 0;
                    string name = mv.Value.TryGetProperty("name", out var nm) ? nm.GetString() : null;
                    if (num > 0 && name != null && !moves.ContainsKey(num) && !mv.Name.StartsWith("max", StringComparison.Ordinal)) moves[num] = name;
                }
                foreach (var it in doc.RootElement.GetProperty("items").EnumerateObject()) items[it.Name] = it.Value.GetString();
                foreach (var ab in doc.RootElement.GetProperty("abilities").EnumerateObject())
                    if (ab.Value.TryGetProperty("name", out var nm)) abilities[ab.Name] = nm.GetString();
            }
            var personal = new SvPersonal(archive.Read(SvPersonal.Path), SvPersonal.FieldShift(SvCatalog.Open(archive.Read)?.Game));
            // (a form Showdown has no entry for is its base species, as the raids)
            var nationalOf = new Dictionary<int, int>();
            for (int national = 1; national <= 1025; national++)
            {
                int internalNo = personal.CatalogSpecies(national, 0);
                if (internalNo > 0 && !nationalOf.ContainsKey(internalNo)) nationalOf[internalNo] = national;
            }
            var import = new SvTrainerImport(archive.Read, personal, internalNo => nationalOf.TryGetValue(internalNo, out int nat) ? nat : 0,
                (national, form) => ids.TryGetValue((national, form), out var id) ? id : ids.TryGetValue((national, 0), out var baseId) ? baseId : null,
                move => moves.TryGetValue(move, out var name) ? name : null,
                english => items.TryGetValue(ToId(english), out var name) ? name : null,
                english => abilities.TryGetValue(ToId(english), out var name) ? name : null);
            var result = import.Run();
            string outFile = Path.GetFullPath(rest[o + 1]);
            Directory.CreateDirectory(Path.GetDirectoryName(outFile));
            File.WriteAllText(outFile + ".tmp", BfbsSchema.ToJson(result, indent: false) + "\n"); // (LF on every machine)
            File.Move(outFile + ".tmp", outFile, true);
            foreach (var line in import.Log) Console.WriteLine(line);
            Console.WriteLine($"trainers -> {outFile}");
            break;
        }

        case "za-trainers": return ZaTrainersCommand.Run(archive, rest); // za-trainers --hashes <list> --dex <dex.json> --out <file.json> (--game <legends-za>): Legends Z-A's trainers in the same format (Cli/GameData/ZaTrainersCommand.cs, ZaTrainerImport)

        case "messages": // messages --hashes <hashes_inside_fd.txt> [--lang English] [--only btl_] [--scripts] [--raw] --out <dir>: the game's message text as JSON (GameText)
        {
            int h = rest.IndexOf("--hashes"), o = rest.IndexOf("--out"), lg = rest.IndexOf("--lang"), on = rest.IndexOf("--only");
            if (h < 0 || o < 0) { Console.Error.WriteLine("messages --hashes <list> [--lang English] [--only <name prefix>] [--scripts] --out <dir>"); return 1; }
            string lang = lg >= 0 ? rest[lg + 1] : "English", only = on >= 0 ? rest[on + 1] : "";
            bool scripts = rest.Contains("--scripts");
            string prefix = $"message/dat/{lang}/";
            // Every .dat the hash list names under message/dat/<lang>/common (and script/ with --scripts) that the archive has.
            var dats = File.ReadLines(rest[h + 1]).Select(l => l.Split(' ')).Where(p => p.Length >= 2).Select(p => p[1].Trim())
                .Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(".dat", StringComparison.Ordinal))
                .Select(n => n.Substring(prefix.Length, n.Length - prefix.Length - 4))
                .Where(n => (n.StartsWith("common/", StringComparison.Ordinal) || scripts && n.StartsWith("script/", StringComparison.Ordinal))
                    && n.Substring(n.IndexOf('/') + 1).StartsWith(only, StringComparison.Ordinal))
                .Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
            string outDir = Path.GetFullPath(Path.Combine(rest[o + 1], lang));
            var jsonOptions = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            var index = new SortedDictionary<string, int>(StringComparer.Ordinal);
            int lines = 0, unlabelled = 0;
            foreach (var name in dats)
            {
                if (!archive.Contains(prefix + name + ".dat")) continue;
                byte[] dat = archive.Read(prefix + name + ".dat");
                byte[] tbl = archive.Contains(prefix + name + ".tbl") ? archive.Read(prefix + name + ".tbl") : null;
                var read = GameText.Read(dat, tbl);
                var map = new Dictionary<string, string>(); // (insertion order: the file's line order)
                for (int i = 0; i < read.Count; i++)
                {
                    string key = string.IsNullOrEmpty(read[i].Label) || map.ContainsKey(read[i].Label) ? "#" + i : read[i].Label;
                    if (key[0] == '#') unlabelled++;
                    map[key] = read[i].Text;
                }
                var doc = new Dictionary<string, object> { ["format"] = 1, ["language"] = lang, ["file"] = name, ["lines"] = map };
                string file = Path.Combine(outDir, name.Replace('/', Path.DirectorySeparatorChar) + ".json");
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(doc, jsonOptions) + "\n");
                index[name] = read.Count;
                lines += read.Count;
            }
            File.WriteAllText(Path.Combine(outDir, "index.json"), System.Text.Json.JsonSerializer.Serialize(
                new Dictionary<string, object> { ["format"] = 1, ["language"] = lang, ["tokens"] = GameText.TokenFormat, ["files"] = index }, jsonOptions) + "\n");
            Console.WriteLine($"{index.Count} message files, {lines} lines ({unlabelled} without a label) -> {outDir}");
            break;
        }

        case "movefx": // movefx --hashes <hashes_inside_fd.txt> --out <dir> [move numbers...]: every move's effects as <dir>/<move, 4 digits>.json
        {
            int h = rest.IndexOf("--hashes"), o = rest.IndexOf("--out");
            string outDir = Path.GetFullPath(rest[o + 1]);
            // --svshaders <dir>: also translate SV-custom emitters' compiled shaders into Unity shaders there (SvShaderGen).
            int svs = rest.IndexOf("--svshaders");
            if (svs >= 0) SvShaderGen.OutDir = Path.GetFullPath(rest[svs + 1]);
            // (z54, research: SV_ALLSHADERS=1 = every Scarlet/Violet emitter carries its translated program, as swsh-movefx --allshaders)
            if (Environment.GetEnvironmentVariable("SV_ALLSHADERS") == "1") SvMoveFx.AllShaders = true;
            Directory.CreateDirectory(outDir);
            // Only some effects (move numbers, or the negative keys below: -2104 = the Poke Ball's eb004): textures.json and
            // primitives.json are then merged into the existing ones instead of rewritten from this subset.
            var only = new HashSet<int>(rest.Skip(1).Where(a => int.TryParse(a, out _)).Select(int.Parse).Where(n => n != 0 && (h < 0 || n.ToString() != rest[h + 1])));
            var byMove = new SortedDictionary<int, List<string>>();
            const int Picnic = -4001;
            foreach (var line in File.ReadLines(rest[h + 1]))
            {
                string path = line.Substring(line.IndexOf(' ') + 1);
                var m = System.Text.RegularExpressions.Regex.Match(path, @"^effect/battle_ew/ew(\d{4})/(ew\d{4}(?:_\d+|_[a-z][a-z0-9_]*)?)\.(trtml|trsot)$|^effect/battle_ew/ew(\d{4})/(ew\d{4}(?:_\d+)?)_0\.trsot$");
                // The battle's system effects (stat up / down, heal, statuses, Substitute...): es001.. as -1, -2... (es<n>.json).
                // The five statuses (es001-005) keep their scene objects and particles in effect/field/status/es<n>/.
                var es = System.Text.RegularExpressions.Regex.Match(path, @"^effect/(?:battle_es|field/status)/es(\d{3})/es\d{3}(?:_0)?\.(trtml|trsot)$");
                // Battle events the stage plays: items (ee004 one used by the trainer, ee005 a held one taking effect, ee006 a
                // berry eaten), terrains starting (ee050 Grassy, ee051 Misty, ee052 Electric, ee053 Psychic),
                // entry hazards hurting a Pokemon as it comes in (ee040 Spikes, ee041 Toxic
                // Spikes, ee042 Stealth Rock), as -1040.. (ee<n>.json), and a thrown ball's effects (ee101: the
                // trail behind it, the flash as it opens, the beam drawing the Pokemon in, the close; no timeline, the game's
                // code times them) as -1101, and the catch's (demo/ee/ee102..106 play them): ee102 / ee103 / ee104 the
                // button's check light on the first / second / third shake, ee105 the success (the light on the ball, the
                // stars in the air or on the ground, the warp as the ball is sent away), ee106 the break-out, as -1102..-1106.
                var ee = System.Text.RegularExpressions.Regex.Match(path, @"^effect/battle_ee/ee(00[4-6]|04[0-2]|05[0-3]|10[1-6])/ee\d{3}(?:_0)?\.(trtml|trsot)$");
                // Weather on the field (etb001 rain, etb002 snow, etb003 sandstorm, etb004 sun), as -2001.. (etb<n>.json):
                // looping particles and an ambient sound, no timeline.
                var etb = System.Text.RegularExpressions.Regex.Match(path, @"^effect/battle_etb/etb(\d{3})/etb\d{3}_0\.trsot$");
                // Each kind of ball's effects (eb001 Master Ball .. eb027 Strange Ball, numbered like world/data/battle/
                // plib_ball_conversion's plibID): "ballout" when a Pokemon comes out of it, "capture" when one is drawn in;
                // as -2101.. (eb<n>.json), no timeline either.
                var eb = System.Text.RegularExpressions.Regex.Match(path, @"^effect/battle_eb/eb(\d{3})/eb\d{3}_0\.trsot$");
                // The picnic's effects (world/obj_template/parts/picnic/effect/<name>_/<name>_0.trsot -> effect/appli/picnic*):
                // the Pokemon's emotions (picnic_heart_1..5, picnic_happy, picnic_laugh, picnic_onpu notes, picnic_question,
                // picnic_exclamation, picnic_ase sweat, picnic_moyamoya, picnic_sleep...) and the wash (picnic_awa foam,
                // picnic_awabreak, picnic_shower, picnic_waterdrop, picnic_washedkirakira), all in one file as -4001
                // (picnic.json), no timeline: the game starts them from code. Used by the petting / washing screen.
                bool picnic = System.Text.RegularExpressions.Regex.IsMatch(path, @"^world/obj_template/parts/picnic/effect/[a-z0-9_]+_/[a-z0-9_]+_0\.trsot$");
                if (!m.Success && !es.Success && !ee.Success && !etb.Success && !eb.Success && !picnic) continue;
                int move = picnic ? Picnic : es.Success ? -int.Parse(es.Groups[1].Value) : ee.Success ? -1000 - int.Parse(ee.Groups[1].Value)
                    : etb.Success ? -2000 - int.Parse(etb.Groups[1].Value) : eb.Success ? -2100 - int.Parse(eb.Groups[1].Value)
                    : int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[4].Value);
                if (only.Count > 0 && !only.Contains(move)) continue;
                if (!byMove.TryGetValue(move, out var list)) byMove[move] = list = new List<string>();
                list.Add(path);
            }
            // Terastallization (Docs/terastal-research.md), as -3001 (tera.json): the cinematic's timeline from demo/ with its
            // shared scene objects, every type's (ej_transform_start00..17, 99) and its camera cuts.
            const int Tera = -3001;
            const int BallThrow = -1101; // effect/battle_ee/ee101: a thrown ball's effects, a scene without a timeline (so are the catch's, to -1106)
            // The success's particles its scene file doesn't name (the demo's code starts them): the stars when the ball lies on
            // the ground (above and under it) and the warp as the caught Pokemon's ball is sent away.
            // A Tera Raid den (effect/battle_ej/ej_raid_bg00: no scene places them, the game's code builds the den), into
            // raid.json as effects by their own names, per den variant NN 00-17: ej_raid_bgNN (the floor: a 45 m disc of
            // scrolling jewel colours), _crack01 / _crack02 (cracks over it), _crystal01 (crystals), _crystal_stand01 (the
            // crystal stand the boss is raised on). The den's dome (ej_raid_bgNN_dome02.trmdl, shader ProjField) is a model
            // the client loads itself.
            var RaidDen = Enumerable.Range(0, 18).SelectMany(n => new[] { "", "_crack01", "_crack02", "_crystal01", "_crystal_stand01" }
                .Select(part => $"effect/battle_ej/ej_raid_bg00/ej_raid_bg{n:D2}{part}.ptcl"))
                // The raid's start demo (demo/ee/ee326, the intro after the crystal closes round the player): its timeline
                // has TR_1..4 / DEF_1..4 / BALL1..4 the stage times from code, so only its particles go in, by their own
                // names: c01_light / c01_light2 (the rainbow streaks round the eye close-up), c02_light (the light round the
                // boss's white silhouette), c03_glass / c03_flash (the crystal bursting at the camera), c08_concentrated (the
                // speed lines of the wide shot); its camera cuts go in with the catch's (ee326_c01_cam: the eye, on TR_1;
                // ee326_c03_cam: the four trainers in a row, then on to the boss).
                .Concat(new[] { "c01_light", "c01_light2", "c02_light", "c03_glass", "c03_flash", "c08_concentrated" }.Select(n => $"effect/battle_ee/ee326/ee326_{n}.ptcl")).ToArray();
            var CatchSuccessExtras = new[] { "effect/battle_ee/ee105/ee105_01_sucsess_ground_top.ptcl", "effect/battle_ee/ee105/ee105_01_sucsess_ground_under.ptcl", "effect/battle_ee/ee105/ee105_sucsess_warp.ptcl" };
            // (Legends Z-A: the talk scenes' "concentration lines" particle, shown on the camera before the Furfrou League's battles)
            var ZaTalkEffects = new[] { "ik_effect/data/battle/etc/kaiwa/ef_concentration_line01.ptcl" };
            // A Terastallized Pokemon's resident crown set per Tera type (effect/battle_ej/ej_NN/ej_crownNN.ptcl, 00-17 and 99
            // Stellar; the game's code puts it on the Pokemon's head for as long as it's Terastallized), into tera.json by its own
            // name. PokeSim plays only its glints (kira_body, dust_cross, dust_cross_2), not the crown (owner 2026-10-17 / 2026-11-04);
            // and the set's prism ring on the floor round its feet (ej_prismNN, at its origin locator).
            var TeraCrowns = Enumerable.Range(0, 18).Select(n => n.ToString("D2")).Append("99")
                .SelectMany(n => new[] { $"effect/battle_ej/ej_{n}/ej_crown{n}.ptcl", $"effect/battle_ej/ej_{n}/ej_prism{n}.ptcl",
                    // The Tera hit sparkle (ej_hitpartsNN): the moves' TAKARA_EFF objects (PokeGem=AtkGem, PokeGemType=<type>) emit
                    // it on the target's eff_front01 at the hit, but no scene names it (the game's code picks it by the Tera type).
                    $"effect/battle_ej/ej_hitparts/ej_hitparts{n}.ptcl" })
                // Ogerpon's own set per mask (05 Rock, 09 Fire, 10 Water, 11 Grass: the game swaps it in for its type's), the one
                // crown PokeSim shows (owner 2026-12-21: "only for it"): ej_crownNN_mask (the giant mask's crystal glow, on the
                // mask model pokemon/data/pm1120/pm1120_1x_99's root_feeler), ej_partsNN_mask, ej_prismNN_mask, and the mask's
                // entrance (ej_headpartsNN_mask: leaves, rings, the shock; ..._mask_eyes: its eyes flashing).
                .Concat(new[] { "05", "09", "10", "11" }.SelectMany(n => new[] { $"effect/battle_ej/ej_{n}_mask/ej_crown{n}_mask.ptcl",
                    $"effect/battle_ej/ej_{n}_mask/ej_parts{n}_mask.ptcl", $"effect/battle_ej/ej_{n}_mask/ej_prism{n}_mask.ptcl",
                    $"effect/battle_ej/ej_headparts/ej_headparts{n}_mask.ptcl", $"effect/battle_ej/ej_headparts/ej_headparts{n}_mask_eyes.ptcl" })).ToArray();
            var teraTimeline = "demo/ej/ej_transform01/ej_transform01.trtml";
            bool wantTera = only.Count == 0 || only.Contains(Tera);
            // (2026-12-21) Ogerpon's own version beside it, the variant "mask" (demo/ej/ej_transform01_mask: the same charge and
            // throw, then its own front cameras c005 / c006 on the Pokemon's origin, the crystal breaking into the giant mask, its
            // rear vines held back until 577, the appear bursts on the mask's waist, the finish at 642). Violet plays it for an
            // Ogerpon Terastallizing into its mask's type [emulator session 20261221-103338: fs.csv reads the timeline, its
            // cameras and ej_transform_start11_mask; sounds.csv PLAY_EJ_TRANSFORM01_MASK_*].
            const string TeraMaskTimeline = "demo/ej/ej_transform01_mask/ej_transform01_mask.trtml";
            // (2026-12-24) Another trainer's version, the variant "others" (demo/ej/ej_transform02): the Tera Orb charged and thrown in that
            // trainer's own way, in two shots of their own (ej_tr<person>_<look>_transform02_cam_c001 / _c002, on the trainer with its turn),
            // then the player's own cuts c003 / c004. 35 people of the game have them.
            const string TeraOthersTimeline = "demo/ej/ej_transform02/ej_transform02.trtml";
            if (wantTera) byMove[Tera] = new List<string> { teraTimeline, TeraOthersTimeline, TeraMaskTimeline };
            // A Terastallized Pokemon fainting, as -3006 (tera_down.json): the timeline with its shared scene objects and every
            // type's (ej_transform_down00..17, 99: the body debris); the crown fade stays in the data but PokeSim doesn't play it.
            const int TeraDown = -3006;
            const string TeraDownFolder = "effect/battle_ej/ej_transform_down";
            var teraDownTimeline = $"{TeraDownFolder}/ej_transform_down.trtml";
            if (only.Count == 0 || only.Contains(TeraDown)) byMove[TeraDown] = new List<string> { teraDownTimeline, $"{TeraDownFolder}/ej_transform_down_0.trsot" };
            // Ordinary faints (the timelines live in demo/, their effects in effect/battle_ee): ee620 a trainer's Pokemon (the
            // camera against its trainer, the white flare, the recall overlapping the fall), ee621 a wild one's.
            const int FaintTrainer = -1620, FaintWild = -1621;
            if (only.Count == 0 || only.Contains(FaintTrainer)) byMove[FaintTrainer] = new List<string> { "demo/ee/ee620/ee620.trtml", "effect/battle_ee/ee620/ee620_0.trsot" };
            if (only.Count == 0 || only.Contains(FaintWild)) byMove[FaintWild] = new List<string> { "demo/ee/ee621/ee621.trtml", "effect/battle_ee/ee621/ee621_0.trsot" };
            // Mega Evolution (Docs/mega-research.md), as -3002 (mega.json), from Legends Z-A (--game <legends-za>): the Pokemon's
            // part of the cinematic (ik_demo/ee/m_shinka_poke) and every species' own (m_shinka_pm<dex>[x|y|z]), sharing one
            // scene file (m_shinka_cmn). The trainer's parts (m_shinka_pc, m_shinka_tr*) wait for trainer models. Only this from
            // Z-A: textures.json / primitives.json are merged into the existing ones.
            const int Mega = -3002;
            const int Rogue = -3004;
            // Evolution (Scarlet/Violet's overworld scene, effect/demo/sd9110_evolution), as -3003 (evolution.json): before
            // (the glow and the charge), the change (outdoor / indoor), after_success, after_cancel; outdoor and indoor
            // variants with their own scene files. TARGET_1 is the old form (ATK), TARGET_2 the new (DEF).
            const int Evolution = -3003;
            const string EvolutionFolder = "effect/demo/sd9110_evolution/evolution";
            bool wantEvolution = only.Count == 0 || only.Contains(Evolution);
            if (wantEvolution)
                byMove[Evolution] = File.ReadLines(rest[h + 1]).Select(l => l.Substring(l.IndexOf(' ') + 1))
                    .Where(p => p.StartsWith(EvolutionFolder + "/", StringComparison.Ordinal) && (p.EndsWith(".trtml", StringComparison.Ordinal) || p.EndsWith("_0.trsot", StringComparison.Ordinal))).ToList();
            // A Tera Raid boss's actions (effect/battle_ej/ej_raid_*), as -3005 (raid.json), one variant each: powercharge (the
            // shield going up round it: start, aura, shield, shield_02, trail, then raid_powercharge_loop on it), powercharge_success
            // / _failue (the shield broken / holding), special01..03 (its actions; 03 "nullified the stat changes": a crystal
            // burst, the foes' debuff). Each timeline's objects are in its own scene files (_0, or _start_0 + _loop_0); the
            // shield's BG_OBJ_1 (the raid's background spot behind the boss) is the boss here.
            const int Raid = -3005;
            // Also (Docs/tera-raid-research.md 4.1): gameover (the low-time warning, its lightning loop left on), lose01 (time
            // up: the beam, white strobes), win01 (debilitated: the shards in its Tera type's colour, the crown falling, the
            // slump), down (the slump without the crystal), no_hokaku01 (left alone: the mist), resortie (back after a faint),
            // and from demo/ej (their objects in world/obj_template/parts/demo/ej/<name>_): cheer01-03 and hokaku01 (the catch
            // demo, with its camera animation).
            var raidNames = new[] { "powercharge", "powercharge_success", "powercharge_failue", "special01", "special02", "special03",
                "gameover", "lose01", "win01", "down", "no_hokaku01", "resortie" };
            var raidDemos = new[] { "cheer01", "cheer02", "cheer03", "hokaku01" };
            if (only.Count == 0 || only.Contains(Raid))
                byMove[Raid] = raidNames.Select(n => $"effect/battle_ej/ej_raid_{n}/ej_raid_{n}.trtml")
                    .Concat(raidDemos.Select(n => $"demo/ej/ej_raid_{n}/ej_raid_{n}.trtml")).ToList();
            bool za = SvCatalog.Open(archive.Read)?.Game == "legends-za";
            byte[] megaScene = null;
            if (za)
            {
                byMove.Clear();
                megaScene = archive.Read("world/ik_obj_template/effect/demo/em/m_shinka_cmn_/m_shinka_cmn_0.trsot");
                byMove[Mega] = File.ReadLines(rest[h + 1]).Select(l => l.Substring(l.IndexOf(' ') + 1))
                    .Where(p => System.Text.RegularExpressions.Regex.IsMatch(p, @"^ik_demo/ee/m_shinka_(poke|pm[0-9a-z_]+)/m_shinka_[a-z0-9_]+\.trtml$")).ToList();
                Console.WriteLine($"Mega Evolution: {byMove[Mega].Count} timelines");
                // A Rogue Mega's aura (world/ik_obj_template/effect/field/m_bousou), as -3004 (rogue.json): no timeline, the
                // game's code attaches them; one effect per particle file: bousou_battle (the aura it wears in battle:
                // sparks with trails and ribbons rising from a ring, a big glow), bousou_aura_heatup01 (enraged: faster,
                // redder), bousou (the pillar of light marking where one waits).
                // (2026-12-16, the Furfrou League's staging: the "concentration lines" their events show on the camera before the
                // battle, battle/etc/kaiwa/ef_concentration_line01, also into rogue.json by its own name: ZaTalkEffects)
                byMove[Rogue] = new[] { "bousou_battle", "bousou_aura_heatup01", "bousou" }
                    .Select(n => $"world/ik_obj_template/effect/field/m_bousou/{n}_/{n}_0.trsot").ToList();
            }
            // The overworld's mood icons (effect/field/icon/ef_icon: ef_wakunasi_angry, _hunger, _exclamation, _question, _onpu,
            // _ase, _moyamoya, _silence and their _z variants, ef_symbol_*): the wild Pokemon's balloons, started from code;
            // into picnic.json beside the picnic's own.
            var icons = File.ReadLines(rest[h + 1]).Select(l => l.Substring(l.IndexOf(' ') + 1))
                .Where(p => System.Text.RegularExpressions.Regex.IsMatch(p, @"^effect/field/icon/ef_icon/ef_[a-z0-9_]+\.ptcl$")).ToList();
            long total = 0;
            int files = 0, emitters = 0;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var textureSources = new SortedDictionary<string, (string path, int cx, int cy)>(StringComparer.Ordinal);
            var primitiveShapes = new SortedDictionary<string, FxPrimitiveShape>(StringComparer.Ordinal);
            // Textures and primitives keep the file they were first analysed from (a name can be in several files, encoded a
            // little differently): the moves first, then the battle's system effects (es, ee, etb, eb, the picnic: -1, -2...),
            // Terastallization last.
            // (Added later and so last: the faint cinematics, so no texture the others have changes the file it's analysed from.)
            foreach (var kv in byMove.OrderBy(k => k.Key == Tera ? 2 : k.Key == TeraDown || k.Key == FaintTrainer || k.Key == FaintWild ? 3 : k.Key > 0 ? 0 : 1).ThenBy(k => k.Key > 0 ? k.Key : -k.Key))
            {
                var timelines = new Dictionary<string, byte[]>();
                var scenes = new Dictionary<string, byte[]>();
                foreach (var path in kv.Value)
                {
                    string stem = Path.GetFileNameWithoutExtension(path);
                    var data = archive.Read(path);
                    if (data == null) continue;
                    if (path.EndsWith(".trtml", StringComparison.Ordinal)) timelines[stem] = data;
                    else if (stem.EndsWith("_0", StringComparison.Ordinal)) scenes[stem.Substring(0, stem.Length - 2)] = data;
                }
                if (timelines.Count == 0 && kv.Key > -2000 && (kv.Key > BallThrow || kv.Key < BallThrow - 5)) continue; // ee101..106: scenes the code times
                // The picnic's scene files each hold one effect; keyed by their folder so none replaces another.
                if (kv.Key == Picnic) { scenes.Clear(); foreach (var path in kv.Value) if (archive.Read(path) is byte[] sot) scenes[path] = sot; }
                if (kv.Key == Mega && megaScene != null) foreach (var stem in timelines.Keys) scenes[stem] = megaScene;
                if (kv.Key == Evolution)
                {
                    // Each timeline plays with its own place's scene: the indoor ones with sd9110_evolution_indoor.
                    var outdoor = scenes.TryGetValue("sd9110_evolution", out var o0) ? o0 : null;
                    var indoor = scenes.TryGetValue("sd9110_evolution_indoor", out var i0) ? i0 : outdoor;
                    foreach (var stem in timelines.Keys.ToList()) scenes[stem] = stem.Contains("indoor") ? indoor : outdoor;
                }
                // Later hits of multi-hit moves (ew0024_2: Double Kick's second kick) have no scene objects of their own:
                // they play the first hit's objects (73 timelines). _1.trsot files repeat the _0 ones.
                if (scenes.Count > 0)
                {
                    var first = scenes.OrderBy(k => k.Key, StringComparer.Ordinal).First().Value;
                    foreach (var stem in timelines.Keys) if (!scenes.ContainsKey(stem)) scenes[stem] = first;
                }
                Dictionary<string, IReadOnlyList<byte[]>> extraScenes = null;
                Dictionary<string, TrinityAnimationReader.CameraClip> cameras = null;
                if (kv.Key == Raid)
                {
                    extraScenes = new Dictionary<string, IReadOnlyList<byte[]>>();
                    foreach (var stem in timelines.Keys)
                    {
                        string dir = $"effect/battle_ej/{stem}/";
                        var sots = new[] { "", "_start", "_loop" }.Select(s => archive.Read($"{dir}{stem}{s}_0.trsot")).Where(b => b != null).ToList();
                        // (the demos' objects: world/obj_template/parts/demo/ej/<stem>_/<stem>_0.trsot)
                        if (sots.Count == 0 && archive.Read($"world/obj_template/parts/demo/ej/{stem}_/{stem}_0.trsot") is byte[] part) sots.Add(part);
                        if (sots.Count == 0) continue;
                        scenes[stem] = sots[0];
                        extraScenes[stem] = sots.Skip(1).ToList();
                    }
                    // The catch demo's own camera animation.
                    cameras = new Dictionary<string, TrinityAnimationReader.CameraClip>();
                    if (archive.Read("demo/ej/ej_raid_hokaku01/ej_raid_hokaku01_cam.trcma") is byte[] catchCam)
                        cameras["ej_raid_hokaku01_cam"] = TrinityAnimationReader.ReadCamera(catchCam);
                    // (the start demo's: ee326_c01_cam, ee326_c03_cam)
                    foreach (var cut in new[] { "ee326_c01_cam", "ee326_c03_cam" })
                        if (archive.Read($"demo/ee/ee326/{cut}.trcma") is byte[] cma) cameras[cut] = TrinityAnimationReader.ReadCamera(cma);
                }
                if (kv.Key == Tera)
                {
                    var start = new List<byte[]>();
                    foreach (var t in new[] { "" }.Concat(Enumerable.Range(0, 18).Select(i => i.ToString("D2"))).Append("99"))
                        if (archive.Read($"effect/battle_ej/ej_transform_start{t}/ej_transform_start{t}_0.trsot") is byte[] sot) start.Add(sot);
                    // (the mask's: every shared and per-type object, plus the four masks' own: their appear bursts and camera)
                    var maskStart = new List<byte[]>(start);
                    foreach (var t in new[] { "05", "09", "10", "11" })
                        if (archive.Read($"effect/battle_ej/ej_transform_start{t}_mask/ej_transform_start{t}_mask_0.trsot") is byte[] sot) maskStart.Add(sot);
                    extraScenes = new Dictionary<string, IReadOnlyList<byte[]>> { ["ej_transform01"] = start, ["ej_transform01_mask"] = maskStart, ["ej_transform02"] = start };
                    cameras = new Dictionary<string, TrinityAnimationReader.CameraClip>();
                    for (int c = 1; c <= 9; c++)
                        if (archive.Read($"demo/ej/ej_transform01/ej_transform01_cam_c{c:D3}.trcma") is byte[] cma)
                            cameras[$"ej_transform01_cam_c{c:D3}"] = TrinityAnimationReader.ReadCamera(cma);
                    foreach (var cut in new[] { "c005", "c005_loop", "c006" })
                        if (archive.Read($"demo/ej/ej_transform01_mask/ej_transform01_mask_cam_{cut}.trcma") is byte[] cma)
                            cameras[$"ej_transform01_mask_cam_{cut}"] = TrinityAnimationReader.ReadCamera(cma);
                    // (each trainer's two shots, with the keys their curves need: one a frame, 70 clips would be 2 MB)
                    foreach (var path in File.ReadLines(rest[h + 1]).Select(l => l.Substring(l.IndexOf(' ') + 1).Trim())
                        .Where(p => p.StartsWith("demo/ej/ej_transform02/ej_tr", StringComparison.Ordinal) && p.EndsWith(".trcma", StringComparison.Ordinal)))
                        if (archive.Read(path) is byte[] cma) cameras[Path.GetFileNameWithoutExtension(path)] = TrinityAnimationReader.ReadCamera(cma).Thinned();
                }
                if (kv.Key == TeraDown)
                {
                    var down = new List<byte[]>();
                    foreach (var t in Enumerable.Range(0, 18).Select(i => i.ToString("D2")).Append("99"))
                        if (archive.Read($"effect/battle_ej/ej_transform_down{t}/ej_transform_down{t}_0.trsot") is byte[] sot) down.Add(sot);
                    extraScenes = new Dictionary<string, IReadOnlyList<byte[]>> { ["ej_transform_down"] = down };
                }
                string folder = kv.Key == TeraDown ? TeraDownFolder : kv.Key == Picnic ? "effect/appli/picnic" : kv.Key == Mega ? "ik_demo/ee/m_shinka" : kv.Key == Rogue ? "ik_effect/data/field/m_bousou/cmn" : kv.Key == Raid ? "effect/battle_ej/ej_raid" : kv.Key == Tera ? "demo/ej/ej_transform01"
                    : kv.Key <= -2100 ? $"effect/battle_eb/eb{-2100 - kv.Key:D3}" : kv.Key <= -2000 ? $"effect/battle_etb/etb{-2000 - kv.Key:D3}"
                    : kv.Key <= -1000 ? $"effect/battle_ee/ee{-1000 - kv.Key:D3}" : kv.Key < 0 ? $"effect/battle_es/es{-kv.Key:D3}" : null;
                // (z54: program.local and sphere-mapped coordinates only for the moves' and the battle's own effects; z57, owner
                // 2026-11-24: also the Tera scenes (the cinematic and the Tera faint) and the picnic's; the raid, Mega and evolution
                // scenes stay without. Their switches SV_PROGRAM_LOCALS / SV_SPHERE_UV were retired on 2026-12-01.)
                SvShaderGen.ProgramLocalsHere = SvMoveFx.MovesAndBattle = kv.Key > -3000 || kv.Key == Tera || kv.Key == TeraDown || kv.Key == Picnic;
                string json = SvMoveFx.Export(kv.Key, timelines, scenes, archive.Read, out int count,
                    (path, name, cx, cy) => { if (!textureSources.ContainsKey(name)) textureSources[name] = (path, cx, cy); },
                    (path, name, prim) => { if (!primitiveShapes.ContainsKey(name)) { var shape = FxPrimitiveShape.Analyze(prim); shape.Source = path; primitiveShapes[name] = shape; } },
                    kv.Key == Evolution ? EvolutionFolder + "/sd9110_evolution" : folder, extraScenes, cameras, kv.Key == Picnic ? icons : kv.Key == Rogue ? ZaTalkEffects : kv.Key == BallThrow - 4 ? CatchSuccessExtras : kv.Key == Raid ? RaidDen : kv.Key == Tera ? TeraCrowns : null,
                    kv.Key == Evolution ? new Dictionary<string, string> { ["TARGET_1"] = "ATK", ["TARGET_2"] = "DEF" }
                        : kv.Key == Raid ? new Dictionary<string, string> { ["BG_OBJ_1"] = "ATK" } : null,
                    kv.Key == Evolution ? name => name.StartsWith("eff.", StringComparison.Ordinal) && archive.Read($"{EvolutionFolder}/sd9110_{name.Substring(4)}.ptcl") != null
                        ? $"{EvolutionFolder}/sd9110_{name.Substring(4)}.ptcl" : null : null);
                string file = Path.Combine(outDir, kv.Key == TeraDown ? "tera_down.json" : kv.Key == Picnic ? "picnic.json" : kv.Key == Mega ? "mega.json" : kv.Key == Rogue ? "rogue.json" : kv.Key == Raid ? "raid.json" : kv.Key == Tera ? "tera.json" : kv.Key == Evolution ? "evolution.json"
                    : kv.Key <= -2100 ? $"eb{-2100 - kv.Key:D3}.json" : kv.Key <= -2000 ? $"etb{-2000 - kv.Key:D3}.json"
                    : kv.Key <= -1000 ? $"ee{-1000 - kv.Key:D3}.json" : kv.Key < 0 ? $"es{-kv.Key:D3}.json" : $"{kv.Key:D4}.json");
                // (2026-12-21) tera.json: the scale each of Ogerpon's mask scenes gives its crown object (the mask model and what
                // rides it), as "sceneScale": {"crown11": 0.7, ...}: Violet draws them at that fraction of the Pokemon's scale.
                if (kv.Key == Tera)
                {
                    var scales = new List<string>();
                    foreach (var n in new[] { "05", "09", "10", "11" })
                    {
                        var scene = archive.Read($"effect/battle_ej/ej_{n}_mask/ej_{n}_mask_0.trsot");
                        if (scene == null) continue;
                        foreach (var s in SvSceneObjects.Scales(scene))
                            scales.Add($"\"{s.Key}\":{s.Value.X.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}");
                    }
                    int close = json.LastIndexOf('}');
                    if (scales.Count > 0 && close > 0) json = json.Substring(0, close) + ",\"sceneScale\":{" + string.Join(",", scales) + "}" + json.Substring(close);
                }
                File.WriteAllText(file, json);
                total += json.Length; files++; emitters += count;
            }
            Console.WriteLine($"{files} moves, {emitters} emitters, {total / 1024} KB -> {outDir} ({watch.ElapsedMilliseconds} ms)");

            // Primitive shapes (primitives.json).
            var pw = new JsonWriter(indent: false);
            pw.BeginObject();
            foreach (var kv in primitiveShapes) { pw.Name(kv.Key); kv.Value.Write(pw); }
            pw.EndObject();
            bool merge = za || only.Count > 0; // Z-A's Mega and partial exports add to the tables instead of replacing them
            File.WriteAllText(Path.Combine(outDir, "primitives.json"), merge ? MergeJson(Path.Combine(outDir, "primitives.json"), pw.ToString()) : pw.ToString());
            Console.WriteLine($"{primitiveShapes.Count} primitive shapes ({primitiveShapes.Count(p => p.Value.Kind == "revolution")} round) -> primitives.json");

            // Texture shapes (textures.json): analysed from the first particle file that has each texture.
            var tw = new JsonWriter(indent: false);
            tw.BeginObject();
            var bntxCache = new Dictionary<string, (byte[] bntx, Dictionary<string, int> index)>();
            int analysed = 0;
            foreach (var t in textureSources)
            {
                if (!bntxCache.TryGetValue(t.Value.path, out var entry))
                {
                    var ptcl = VfxbFile.Read(archive.Read(t.Value.path));
                    var bytes = ptcl.Bntx.Count > 0 ? ptcl.Bntx.ToArray() : null;
                    var index = new Dictionary<string, int>();
                    if (bytes != null) for (int i = 0; i < Bntx.Count(bytes); i++) index[Bntx.Name(bytes, i)] = i;
                    bntxCache[t.Value.path] = entry = (bytes, index);
                }
                if (entry.bntx == null || !entry.index.TryGetValue(t.Key, out int at)) continue;
                try
                {
                    var tex = Bntx.Read(entry.bntx, at);
                    var shape = FxTextureShape.Analyze(FxTextureShape.Mask(Bntx.Mapped(tex), tex.Width, tex.Height, tex.Format), tex.Width, tex.Height, t.Value.cx, t.Value.cy);
                    shape.Source = t.Value.path;
                    tw.Name(t.Key);
                    shape.Write(tw);
                    analysed++;
                }
                catch (Exception e) { Console.WriteLine($"{t.Key}: {e.Message}"); }
            }
            tw.EndObject();
            File.WriteAllText(Path.Combine(outDir, "textures.json"), merge ? MergeJson(Path.Combine(outDir, "textures.json"), tw.ToString()) : tw.ToString());
            Console.WriteLine($"{analysed}/{textureSources.Count} texture shapes -> textures.json ({watch.ElapsedMilliseconds} ms)");

            // The battle's own views while a move is chosen (world/data/battle/waitCamera: per battle kind, per the two
            // Pokemon's size classes, the framing of the player's Pokemon with the foe and its trainer kept in the picture),
            // decoded through its .bfbs schema as battlecamera.json (PokeSim's StagePresenter.Arena).
            // Every model's size class (.trpokecfg field 0) by National Dex number and form: what the game picks the timelines'
            // PokeSizeCategory objects and the waiting views by (SvPokeSizes; PokeSim's StagePresenter.SizeClass). Legends Z-A's
            // run writes its own file beside it (its Megas).
            WritePokeSizes(archive, outDir);
            const string WaitCamera = "world/data/battle/waitCamera/waitCamera_array";
            byte[] waitSchema = archive.Read(WaitCamera + ".bfbs"), waitData = archive.Read(WaitCamera + ".bin");
            if (waitSchema != null && waitData != null)
            {
                File.WriteAllText(Path.Combine(outDir, "battlecamera.json"), BfbsSchema.ToJson(new BfbsSchema(waitSchema).Decode(waitData)));
                Console.WriteLine("battle views -> battlecamera.json");
            }
            break;
        }

        case "pokesizes": // pokesizes --out <dir>: every model's size class (.trpokecfg field 0) as <dir>/pokesizes.json (Legends Z-A: pokesizes-legends-za.json), as movefx writes it
        {
            int o = rest.IndexOf("--out");
            string outDir = Path.GetFullPath(o >= 0 ? rest[o + 1] : ".");
            Directory.CreateDirectory(outDir);
            WritePokeSizes(archive, outDir);
            break;
        }

        }
        return 0;
    }

    // An existing JSON object file with the entries of another added (existing names kept): Legends Z-A's effects join
    // Scarlet/Violet's textures.json / primitives.json instead of replacing them.
    // pokesizes.json (Scarlet/Violet) or pokesizes-<game>.json (another game's catalog) in outDir: SvPokeSizes.
    static void WritePokeSizes(TrinityArchive archive, string outDir)
    {
        var catalog = SvCatalog.Open(archive.Read);
        if (catalog == null) return;
        var personalData = archive.Read(SvPersonal.Path);
        var personal = personalData != null ? new SvPersonal(personalData, SvPersonal.FieldShift(catalog.Game)) : null;
        string name = catalog.Game == "scarlet-violet" ? "pokesizes.json" : $"pokesizes-{catalog.Game}.json";
        File.WriteAllText(Path.Combine(outDir, name), SvPokeSizes.Build(catalog, personal, archive.Read, catalog.Game));
        Console.WriteLine($"size classes -> {name}");
    }

    static string MergeJson(string existingFile, string added)
    {
        if (!File.Exists(existingFile)) return added;
        var into = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(existingFile)).AsObject();
        var more = System.Text.Json.Nodes.JsonNode.Parse(added).AsObject();
        foreach (var kv in more.ToList())
            if (!into.ContainsKey(kv.Key)) { more.Remove(kv.Key); into[kv.Key] = kv.Value; }
        return into.ToJsonString();
    }
}
