using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Sword
{
    // Sword/Shield's flames (2026-12-24, a player's report: "Rapidash's fire needs to be looked at on the browser": the manes were solid
    // white, their materials' textures left out). Five models have them: Ponyta's, Rapidash's and Centiskorch's manes, G-Max
    // Centiskorch's whiskers and G-Max Duraludon's smoke. Each flame is two meshes:
    //   the mask (PokeFireMaskShader1; Duraludon's PokeSmokeMaskShader1): never drawn, it says where the flame is: the game renders
    //     it to a picture of its own, its number (MatLinkID) where its shape is solid: Mask0 + Mask1 above DiscardValue, the two
    //     textures sliding along the mane at their own speeds;
    //   the core (PokeFireCoreShader1), a hull round it: drawn only on the pixels that carry its number, unlit:
    //     k = min(1, Lerp.r + (Blend0 + Blend1) x (1 - Lerp.a)), colour = lerp(BaseColor, LayerColor, k) (+ a rim), the pair of colours
    //     picked by ColorLerpValue (a shiny's: 1), the two streak textures sliding too.
    // [data: the programs' own text in the materials' .bnsh_fsh, `swsh-program`; every texture is read at (uv - translate) x scale, v up.
    // The colours are linear numbers: Centiskorch's flame in the owner's footage is (240, 192-208, 16-48), BaseColor0 (0.871, 0.617, 0)
    // read as linear is (240, 206, 0).] The slides are material tracks of the loop01 clip, each at one even speed, so the speeds are
    // written; Duraludon's puff steps through eight pictures instead (its times are written).
    // What PokeSim draws them with: Resources/Shaders/SwshFlame.shader (the numbers in the stencil).
    public static class SwshFlames
    {
        // In the stamp of the models that have flames, and only theirs (PokeSim's GameModels.SwshStampOf): bump when what this writes changes.
        public const int Version = 1;
        public static bool Has(int species, bool gmax) => species == 851 || (gmax ? species == 884 : species == 77 || species == 78);

        public const string Mask = "SwshFlameMask", Core = "SwshFlameCore";

        // The loop clip's slides.
        public sealed class Loop
        {
            List<SwshReaders.MaterialChannel> _tracks;
            float _fps;
            public float Seconds { get; private set; }

            public static Loop Of(SwshPack pack)
            {
                if (!pack.Clips.TryGetValue("loop01", out var entry)) return null;
                var data = pack.Archive.Read(entry);
                var clip = SwshReaders.ReadClip(data, "loop01");
                float fps = clip.FramesPerSecond > 0 ? clip.FramesPerSecond : 60;
                return new Loop { _tracks = SwshReaders.ReadMaterialTracks(data).Where(t => t.Kind == "value" && t.X != null && t.X.Values.Length > 1).ToList(), _fps = fps, Seconds = Math.Max(1, clip.FrameCount - 1) / fps };
            }

            Keys<float> Of(string material, string parameter) => _tracks.FirstOrDefault(t => t.Material == material && t.Name == parameter)?.X;

            // A slide's speed, a second: the one most of the loop runs at (0: it stands, or steps). The clip starts it over on its way
            // (Rapidash's mask runs 0 to -1 eight times in its 8 s): whole textures, which show nowhere since they repeat. (One of
            // Ponyta's rests for the last sixth of its loop; here it runs on.)
            public float Speed(string material, string parameter)
            {
                var k = Of(material, parameter);
                if (k == null) return 0;
                var runs = new List<(float Rate, float Frames)>();
                for (int i = 1; i < k.Values.Length; i++)
                    if (Math.Abs(k.Values[i] - k.Values[i - 1]) < 0.3f && k.Times[i] > k.Times[i - 1])
                        runs.Add(((k.Values[i] - k.Values[i - 1]) / (k.Times[i] - k.Times[i - 1]), k.Times[i] - k.Times[i - 1]));
                float all = runs.Sum(r => r.Frames), before = 0;
                foreach (var run in runs.OrderBy(r => r.Rate))
                    if ((before += run.Frames) >= all / 2)
                        return runs.Where(r => Math.Abs(r.Rate - run.Rate) <= 0.1f * Math.Abs(run.Rate) + 1e-5f).Sum(r => r.Frames) >= all / 2 ? run.Rate * _fps : 0;
                return 0;
            }

            // A stepped slide: when (seconds into the loop) it moves on by `size` (at most eight steps); null: not one.
            public float[] Steps(string material, string parameter, out float size)
            {
                size = 0;
                var k = Of(material, parameter);
                if (k == null || Speed(material, parameter) != 0) return null;
                var times = new List<float>();
                for (int i = 1; i < k.Values.Length; i++)
                {
                    float step = k.Values[i] - k.Values[i - 1];
                    if (Math.Abs(step) < 1e-4f) continue;
                    if (size == 0) size = step;
                    times.Add(k.Times[i] / _fps);
                }
                return times.Count > 0 && times.Count <= 8 ? times.ToArray() : null;
            }
        }

        // A flame material's numbers and textures into the GLB's extras; false: not a flame. keep: a texture by its file, kept as the
        // game has it (its name in the GLB; null: the game's placeholder, or missing).
        internal static bool Write(SwshModelReader.Material m, MaterialData data, MaterialMapping map, Func<string, string> keep, Loop loop)
        {
            bool smoke = m.Shader == "PokeSmokeMaskShader1", mask = smoke || m.Shader == "PokeFireMaskShader1";
            if (!mask && m.Shader != "PokeFireCoreShader1") return false;
            data.Shader = mask ? Mask : Core;
            data.Floats["FlameLink"] = m.Value("MatLinkID", 0);
            data.Floats["DiscardValue"] = m.Values.TryGetValue("DiscardValuie", out var cut) ? cut : m.Value("DiscardValue", 0.85f); // (the files' own spelling)

            void Texture(string sampler, string slot)
            {
                if (!(keep(m.Texture(sampler)) is string file)) return;
                data.Textures[slot] = file;
                map.Maps[slot] = file;
            }
            // One of the two sliding textures: its scale and translation, and the speed of the translation.
            void Slide(int at, string name)
            {
                float V(string p, float d) => m.Value(name + p, d);
                float S(string p) => loop?.Speed(m.Name, name + p) ?? 0;
                data.Colors["Flame" + at] = new Vector4(V("UVScaleU", 1), V("UVScaleV", 1), V("UVTranslateU", 0), V("UVTranslateV", 0));
                data.Colors["FlameSpeed" + at] = new Vector4(S("UVTranslateU"), S("UVTranslateV"), 0, 0);
            }
            if (smoke)
            {
                // (its picture is read at uv + trans: a sheet of eight puffs side by side)
                Texture("Mask0Texture", "SwshFlame0MaskMap");
                data.Colors["Flame0"] = new Vector4(1, 1, -m.Value("transU", 0), -m.Value("transV", 0));
                if (loop?.Steps(m.Name, "transU", out float size) is float[] times)
                {
                    float At(int i) => i < times.Length ? times[i] : float.MaxValue / 4;
                    data.Colors["FlameSteps0"] = new Vector4(At(0), At(1), At(2), At(3));
                    data.Colors["FlameSteps1"] = new Vector4(At(4), At(5), At(6), At(7));
                    loop.Steps(m.Name, "transU", out size);
                    data.Floats["FlameStepSize"] = size;
                    data.Floats["FlameStepLoop"] = loop.Seconds;
                }
                return true;
            }
            if (mask)
            {
                Texture("Mask0Texture", "SwshFlame0MaskMap");
                Texture("Mask1Texture", "SwshFlame1MaskMap");
                Slide(0, "Mask0");
                Slide(1, "Mask1");
                return true;
            }
            Texture("Blend0Tex", "SwshFlame0MaskMap");
            Texture("Blend1Tex", "SwshFlame1MaskMap");
            Texture("LerpTex", "SwshFlameLerpMaskMap");
            Slide(0, "Blend0");
            Slide(1, "Blend1");
            Vector3 Colour(string name) => m.Colors.TryGetValue(name, out var c) ? c : Vector3.One;
            float pick = m.Value("ColorLerpValue", 0);
            var all = Vector3.Lerp(Vector3.One, Colour("ConstantColor0"), m.Value("ConstantColor0Val", 0)) * m.Value("OnGameEmissionVal", 1) * Vector3.Lerp(Vector3.One, Colour("OnGameColor"), m.Value("OnGameColorVal", 0));
            Vector4 Pair(string a, string b) { var c = Vector3.Lerp(Colour(a), Colour(b), pick) * all; return new Vector4(c, 1); }
            data.Colors["FlameBase"] = Pair("BaseColor0", "BaseColor1");
            data.Colors["FlameLayer"] = Pair("LayerColor0", "LayerColor1");
            data.Colors["FlameRim"] = new Vector4(m.Value("RimPower", 1), m.Value("RimStrength", 0), m.Value("BaseRimVal", 0), m.Value("LayerRimVal", 0));
            return true;
        }
    }
}
