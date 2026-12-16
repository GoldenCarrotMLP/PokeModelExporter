// trainers-swsh / trainers-lgpe --dex <dex.json> --out <file.json> [--swsh <folder> | --lgpe <folder>] [--scenes <list.json>]:
// Sword/Shield's or Let's Go's trainers (GfTrainerImport) in PokeSim's trainer format, names in Showdown's from PokeSim's
// dex.json (Boss Rush). The game folder defaults to <games>/sword-shield, or the Let's Go folder under <games>
// (LgpeGame.FindFolder). --scenes: the bosses' pre-battle talk by script text label (any JSON whose objects carry
// "lines": { "gym01l_01": { "scene": ["<script text file>", ["<label>", ...]] } }, e.g. PokeSim's
// Assets/Data/BossRush/swsh.json); the words are decoded from the game's script text into lines.startScene.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Formats;
using PokeModelExporter.Sword;

public static class GfTrainersCommand
{
    public static int Run(List<string> rest, string games)
    {
        bool swsh = rest[0] == "trainers-swsh";
        int dx = rest.IndexOf("--dex"), o = rest.IndexOf("--out"), g = rest.IndexOf(swsh ? "--swsh" : "--lgpe"), sc = rest.IndexOf("--scenes");
        if (dx < 0 || o < 0) { Console.Error.WriteLine(rest[0] + " --dex <dex.json> --out <file.json> [" + (swsh ? "--swsh" : "--lgpe") + " <game folder>]"); return 1; }
        string folder = g >= 0 ? rest[g + 1] : swsh ? Path.Combine(games, "sword-shield") : LgpeGame.FindFolder(games);
        Func<string, byte[]> read;
        if (swsh)
        {
            var game = SwshGame.TryOpen(folder, null);
            if (game == null) { Console.Error.WriteLine("no Sword/Shield files in " + folder); return 1; }
            read = game.Read;
        }
        else
        {
            var game = folder != null ? LgpeGame.TryOpen(folder) : null;
            if (game == null) { Console.Error.WriteLine("no Let's Go files in " + (folder ?? games)); return 1; }
            read = game.Read;
        }

        var species = new Dictionary<(int, int), string>();
        var moves = new Dictionary<int, string>();
        var items = new Dictionary<string, string>();
        var abilities = new Dictionary<string, string>();
        var stones = new Dictionary<string, string>(); // a Mega's species name -> its stone's name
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
                    foreach (var pair in st.Value.EnumerateObject())
                        if (items.TryGetValue(st.Name, out var stone) && pair.Value.GetString() is string mega && !stones.ContainsKey(mega)) stones[mega] = stone;
        }
        static string ToId(string s) => new string(s.Normalize(System.Text.NormalizationForm.FormD).ToLowerInvariant().Where(c => c >= 'a' && c <= 'z' || c >= '0' && c <= '9').ToArray());

        var import = new GfTrainerImport(swsh ? GfTrainerImport.Game.SwordShield : GfTrainerImport.Game.LetsGo, read,
            // (a form Showdown has no entry for is its base species, as the other readers do)
            (national, form) => species.TryGetValue((national, form), out var id) ? id : species.TryGetValue((national, 0), out var baseId) ? baseId : null,
            move => moves.TryGetValue(move, out var name) ? name : null,
            english => items.TryGetValue(ToId(english), out var name) ? name : null,
            english => abilities.TryGetValue(ToId(english), out var name) ? name : null,
            mega => stones.TryGetValue(mega, out var stone) ? stone : null);
        if (sc >= 0) import.Scenes = ReadScenes(rest[0], rest[sc + 1]);
        var result = import.Run();
        string outFile = Path.GetFullPath(rest[o + 1]);
        Directory.CreateDirectory(Path.GetDirectoryName(outFile));
        File.WriteAllText(outFile + ".tmp", BfbsSchema.ToJson(result, indent: false) + "\n"); // (LF on every machine)
        File.Move(outFile + ".tmp", outFile, true);
        foreach (var line in import.Log) Console.WriteLine(line);
        Console.WriteLine($"{rest[0]} -> {outFile}");
        return 0;
    }

    // Every "lines" object anywhere in the file: trainer id -> its scene ["<script text file>", ["<label>", ...]].
    static Dictionary<string, GfTrainerImport.Scene> ReadScenes(string command, string path)
    {
        var result = new Dictionary<string, GfTrainerImport.Scene>(StringComparer.Ordinal);
        if (!File.Exists(path)) { Console.WriteLine($"{command}: no scene list at {path}"); return result; }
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
                        if (tr.Value.ValueKind != System.Text.Json.JsonValueKind.Object || !tr.Value.TryGetProperty("scene", out var s)
                            || s.ValueKind != System.Text.Json.JsonValueKind.Array || s.GetArrayLength() != 2
                            || s[0].ValueKind != System.Text.Json.JsonValueKind.String || s[1].ValueKind != System.Text.Json.JsonValueKind.Array) continue;
                        var scene = new GfTrainerImport.Scene { File = s[0].GetString() };
                        foreach (var label in s[1].EnumerateArray()) if (label.ValueKind == System.Text.Json.JsonValueKind.String) scene.Labels.Add(label.GetString());
                        result[tr.Name] = scene;
                    }
                }
                else Walk(prop.Value);
            }
        }
        Walk(doc.RootElement);
        Console.WriteLine($"{command}: pre-battle scenes for {result.Count} trainers from {path}");
        return result;
    }
}
