// Ultra Sun/Moon (3DS) Pokemon commands.
//   usum-model <ultra-sun-moon RomFS> <dex> [form] [gender] [--shiny] [--zmoves <species name>] --out <dir>
//       a Pokemon's model as model.glb + actor.json (CtrPokemon.Export, the converter PokeSim uses, but with no
//       Scarlet/Violet donor and Z-Move clips only with --zmoves). The first argument is the extracted RomFS (the folder holding a/0/9/4)
//       or a folder with it in update/RomFS, base/RomFS or RomFS.
//       --zmoves <name>: also the motions of the exclusive Z-Move that species name owns (e.g. Pikachu, Decidueye).
//   usum-stage <ultra-sun-moon RomFS> <background, e.g. btl_G_4t_1> --out <file.glb>   a battle background as a static GLB (UsumStage)
//   usum-stages <ultra-sun-moon RomFS> [--swsh <sword-shield folder>] [--out <file.json>]   the stage list (every btl_G_* of a/0/8/1),
//       SwshStages' format with game "usum"; the floors measured at Sword/Shield's battle places when --swsh is given
//   usum-bgs <ultra-sun-moon RomFS>   every a/0/8/1 entry: its model, kind and filled slots (research)

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Ctr;

static class UsumCommands
{
    public static int Model(List<string> rest)
    {
        int outAt = rest.IndexOf("--out"), z = rest.IndexOf("--zmoves");
        if (rest.Count < 3 || outAt < 0 || outAt + 1 >= rest.Count || (z >= 0 && z + 1 >= rest.Count))
        {
            Console.Error.WriteLine("usage: usum-model <ultra-sun-moon RomFS> <dex> [form] [gender] [--shiny] [--zmoves <species name>] --out <dir>");
            return 1;
        }
        string root = rest[1];
        using var source = UsumZClips.Source.TryOpen(root) ?? UsumZClips.Source.TryOpen(FindRomFs(root));
        if (source == null) { Console.Error.WriteLine("no Ultra Sun/Moon RomFS (a/0/9/4, a/0/8/7, a/0/8/8) in " + root); return 1; }

        var numbers = new List<int>();
        for (int i = 2; i < rest.Count && numbers.Count < 3 && int.TryParse(rest[i], out int n); i++) numbers.Add(n);
        if (numbers.Count == 0) { Console.Error.WriteLine("no dex number"); return 1; }
        int dex = numbers[0], form = numbers.Count > 1 ? numbers[1] : 0, gender = numbers.Count > 2 ? numbers[2] : 0;
        bool shiny = rest.Contains("--shiny");

        int entry = CtrPokemon.Entry(source, dex, form, gender);
        if (!CtrPokemon.HasModel(source, entry) && gender == 1) entry = CtrPokemon.Entry(source, dex, form, 0);
        if (!CtrPokemon.HasModel(source, entry))
        {
            Console.Error.WriteLine(entry < 0
                ? $"#{dex} form {form}: Ultra Sun/Moon has no model for it (not in its model table)"
                : $"#{dex} form {form}: Ultra Sun/Moon has no model of its own for it (entry {entry} is a placeholder)");
            return 1;
        }
        var (stats, types) = CtrPokemon.Personal(source, dex, form);
        Console.WriteLine($"#{dex} form {form} gender {gender}: entry {entry}" + (types != null ? $", {string.Join("/", types)}, stats {string.Join("/", stats)}" : ""));

        var extend = z >= 0 ? source.ExtendFor(rest[z + 1], Console.WriteLine) : null;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = CtrPokemon.Export(source, dex, form, gender, shiny, null, extend, Console.WriteLine);
        if (result == null) { Console.Error.WriteLine($"#{dex} form {form}: entry {entry} could not be read"); return 1; }

        string dir = rest[outAt + 1];
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "model.glb"), result.Glb);
        File.WriteAllText(Path.Combine(dir, "actor.json"), result.ActorManifest);
        foreach (var note in result.Notes) Console.WriteLine("  note: " + note);
        Console.WriteLine($"{result.ModelName}: {result.Model.Meshes.Count} meshes, {result.Model.Nodes.Count} nodes, {result.Model.Animations.Count} clips ({string.Join(", ", result.Model.Animations.Select(a => a.Name))}); {result.Glb.Length / 1024} KB in {watch.ElapsedMilliseconds} ms -> {dir}");
        return 0;
    }

    // A folder holding the RomFS one level down (update/RomFS, base/RomFS, RomFS), as PokeSim's games folder has it.
    static string FindRomFs(string folder)
    {
        foreach (var sub in new[] { "update", "base", "" })
            foreach (var romfs in new[] { Path.Combine(folder, sub, "RomFS"), Path.Combine(folder, sub, "romfs") })
                if (File.Exists(Path.Combine(romfs, "a", "0", "9", "4"))) return romfs;
        return null;
    }

    public static int Stage(List<string> rest)
    {
        string romfs = FindRomFs(rest[1]) ?? rest[1];
        var garc = File.ReadAllBytes(Path.Combine(romfs, UsumStage.Garc));
        switch (rest[0])
        {
            case "usum-stage":
            {
                int o = rest.IndexOf("--out");
                var glb = UsumStage.Export(garc, rest[2], Console.WriteLine) ?? throw new InvalidOperationException("no background " + rest[2]);
                File.WriteAllBytes(rest[o + 1], glb);
                Console.WriteLine($"{rest[2]}: {glb.Length / 1024} KB");
                return 0;
            }
            case "usum-stages":
            {
                int sw = rest.IndexOf("--swsh"), o = rest.IndexOf("--out");
                PokeModelExporter.Sword.SwshStage table = null;
                if (sw >= 0)
                {
                    string folder = rest[sw + 1].TrimEnd('/', '\\'), parent = Path.GetDirectoryName(folder);
                    string oodle = parent == null ? null : Directory.GetFiles(parent, "oo2core_*_win64.dll").FirstOrDefault(); // (the games folder's, README step 5b)
                    var game = PokeModelExporter.Sword.SwshGame.TryOpen(folder, oodle) ?? throw new InvalidOperationException("no Sword/Shield files in " + rest[sw + 1]);
                    table = PokeModelExporter.Sword.SwshStage.TryRead(game);
                }
                var stages = UsumStage.Build(garc, table, Console.WriteLine);
                foreach (var st in stages)
                    Console.WriteLine($"usum:{UsumStage.ModelOf(st.Area)}	{st.Triangles} floor triangles	box {st.BoxMin} .. {st.BoxMax}	" + string.Join(" ", st.Floors.Select(f => $"{f.Place}={(f.Floor == null ? "-" : f.Floor.Value.ToString("0.00"))}")) + "	" + string.Join(" ", st.Issues.Select(i => i.Kind + ":" + i.Place)));
                if (o >= 0) File.WriteAllText(rest[o + 1], UsumStage.ToJson(stages, "cli"));
                return 0;
            }
            case "usum-loop": // usum-loop <romfs> <model>: the looping clip's (slot 1) UV tracks, each channel's keys (research: the water's scroll)
            {
                var g = Garc.Read(garc);
                int at = UsumStage.Names(g).IndexOf(rest[2]);
                if (at < 0) { Console.WriteLine("no background " + rest[2]); return 1; }
                var slots = UsumStage.Slots(Lz11.Maybe(g[at][0]));
                if (slots == null || slots.Count < 2 || !GfMotion.IsMotion(slots[1])) { Console.WriteLine("no looping clip"); return 0; }
                var m = GfMotion.Read(slots[1]);
                Console.WriteLine($"{rest[2]}: {m.FrameCount} frames, loop {m.Loop}, {m.Uvs.Count} UV tracks, {m.Colors.Count} colour tracks");
                string[] ch = { "su", "sv", "rot", "tu", "tv" };
                foreach (var u in m.Uvs)
                    for (int k = 0; k < 5; k++)
                    {
                        var c = u.Channels[k];
                        if (c == null || !c.Animated) continue;
                        Console.WriteLine($"  {u.Material} unit {u.Unit} {ch[k]}: " + (c.Frames == null ? "constant " + c.Constant : string.Join(" ", Enumerable.Range(0, c.Frames.Length).Select(i => $"{c.Frames[i]}:{c.Values[i]:0.####}/{c.Slopes[i]:0.#####}"))));
                    }
                return 0;
            }
            case "usum-bgs":
            {
                var g = Garc.Read(garc);
                var names = UsumStage.Names(g);
                for (int i = 0; i < g.Count; i++)
                {
                    var slots = UsumStage.Slots(Lz11.Maybe(g[i][0]));
                    var filled = slots == null ? "" : string.Join(",", Enumerable.Range(0, slots.Count).Where(k => slots[k].Length > 0));
                    Console.WriteLine($"{i}	{names[i] ?? "(light environment)"}	slots {filled}");
                }
                return 0;
            }
        }
        return 1;
    }
}
