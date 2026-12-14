// za-trainers --hashes <legends-za hashes_inside_fd.txt> --dex <dex.json> --out <file.json> (with --game <legends-za folder>):
// Legends Z-A's trainers (ZaTrainerImport) in PokeSim's trainer format: teams, classes, names and battle lines, the event
// battle area each fight happens in. Called through GameDataCommands (README "Game data").

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Formats;
using PokeModelExporter.Scarlet;

public static class ZaTrainersCommand
{
    public static int Run(TrinityArchive archive, List<string> rest)
    {
        int h = rest.IndexOf("--hashes"), dx = rest.IndexOf("--dex"), o = rest.IndexOf("--out");
        if (h < 0 || dx < 0 || o < 0) { Console.Error.WriteLine("za-trainers --hashes <list> --dex <dex.json> --out <file.json> (--game <legends-za folder>)"); return 1; }
        var catalog = SvCatalog.Open(archive.Read);
        if (catalog?.Game != "legends-za") { Console.Error.WriteLine("za-trainers: the game folder isn't Legends Z-A's (--game)"); return 1; }

        var ids = new Dictionary<(int, int), string>();
        var moves = new Dictionary<int, string>();
        var items = new Dictionary<string, string>();
        var abilities = new Dictionary<string, string>();
        var megaStones = new HashSet<string>(StringComparer.Ordinal);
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
            // (dex.json's megaStones: Showdown item name -> the Mega it makes)
            if (doc.RootElement.TryGetProperty("megaStones", out var stones) && stones.ValueKind == System.Text.Json.JsonValueKind.Object)
                foreach (var st in stones.EnumerateObject()) { megaStones.Add(st.Name); if (items.TryGetValue(ToId(st.Name), out var shown)) megaStones.Add(shown); }
        }
        static string ToId(string s) => new string(s.Normalize(System.Text.NormalizationForm.FormD).ToLowerInvariant().Where(c => c >= 'a' && c <= 'z' || c >= '0' && c <= '9').ToArray());

        var personal = new SvPersonal(archive.Read(SvPersonal.Path), SvPersonal.FieldShift(catalog.Game));
        var nationalOf = new Dictionary<int, int>();
        for (int national = 1; national <= 1025; national++)
        {
            int internalNo = personal.CatalogSpecies(national, 0);
            if (internalNo > 0 && !nationalOf.ContainsKey(internalNo)) nationalOf[internalNo] = national;
        }
        var files = File.ReadLines(rest[h + 1]).Select(l => l.Split(' ')).Where(p => p.Length >= 2).Select(p => p[1].Trim()).ToList();
        var import = new ZaTrainerImport(archive.Read, personal, internalNo => nationalOf.TryGetValue(internalNo, out int nat) ? nat : 0,
            // (a form Showdown has no entry for is its base species, as the raids and Scarlet/Violet's trainers)
            (national, form) => ids.TryGetValue((national, form), out var id) ? id : ids.TryGetValue((national, 0), out var baseId) ? baseId : null,
            move => moves.TryGetValue(move, out var name) ? name : null,
            english => items.TryGetValue(ToId(english), out var name) ? name : null,
            english => abilities.TryGetValue(ToId(english), out var name) ? name : null,
            files, item => megaStones.Contains(item));
        var result = import.Run();
        string outFile = Path.GetFullPath(rest[o + 1]);
        Directory.CreateDirectory(Path.GetDirectoryName(outFile));
        File.WriteAllText(outFile + ".tmp", BfbsSchema.ToJson(result, indent: false) + "\n"); // (LF on every machine)
        File.Move(outFile + ".tmp", outFile, true);
        foreach (var line in import.Log) Console.WriteLine(line);
        Console.WriteLine($"za-trainers -> {outFile}");
        return 0;
    }
}
