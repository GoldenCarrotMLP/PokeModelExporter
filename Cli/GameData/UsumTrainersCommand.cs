// trainers-usum --dex <dex.json> --out <file.json> [--usum <RomFS folder>]: Ultra Sun/Moon's trainers (UsumTrainerImport) in
// PokeSim's trainer format, names in Showdown's from PokeSim's dex.json (Boss Rush). The RomFS defaults to the one under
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
        int dx = rest.IndexOf("--dex"), o = rest.IndexOf("--out"), g = rest.IndexOf("--usum");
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
        var result = import.Run();
        string outFile = Path.GetFullPath(rest[o + 1]);
        Directory.CreateDirectory(Path.GetDirectoryName(outFile));
        File.WriteAllText(outFile + ".tmp", BfbsSchema.ToJson(result, indent: false) + "\n"); // (LF on every machine)
        File.Move(outFile + ".tmp", outFile, true);
        foreach (var line in import.Log) Console.WriteLine(line);
        Console.WriteLine($"trainers-usum -> {outFile}");
        return 0;
    }
}
