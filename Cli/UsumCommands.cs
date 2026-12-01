// Ultra Sun/Moon (3DS) Pokemon commands.
//   usum-model <ultra-sun-moon RomFS> <dex> [form] [gender] [--shiny] [--zmoves <species name>] --out <dir>
//       a Pokemon's model as model.glb + actor.json (CtrPokemon.Export, the converter PokeSim uses, but with no
//       Scarlet/Violet donor and Z-Move clips only with --zmoves). The first argument is the extracted RomFS (the folder holding a/0/9/4)
//       or a folder with it in update/RomFS, base/RomFS or RomFS.
//       --zmoves <name>: also the motions of the exclusive Z-Move that species name owns (e.g. Pikachu, Decidueye).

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
}
