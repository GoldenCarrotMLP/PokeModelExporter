// swsh-fxmodel [--swsh <Games/sword-shield>] <bin path of a .gfbmdl> [--out <file.glb>]
//   A Sword/Shield move scene model (battle/waza/model/...) as the engine converts it (SwshEffectModel): prints its bones,
//   meshes and materials, and the GLB with --out.

using System;
using System.Collections.Generic;
using System.IO;
using PokeModelExporter.Sword;

static class SwshFxModelCommand
{
    public static int Run(List<string> rest, string swshFolder, string oodlePath)
    {
        int o = rest.IndexOf("--out"), s = rest.IndexOf("--swsh");
        string path = null;
        for (int i = 1; i < rest.Count; i++) if (i != o + 1 && i != s + 1 && !rest[i].StartsWith("--")) { path = rest[i]; break; }
        if (path == null) { Console.Error.WriteLine("swsh-fxmodel [--swsh <folder>] <battle/waza/model/x/x.gfbmdl> [--out <file.glb>]"); return 1; }
        using var source = SwshSource.TryOpen(swshFolder, oodlePath);
        if (source == null) { Console.Error.WriteLine($"No Sword/Shield files under {swshFolder}"); return 1; }
        foreach (var line in SwshEffectModel.Describe(source.ReadParticle, path)) Console.WriteLine(line);
        if (o < 0) return 0;
        var glb = SwshEffectModel.Export(source.ReadParticle, path, Console.WriteLine);
        if (glb == null) { Console.Error.WriteLine("not exported"); return 1; }
        File.WriteAllBytes(rest[o + 1], glb);
        Console.WriteLine($"{rest[o + 1]}: {glb.Length / 1024} KB");
        return 0;
    }
}
