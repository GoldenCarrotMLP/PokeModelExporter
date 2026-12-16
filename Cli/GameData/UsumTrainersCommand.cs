// trainers-usum --dex <dex.json> --out <file.json> [--usum <RomFS folder>] [--lines <list.json>]: Ultra Sun/Moon's trainers
// (UsumTrainerImport) in PokeSim's trainer format, names in Showdown's from PokeSim's dex.json (Boss Rush). --lines: a list
// of battle line numbers per trainer (any JSON whose objects carry "lines": { "tr023": { "lose": 32, "start": [127, 8],
// "scene": [127, [2, 3, 8]] } }; scene: the pre-battle talk, story file and the boss's lines in it -> lines.startScene),
// e.g. PokeSim's Assets/Data/BossRush/usum.json); their words are decoded from the game's text. The RomFS defaults to the one under
// <games>/ultra-sun-moon (UsumTrainerImport.FindRomFs). Without one it says so and writes nothing (exit 0: a host without
// the game has no Ultra Sun/Moon bosses, not a failed conversion).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Ctr;
using PokeModelExporter.Formats;

public static class UsumTrainersCommand
{
    public static int Run(List<string> rest, string games)
    {
        int dx = rest.IndexOf("--dex"), o = rest.IndexOf("--out"), g = rest.IndexOf("--usum"), ln = rest.IndexOf("--lines");
        if (dx < 0 || o < 0) { Console.Error.WriteLine("trainers-usum --dex <dex.json> --out <file.json> [--usum <RomFS folder>]"); return 1; }
        string romfs = g >= 0 ? rest[g + 1] : UsumTrainerImport.FindRomFs(games);
        if (romfs == null || !File.Exists(Path.Combine(romfs, "a", "1", "0", "6")))
        {
            Console.WriteLine("trainers-usum: no Ultra Sun/Moon RomFS in " + (romfs ?? Path.Combine(games, "ultra-sun-moon")) + " (nothing written)");
            return 0;
        }

        var species = new Dictionary<(int, int), string>();
        var moves = new Dictionary<int, string>();
        var items = new Dictionary<string, string>();
        var abilities = new Dictionary<string, string>();
        var stones = new HashSet<string>(StringComparer.Ordinal);
        using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(rest[dx + 1])))
        {
            var root = doc.RootElement;
            foreach (var sp in root.GetProperty("species").EnumerateObject())
            {
                int num = sp.Value.TryGetProperty("num", out var n) ? n.GetInt32() : 0;
                int forme = sp.Value.TryGetProperty("formeIndex", out var fi) ? fi.GetInt32() : 0;
                string name = sp.Value.TryGetProperty("name", out var nm) ? nm.GetString() : sp.Name;
                if (num > 0 && !species.ContainsKey((num, forme))) species[(num, forme)] = name;
            }
            foreach (var mv in root.GetProperty("moves").EnumerateObject())
            {
                int num = mv.Value.TryGetProperty("num", out var n) ? n.GetInt32() : 0;
                string name = mv.Value.TryGetProperty("name", out var nm) ? nm.GetString() : null;
                // (Max and G-Max moves share numbers with nothing a trainer knows; skip them so the plain move wins)
                if (num > 0 && name != null && !moves.ContainsKey(num) && !mv.Name.StartsWith("max", StringComparison.Ordinal) && !mv.Name.StartsWith("gmax", StringComparison.Ordinal)) moves[num] = name;
            }
            foreach (var it in root.GetProperty("items").EnumerateObject()) items[it.Name] = it.Value.GetString();
            foreach (var ab in root.GetProperty("abilities").EnumerateObject())
                if (ab.Value.TryGetProperty("name", out var nm)) abilities[ab.Name] = nm.GetString();
            if (root.TryGetProperty("megaStones", out var megaStones))
                foreach (var st in megaStones.EnumerateObject())
                    if (items.TryGetValue(st.Name, out var stone)) stones.Add(stone);
        }
        static string ToId(string s) => new string(s.Normalize(System.Text.NormalizationForm.FormD).ToLowerInvariant().Where(c => c >= 'a' && c <= 'z' || c >= '0' && c <= '9').ToArray());

        var import = new UsumTrainerImport(romfs,
            // (a form Showdown has no entry for is its base species, as the other readers do)
            (national, form) => species.TryGetValue((national, form), out var id) ? id : species.TryGetValue((national, 0), out var baseId) ? baseId : null,
            move => moves.TryGetValue(move, out var name) ? name : null,
            english => items.TryGetValue(ToId(english), out var name) ? name : null,
            english => abilities.TryGetValue(ToId(english), out var name) ? name : null,
            item => stones.Contains(item));
        if (ln >= 0) import.BattleLines = ReadLines(rest[ln + 1]);
        var result = import.Run();
        string outFile = Path.GetFullPath(rest[o + 1]);
        Directory.CreateDirectory(Path.GetDirectoryName(outFile));
        File.WriteAllText(outFile + ".tmp", BfbsSchema.ToJson(result, indent: false) + "\n"); // (LF on every machine)
        File.Move(outFile + ".tmp", outFile, true);
        foreach (var line in import.Log) Console.WriteLine(line);
        Console.WriteLine($"trainers-usum -> {outFile}");
        return 0;
    }

    // Every "lines" object anywhere in the file: trainer id (tr<index>) -> lose line, start [file, line].
    static Dictionary<int, UsumTrainerImport.BattleLine> ReadLines(string path)
    {
        var result = new Dictionary<int, UsumTrainerImport.BattleLine>();
        if (!File.Exists(path)) { Console.WriteLine("trainers-usum: no line list at " + path); return result; }
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        void Walk(System.Text.Json.JsonElement e)
        {
            if (e.ValueKind == System.Text.Json.JsonValueKind.Array) { foreach (var x in e.EnumerateArray()) Walk(x); return; }
            if (e.ValueKind != System.Text.Json.JsonValueKind.Object) return;
            foreach (var prop in e.EnumerateObject())
            {
                if (prop.Name == "lines" && prop.Value.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    foreach (var tr in prop.Value.EnumerateObject())
                    {
                        if (!tr.Name.StartsWith("tr", StringComparison.Ordinal) || !int.TryParse(tr.Name.Substring(2), out int index)) continue;
                        var line = new UsumTrainerImport.BattleLine();
                        if (tr.Value.TryGetProperty("lose", out var lose) && lose.ValueKind == System.Text.Json.JsonValueKind.Number) line.Lose = lose.GetInt32();
                        if (tr.Value.TryGetProperty("start", out var start) && start.ValueKind == System.Text.Json.JsonValueKind.Array && start.GetArrayLength() == 2)
                        {
                            line.StartFile = start[0].GetInt32();
                            line.StartLine = start[1].GetInt32();
                        }
                        if (tr.Value.TryGetProperty("scene", out var scene) && scene.ValueKind == System.Text.Json.JsonValueKind.Array && scene.GetArrayLength() == 2
                            && scene[0].ValueKind == System.Text.Json.JsonValueKind.Number && scene[1].ValueKind == System.Text.Json.JsonValueKind.Array)
                        {
                            line.SceneFile = scene[0].GetInt32();
                            foreach (var n in scene[1].EnumerateArray()) if (n.ValueKind == System.Text.Json.JsonValueKind.Number) line.SceneLines.Add(n.GetInt32());
                        }
                        result[index] = line;
                    }
                }
                else Walk(prop.Value);
            }
        }
        Walk(doc.RootElement);
        Console.WriteLine($"trainers-usum: battle lines for {result.Count} trainers from {path}");
        return result;
    }
}
