using System;
using System.Collections.Generic;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Scarlet
{
    // Turns Scarlet/Violet materials into plain glTF textures.
    //
    // Many Trinity materials are "layered": a LayerMaskMap (the *_lym texture) holds one mask per
    // channel and the material holds a color per layer, e.g. Braixen's eye:
    //   R = sclera -> BaseColorLayer1, G = iris -> Layer2, B = iris ring -> Layer3, A = pupil -> Layer4
    // with EmissionColorLayerN * EmissionIntensityLayerN as glow. The game's shader mixes these at
    // runtime; we bake the result once (base color and emission PNGs) so any glTF renderer shows it.
    // The original parameters stay in the GLB's material extras for a future Unity shader.
    //
    // UV layout: the game samples a texture at uv x UVScaleOffset.xy + .zw (UVScaleOffsetNormal for normal maps) with the
    // slot's sampler wrap per axis. Legends Z-A stores symmetric bodies as half textures, scale (2, 1) with U mirrored:
    // such textures are unfolded to the full image the game shows (Unfold), so plain glTF UVs show it as the game does.
    public static class SvMaterialBaker
    {
        public sealed class Result
        {
            public readonly Dictionary<string, byte[]> Textures = new Dictionary<string, byte[]>(); // name -> PNG
            public readonly Dictionary<string, MaterialMapping> Mappings = new Dictionary<string, MaterialMapping>();
        }

        // readTexture: texture file name (as in the material) -> BNTX bytes, or null.
        // engineMaps: also keep the raw game maps an engine shader needs (MaterialMapping.Maps): SSS mask, eye coat
        // normal, displacement, the layer mask of eyes and Unlit layered materials, and the latter's (flames) base
        // map, so their HDR layer colours can be mixed at runtime instead of tone-mapped into the baked texture.
        // unfoldAll: also every other texture slot (rim, specular, layer masks...) as the game samples it, for reference.
        // baseSize: a layered material baked at its base map's size when that's bigger than its layer mask (field props:
        // the trees' and plants' Tree materials point at the shared 2x2 glb_share_tex/texture_layer_msk, which baked the
        // banana's, plumeria's, cycad's, palm's and bamboo's leaf cards into 2x2 textures, their alpha test cutting the
        // leaves away). Off for Pokemon and move effects, whose output stays as reviewed.
        // highlightMaps: an eye's highlight from its HighlightMaskMap where the layer mask has no *_lym sibling (Legends Z-A's people).
        // baseColor: a layered material's BaseColor tints its base map where no layer covers it (Legends Z-A's people: a
        // body's skin tone is its BaseColor over a pale map, Lebanne's green hair). Off: ignored where there is a map, as before.
        // eyelidShadows (zfx1): a Legends Z-A eye's lid-shadow map (RequireEyelidShadowMap: EyelidShadowMaskMap) shipped as an engine
        // map, for PokeSim to darken the eye under the lid by BaseColorLayer6 there, and its iris depth (ParallaxMap) (Legends Z-A's people).
        // fresnelMaps (2026-12-21): a FresnelEffect material's own inputs as engine maps (AddFresnelMaps), for an engine that draws
        // the game's formula (PokeSim's SvFresnelEffect: Ogerpon's Tera mask shards).
        public static Result Bake(ModelData model, Func<string, byte[]> readTexture, bool engineMaps = false, bool unfoldAll = false, bool baseSize = false, bool highlightMaps = false, bool baseColor = false, bool eyelidShadows = false, bool fresnelMaps = false)
        {
            var result = new Result();
            var decoded = new Dictionary<string, Bntx.Texture>();
            Bntx.Texture Load(string file, bool normal)
            {
                if (file == null) return null;
                string key = file + (normal ? "#n" : "");
                if (decoded.TryGetValue(key, out var t)) return t;
                var bytes = readTexture(file);
                if (bytes == null) return decoded[key] = null;
                try { return decoded[key] = Bntx.Read(bytes, normal); }
                catch (NotSupportedException) { return decoded[key] = null; } // e.g. Z-A's shared BC6H reflection probe
            }

            foreach (var mat in model.Materials)
            {
                // This material's view of a texture file: unfolded by the slot's UV scale and wrap when it has one. The
                // file name gets the scale as a suffix then, so differently sampled copies of one file don't collide.
                var unfolded = new Dictionary<string, (Bntx.Texture, string)>();
                (Bntx.Texture Tex, string Name) View(string slot, string file, bool normal)
                {
                    var t = Load(file, normal);
                    if (t == null) return (null, file);
                    string key = slot + "|" + file;
                    if (unfolded.TryGetValue(key, out var hit)) return hit;
                    var (sx, sy) = UnfoldScale(mat, slot);
                    return unfolded[key] = sx == 1 && sy == 1 ? (t, file)
                        : (Unfold(t, sx, sy, Wrap(mat, slot)), System.IO.Path.GetFileNameWithoutExtension(file) + $"_uv{sx}x{sy}.bntx");
                }
                Bntx.Texture LoadSlot(string file, bool normal) => file == null ? null : View(SlotOf(mat, file), file, normal).Tex;
                string NameOf(string file) => file == null ? null : View(SlotOf(mat, file), file, false).Name;

                var map = MaterialMapping.Default(mat);
                map.Unlit = mat.Shader == "Unlit";
                mat.Textures.TryGetValue("BaseColorMap", out var baseFile);
                mat.Textures.TryGetValue("LayerMaskMap", out var maskFile);
                var baseTex = View("BaseColorMap", baseFile, false).Tex;
                var mask = View("LayerMaskMap", maskFile, false).Tex;

                // Scarlet/Violet Pokemon materials as the game has them (RawLayers): the base map itself as the colour texture,
                // its layer mask and the layers' parameters left to the engine shader (SvPokemon composes colour and glow per
                // pixel with the game's own layer formula, RawLayers' note); nothing baked. Only the game shaders SvPokemon /
                // SvGlass draw (RawShaders); the rest (Legends Z-A's IkCharacter, FresnelEffect...) keep their bake.
                bool raw = engineMaps && RawLayers && Array.IndexOf(RawShaders, mat.Shader) >= 0;
                if (raw)
                {
                    // (the mark SvMaterials reads: this material's colour and glow are the engine shader's to compose)
                    mat.ShaderOptions["PokeSimRaw"] = "True";
                    if (baseTex != null)
                    {
                        string name = NameOf(baseFile);
                        if (!result.Textures.ContainsKey(name)) result.Textures[name] = Png.Encode(baseTex.Rgba, baseTex.Width, baseTex.Height);
                        map.BaseColorTexture = name;
                    }
                    else map.BaseColorTexture = null;
                }
                else if (mask != null && HasLayers(mat))
                {
                    // Layer 5 (eye highlight) has no channel in the 4-channel layer mask; its mask is the
                    // sibling *_msk texture (eye_lym -> eye_msk), used when the material enables a highlight.
                    Bntx.Texture highlight = null;
                    if (HasHighlight(mat) && maskFile.Contains("_lym"))
                        highlight = View("LayerMaskMap", maskFile.Replace("_lym", "_msk"), false).Tex;
                    // (highlightMaps: Legends Z-A's people, ZaPeople: their eyes name the highlight's own map, the layer mask a shared
                    // black one; the Pokemon's bake stays as it was)
                    else if (highlightMaps && HasHighlight(mat) && mat.Textures.TryGetValue("HighlightMaskMap", out var highlightFile))
                        highlight = View("HighlightMaskMap", highlightFile, false).Tex;
                    int w = mask.Width, h = mask.Height;
                    if (baseSize && baseTex != null && baseTex.Width * baseTex.Height > w * h) { w = baseTex.Width; h = baseTex.Height; }
                    Vector3? baseTint = baseColor && mat.Colors.TryGetValue("BaseColor", out var tintColor) && (tintColor.X != 1 || tintColor.Y != 1 || tintColor.Z != 1)
                        ? new Vector3(tintColor.X, tintColor.Y, tintColor.Z) : (Vector3?)null;
                    var (color, emission) = BakeLayers(mat, baseTex, mask, highlight, w, h, engineMaps ? PokemonDarkPaint : EffectDarkPaint, baseTint);
                    string colorName = mat.Name + "_color.png";
                    result.Textures[colorName] = Png.Encode(color, w, h);
                    map.BaseColorTexture = colorName;
                    if (emission != null)
                    {
                        string emissionName = mat.Name + "_emission.png";
                        result.Textures[emissionName] = Png.Encode(emission, w, h);
                        map.EmissiveTexture = emissionName;
                    }
                }
                else if (baseTex != null)
                {
                    string name = NameOf(baseFile);
                    result.Textures[name] = Png.Encode(baseTex.Rgba, baseTex.Width, baseTex.Height);
                    map.BaseColorTexture = name;
                }

                // PBR: roughness / AO / metallic maps packed into one glTF ORM texture.
                if (!map.Unlit) BakeOrm(mat, map, LoadSlot, NameOf, result);

                if (map.NormalTexture != null && !map.Unlit)
                {
                    var (n, name) = View("NormalMap", map.NormalTexture, true);
                    if (n != null) result.Textures[map.NormalTexture = name] = Png.Encode(n.Rgba, n.Width, n.Height);
                    else map.NormalTexture = null;
                }
                if (engineMaps) AddEngineMaps(mat, map, View, result, layered: mask != null && HasLayers(mat), raw: raw, eyelidShadow: eyelidShadows);
                // (z54) A move's effect model (Effect shader): its layer textures 1 / 2 as engine maps, for PokeSim's SvFxModel shader,
                // which combines them as the game's program does (Withdraw's shell: two blur bands swept over it by its UV tracks).
                if (!engineMaps && !baseSize && mat.Shader == "Effect") AddEffectLayers(mat, map, View, result);
                if (fresnelMaps && mat.Shader == "FresnelEffect") AddFresnelMaps(mat, map, Load, readTexture, result);
                if (unfoldAll)
                    foreach (var kv in mat.Textures)
                    {
                        var (t, name) = View(kv.Key, kv.Value, kv.Key.StartsWith("NormalMap"));
                        if (t != null && name != kv.Value && !result.Textures.ContainsKey(name)) result.Textures[name] = Png.Encode(t.Rgba, t.Width, t.Height);
                    }
                result.Mappings[mat.Name] = map;
            }
            return result;
        }

        // A FresnelEffect material (Scarlet/Violet's crystals and gems) as its program reads it [the program of Ogerpon's Tera mask
        // shards, read from a Violet GPU capture: PokeSim Docs/terastal-research.md]: every map at its own size, nothing unfolded
        // (the program tiles BaseColorMap and NormalMap1 by UVScaleOffset itself and slides BaseColorMap by the view, its
        // ParallaxUVIntensity), as engine maps "Fe<slot>"; and its LocalSpecularProbe, an RGBA16F cube, as "FeLocalSpecularProbe":
        // the first mip's six faces side by side in the stored order (+x, -x, +y, -y, +z, -z), RGBM (rgb x alpha x the float
        // "PokeSimProbeRange" = the probe's value). Read by an engine that asks for them; the glTF slots keep the bake.
        static void AddFresnelMaps(MaterialData m, MaterialMapping map, Func<string, bool, Bntx.Texture> load, Func<string, byte[]> read, Result result)
        {
            void Add(string slot, bool normal = false)
            {
                if (!m.Textures.TryGetValue(slot, out var file)) return;
                var t = load(file, normal);
                if (t == null) return;
                string key = "fe_" + file;
                if (!result.Textures.ContainsKey(key)) result.Textures[key] = Png.Encode(t.Rgba, t.Width, t.Height);
                map.Maps["Fe" + slot] = key;
            }
            Add("BaseColorMap"); Add("BaseColorMap1"); Add("NormalMap", true); Add("NormalMap1", true); Add("FresnelMaskMap"); Add("AOMap");
            if (!m.Textures.TryGetValue("LocalSpecularProbe", out var probeFile) || !(read(probeFile) is byte[] bntx)) return;
            float[][][] cube; int size;
            try { cube = Bntx.ReadCubeFloat(bntx, 0, out size); }
            catch (NotSupportedException) { return; }
            if (cube.Length == 0 || cube[0].Length < 6) return;
            float max = 0;
            foreach (var face in cube[0]) foreach (float v in face) if (v > max && !float.IsInfinity(v)) max = v;
            float range = Math.Max(1, (float)Math.Ceiling(max));
            var strip = new byte[size * 6 * size * 4];
            for (int f = 0; f < 6; f++)
                for (int i = 0; i < size * size; i++)
                {
                    float r = Clean(cube[0][f][3 * i]), g = Clean(cube[0][f][3 * i + 1]), b = Clean(cube[0][f][3 * i + 2]);
                    int a = Math.Min(255, Math.Max(1, (int)Math.Ceiling(Math.Max(r, Math.Max(g, b)) / range * 255)));
                    float scale = 255f / (a / 255f * range);
                    int at = 4 * ((i / size) * size * 6 + f * size + i % size);
                    strip[at] = (byte)Math.Min(255, Math.Round(r * scale)); strip[at + 1] = (byte)Math.Min(255, Math.Round(g * scale));
                    strip[at + 2] = (byte)Math.Min(255, Math.Round(b * scale)); strip[at + 3] = (byte)a;
                }
            string probeKey = "fe_" + probeFile + "_rgbm";
            if (!result.Textures.ContainsKey(probeKey)) result.Textures[probeKey] = Png.Encode(strip, size * 6, size);
            map.Maps["FeLocalSpecularProbe"] = probeKey;
            m.Floats["PokeSimProbeRange"] = range;
        }
        static float Clean(float v) => float.IsNaN(v) || v < 0 ? 0 : float.IsInfinity(v) ? 0 : v;

        static void AddEffectLayers(MaterialData m, MaterialMapping map, Func<string, string, bool, (Bntx.Texture Tex, string Name)> view, Result result)
        {
            foreach (var slot in new[] { "BaseColorMap1", "BaseColorMap2" })
            {
                if (!m.Textures.TryGetValue(slot, out var file) || !IsEnabled(m, slot)) continue;
                var (t, name) = view(slot, file, false);
                if (t == null) continue;
                string mapKey = "map_" + name;
                if (!result.Textures.ContainsKey(mapKey)) result.Textures[mapKey] = Png.Encode(t.Rgba, t.Width, t.Height);
                map.Maps[slot] = mapKey;
            }
        }

        static void AddEngineMaps(MaterialData m, MaterialMapping map, Func<string, string, bool, (Bntx.Texture Tex, string Name)> view, Result result, bool layered, bool raw = false, bool eyelidShadow = false)
        {
            void Add(string slot, bool normal = false, string file = null, string key = null)
            {
                if (file == null && (!m.Textures.TryGetValue(slot, out file) || !IsEnabled(m, slot))) return;
                var (t, name) = view(slot, file, normal);
                if (t == null) return;
                // Own key, never shared with a glTF slot's copy of the same file (those may be read as sRGB).
                string mapKey = "map_" + name;
                if (!result.Textures.ContainsKey(mapKey)) result.Textures[mapKey] = Png.Encode(t.Rgba, t.Width, t.Height);
                map.Maps[key ?? slot] = mapKey;
            }
            if (raw)
            {
                // The raw path (RawLayers): every layered material's mask, the eye highlight's mask (layer 5: the material's
                // HighlightMaskMap, else the layer mask's *_msk sibling) and the glow map of EnableEmissionColorMap (sRGB data).
                if (layered) Add("LayerMaskMap");
                if (HasHighlight(m))
                {
                    if (m.Textures.ContainsKey("HighlightMaskMap")) Add("HighlightMaskMap");
                    else if (m.Textures.TryGetValue("LayerMaskMap", out var lym) && lym.Contains("_lym")) Add("LayerMaskMap", file: lym.Replace("_lym", "_msk"), key: "HighlightMaskMap");
                }
                if (m.ShaderOptions.TryGetValue("EnableEmissionColorMap", out var em) && em == "True") Add("EmissionColorMap");
                // (svm2) layer 5 of a body material (NumMaterialLayer 6, no eye highlight): its own mask OpacityMap1 (R), at its own
                // UV set (UVIndexLayer5) x UVScaleOffset5 (Slugma's / Magcargo's lava, Incineroar's belt core, Cutiefly's...).
                if (Layer5 && HasLayer5(m)) Add(Layer5Mask(m), key: "OpacityMap1");
                // (svm2) the Iron Paradoxes' inner light (InsideEmissionParallax, 9 materials): its lattice of lights (the shared
                // particle mask) and the depth map that pushes it inside the surface (InsideEmissionParallax's note in SvPokemon).
                if (Layer5 && m.Shader == "InsideEmissionParallax")
                {
                    Add("InsideEmissionParallaxIntensityMap");
                    Add("ParallaxMap");
                }
            }
            Add("SSSMaskMap");
            Add("DisplacementMap");
            Add("NormalMap1", normal: true);
            // Legends Z-A's rim light mask (white where the rim, and a Mega's rainbow aura over it, may show).
            Add("RimLightMaskMap");
            if (map.Unlit && layered) Add("BaseColorMap");
            // (2026-12-15) The Iron Paradoxes' eyes (Iron Treads, Bundle, Hands and Moth, 8 materials): unlit colour cut out by
            // the eye's shape (OpacityMap) and its iris, a flipbook the face clips slide (OpacityMap1 at UVScaleOffset1). Without
            // them, drawn by glTFast's unlit material, the eyes were flat panels of their colour. Both masks or neither: Legends
            // Z-A's Unlit fires with an OpacityMap alone (Mega Delphox, Mega Emboar, Mega Rayquaza's beam) stay as they were.
            if (map.Unlit && !layered && m.Textures.ContainsKey("OpacityMap") && m.Textures.ContainsKey("OpacityMap1")) { Add("OpacityMap"); Add("OpacityMap1"); }
            // Flames mix their layers at runtime; eyes pick metallic / roughness per layer (sclera vs iris).
            if (layered && (map.Unlit || m.Shader == "EyeClearCoat")) Add("LayerMaskMap");
            // Texture eyelids (EyeClearCoat with EyelidType Upper / All, 71 models; Decidueye's are real pictures, Clefairy's and
            // Lycanroc-Midnight's blank 16 x 16 ones, their lids being bones):
            // the lids are pictures slid over the eye by the clips' UV offsets (UVScaleOffset2 the upper lid and its shadow
            // mask, UVScaleOffset4 the lower lid), tinted by BaseColorLayer7 / 8, the shadow by BaseColorLayer6.
            if (m.Shader == "EyeClearCoat" && m.ShaderOptions.TryGetValue("EyelidType", out var lids) && (lids == "Upper" || lids == "All"))
            {
                Add("UpperEyelidColorMap");
                Add("EyelidShadowMaskMap");
                if (lids == "All") Add("LowerEyelidColorMap");
            }
            // (zfx1) Legends Z-A's eyes: the shadow the upper lid casts on the eye, at the mesh's own UV (UVScaleOffset2, UVRotation2).
            if (eyelidShadow && m.Shader == "IkCharacter" && m.ShaderOptions.TryGetValue("RequireEyelidShadowMap", out var lidShadow) && lidShadow == "True")
                Add("EyelidShadowMaskMap");
            // (zfx1) and the iris's depth (EnableParallaxMap: ParallaxMap, ParallaxHeight), the pit the iris is drawn in.
            if (eyelidShadow && m.Shader == "IkCharacter" && m.ShaderOptions.TryGetValue("EnableParallaxMap", out var pit) && pit == "True")
                Add("ParallaxMap");
            // (zfx1) and its highlight's own map (drawn at its own UV slide, UVScaleOffset1, over the shadowed iris)
            if (eyelidShadow && m.Shader == "IkCharacter" && HasHighlight(m) && m.Textures.ContainsKey("HighlightMaskMap"))
                Add("HighlightMaskMap");
        }

        // A texture slot counts unless its Enable<slot> option is "False" (EnableNormalMap1, EnableDisplacementMap...).
        static bool IsEnabled(MaterialData m, string slot) =>
            !m.ShaderOptions.TryGetValue("Enable" + slot, out var on) || on != "False";

        // AOMap -> its own occlusion texture (kept under its game name so it's easy to find);
        // RoughnessMap / MetallicMap -> one glTF metallic-roughness texture (G roughness, B metallic).
        // All are single-channel BC4 maps (value in R). Without maps, the material's Roughness /
        // Metallic floats become the factors.
        static void BakeOrm(MaterialData m, MaterialMapping map, Func<string, bool, Bntx.Texture> load, Func<string, string> nameOf, Result result)
        {
            // Scarlet/Violet names the slot AOMap, Legends Z-A OcclusionMap.
            if (!m.Textures.TryGetValue("AOMap", out var aoFile)) m.Textures.TryGetValue("OcclusionMap", out aoFile);
            m.Textures.TryGetValue("RoughnessMap", out var roughFile);
            m.Textures.TryGetValue("MetallicMap", out var metalFile);
            var ao = load(aoFile, false);
            var rough = load(roughFile, false);
            var metal = load(metalFile, false);
            map.Roughness = rough != null ? 1f : (m.Floats.TryGetValue("Roughness", out var r) ? r : 0.8f);
            map.Metallic = metal != null ? 1f : (m.Floats.TryGetValue("Metallic", out var mt) ? mt : 0f);

            if (ao != null)
            {
                string aoName = nameOf(aoFile);
                result.Textures[aoName] = Png.Encode(ao.Rgba, ao.Width, ao.Height); // gray: R = G = B = AO
                map.OcclusionTexture = aoName;
            }
            if (rough == null && metal == null) return;

            int w = Math.Max(rough?.Width ?? 1, metal?.Width ?? 1), h = Math.Max(rough?.Height ?? 1, metal?.Height ?? 1);
            var mr = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w, v = (y + 0.5f) / h;
                int p = (y * w + x) * 4;
                mr[p] = 255;
                mr[p + 1] = rough != null ? ToByte(Sample(rough, u, v).X) : (byte)255;
                mr[p + 2] = metal != null ? ToByte(Sample(metal, u, v).X) : (byte)0;
                mr[p + 3] = 255;
            }
            string name = m.Name + "_metallic_roughness.png";
            result.Textures[name] = Png.Encode(mr, w, h);
            map.MetallicRoughnessTexture = name;
        }

        // Every texture the given files reference or list that the GLB doesn't already use, as PNG
        // (normal maps get Z rebuilt). files: texture file names relative to the model folder.
        public static Dictionary<string, byte[]> ExtraTextures(IEnumerable<string> files, Func<string, byte[]> read, Result used)
        {
            var extra = new Dictionary<string, byte[]>();
            foreach (var file in files)
            {
                if (file == null || extra.ContainsKey(file) || used.Textures.ContainsKey(file)) continue;
                var bytes = read(file);
                if (bytes == null) continue;
                try
                {
                    var t = Bntx.Read(bytes, normalMap: file.Contains("_nrm"));
                    extra[file] = Png.Encode(t.Rgba, t.Width, t.Height);
                }
                catch (Exception) { /* unsupported format: skip */ }
            }
            return extra;
        }

        // The slot a file is used in by this material (the first one), for its UV scale and wrap.
        static string SlotOf(MaterialData m, string file)
        {
            foreach (var kv in m.Textures) if (kv.Value == file) return kv.Key;
            return null;
        }

        // How many times a slot's texture repeats across the mesh's 0..1 UVs: the whole-number UV scale with no offset
        // (Z-A bodies: (2, 1)). Anything else (fractions, offsets: eyes look around by moving theirs) stays (1, 1).
        static (int X, int Y) UnfoldScale(MaterialData m, string slot)
        {
            if (slot == null) return (1, 1);
            bool normal = slot == "NormalMap";
            if (normal && m.ShaderOptions.TryGetValue("EnableUVScaleOffsetNormal", out var on) && on == "False") return (1, 1);
            if (!m.Colors.TryGetValue(normal ? "UVScaleOffsetNormal" : "UVScaleOffset", out var s)) return (1, 1);
            if (Math.Abs(s.Z) > 1e-4f || Math.Abs(s.W) > 1e-4f) return (1, 1);
            static int Whole(float v) => v >= 1 && v <= 4 && Math.Abs(v - Math.Round(v)) < 1e-4f ? (int)Math.Round(v) : 1;
            return (Whole(s.X), Whole(s.Y));
        }

        static (uint U, uint V) Wrap(MaterialData m, string slot) => slot != null && m.Wraps.TryGetValue(slot, out var w) ? w : (0u, 0u);

        // The texture as the game shows it over 0..1 UVs when sampling at uv x (sx, sy): sx x sy tiles, each axis repeated,
        // mirrored on odd tiles (6), mirrored once then clamped (7), or clamped to the edge (1).
        public static Bntx.Texture Unfold(Bntx.Texture t, int sx, int sy, (uint U, uint V) wrap)
        {
            int w = t.Width, h = t.Height, W = w * sx, H = h * sy;
            static int Fold(int i, int n, uint mode)
            {
                int tile = i / n, local = i % n;
                switch (mode)
                {
                    case 6: return tile % 2 == 1 ? n - 1 - local : local;
                    case 7: return tile == 0 ? local : tile == 1 ? n - 1 - local : 0;
                    case 1: return tile == 0 ? local : n - 1;
                    default: return local;
                }
            }
            var rgba = new byte[W * H * 4];
            for (int y = 0; y < H; y++)
            {
                int row = Fold(y, h, wrap.V);
                for (int x = 0; x < W; x++)
                    Buffer.BlockCopy(t.Rgba, (row * w + Fold(x, w, wrap.U)) * 4, rgba, (y * W + x) * 4, 4);
            }
            return new Bntx.Texture { Width = W, Height = H, Format = t.Format, Rgba = rgba, Channels = t.Channels };
        }

        // A glowing layer is light, not paint (its glow taken from the base map, not multiplied by the paint: BakeLayers),
        // when it is painted black (under EffectDarkPaint, as always) or dark (under DarkPaint) with a glow at least twice its
        // paint (IsLight; brightest channels). The glowing layers' paints over Scarlet/Violet's models fall in a big group at 0
        // (1,199 layers), a sparse tail to 0.133 whose strong glows are 3.7 to 43 x their paint (Necrozma-Dawn-Wings' eyes
        // and chest 0.023 / 1, Dusk Mane's eyes 0.043, Murkrow 0.084, Golurk 0.089, Regice 0.127, Garganacl 0.133) and a
        // continuous spread from 0.17 up; dark layers that glow less than their paint (Arceus' grey body, 0.144 with 0.04)
        // stay paint. Until 2026-11-21 (ImporterVersion 36) only the black ones counted and the tail's glow was put out
        // (Necrozma-Dawn-Wings' pink eyes drew black: paint 0.023 x glow 1 = 5 / 255). SvMaterials / ModelEyeGlow use the
        // same rule. Pokemon only (Bake's engineMaps): move-effect models, props and trainers keep the black rule, their
        // output as reviewed.
        public const float DarkPaint = 0.15f, EffectDarkPaint = 0.02f;
        // (shader InsideEmissionParallax: its glow is a light seen through the dark surface by parallax (the Iron Paradoxes:
        // Hands, Moth, Thorns, Boulder, Valiant), which we don't draw; read as light it painted the whole layer flat orange /
        // yellow / green [render, wave 27]: those keep the black rule)
        public static bool IsLight(float paint, float glow, float darkPaint, string shader = null) => paint < EffectDarkPaint || paint < darkPaint && glow > 2 * paint && shader != "InsideEmissionParallax";
        // The bound Pokemon are baked with (a host may set EffectDarkPaint to convert as before; it is then part of its cache stamp).
        public static float PokemonDarkPaint = DarkPaint;

        // Pokemon materials unbaked (Bake's engineMaps): the colour texture is the base map as the game stores it, and the layer
        // mask, the highlight mask and the glow map ship beside it as engine maps, for a shader that evaluates Scarlet/Violet's
        // layered material per pixel. The game's formula, read from its own shader programs (Ryujinx's dumps of Violet:
        // standard.bnsh variations 1170 and 991, eye.bnsh 80 / 96, sss.bnsh 248; the variations' options decoded from the
        // .trsha files):
        //   m_i = LayerMaskMap channel i x LayerMaskScale_i (R, G, B, A = layers 1-4), base = saturate(1 - sum m_i)
        //   a "Mix" chain over (base, X_0), (m_1, X_1) .. (m_4, X_4): v = base x X_0, w = base; per layer v = lerp(v, X_i, m_i),
        //   w = lerp(w, 1, m_i); result v / w
        //   colour: X_0 = BaseColorMap x k_0, X_i = BaseColorMap x BaseColorLayer_i x k_i (in linear: the base maps are sRGB)
        //   glow:   X_0 = EmissionColor x EmissionIntensity (x EmissionColorMap), X_i = EmissionColorLayer_i x EmissionIntensityLayer_i
        //   k_i = max(0, 1 - the layer's intensity) where the material lerps colour to glow (EnableLerpBaseColorEmission on the
        //   shaders that have the option, always on Eye and SSS, which have none), else 1
        //   the glow is added after lighting and ambient occlusion, unscaled (HDR). The paint never multiplies the glow.
        // Off: the bake below (glow x paint in 8-bit sRGB, with the dark-paint rule); part of the host's cache stamp.
        public static bool RawLayers = true;
        // Legends Z-A's IkCharacter with EnableLerpBaseColorEmission, baked with the layer formula above instead of "glow x
        // paint": each layer's colour x k_i (1 - its glow intensity) and its glow added as it is, never darkened by the paint.
        // Xerneas' battle antlers (horninc_a / _b, shown by its battle clips, Active Mode) are navy layers with an orange / red /
        // purple / blue glow of intensity 1: x the navy paint they baked dark. 0 = the bake as before; 1 = layers 1-4 by the
        // formula, the base as before; 2 = the base too (X_0: EmissionColor x EmissionIntensity, colour x (1 - EmissionIntensity)).
        // The IkCharacter program itself is not dumped: the formula is Scarlet/Violet's (the same option names). Part of the
        // host's cache stamp (GameModels).
        public static int IkLayerGlow = 1;
        // The game shaders the raw path covers: those PokeSim's SvPokemon (lit, layered, eyes, flames, gas) and SvGlass (the
        // Transparent shader) evaluate. FresnelEffect, IkCharacter and IkCharacterTransparent (Legends Z-A) keep the bake.
        public static readonly string[] RawShaders = { "Standard", "SSS", "Eye", "EyeClearCoat", "Iridescence", "Fabric", "FresnelBlend",
            "InsideEmissionParallax", "SSSEffect", "Transparent", "Unlit", "NonDirectional" };

        // (svm2) Layer 5 of a 6-layer body material, read from Violet's own program (standard.bnsh variation 1521, decompiled with
        // Ryujinx.ShaderTools from the .bnsh's own code): after the Mix of layers 1-4 (and its v / w),
        //   m_5 = OpacityMap1.r at UV set UVIndexLayer5 x UVScaleOffset5 (as (uv - offset) x scale), x LayerMaskScale5
        //   colour = lerp(colour, BaseColorLayer5 x max(0, 1 - EmissionIntensityLayer5), m_5)   (no base map in it)
        //   glow   = lerp(glow, EmissionColorLayer5 x EmissionIntensityLayer5, m_5)
        //   roughness / metallic = lerp(.., RoughnessLayer5 / MetallicLayer5, m_5)
        // Off: no OpacityMap1 / inside-emission maps and no UV indices in the export, as before (ImporterVersion 37's output). On
        // since ImporterVersion 38; the drawing has its own switches (Unity: POKESIM_SV_LAYER5=before ...).
        public static bool Layer5 = true;
        public static bool HasLayer5(MaterialData m) =>
            Layer5Mask(m) != null && !HasHighlight(m) && m.ShaderOptions.TryGetValue("NumMaterialLayer", out var n) && n == "6"
            && (m.Colors.ContainsKey("BaseColorLayer5") || m.Colors.ContainsKey("EmissionColorLayer5"));

        // Layer 5's mask: OpacityMap1 (Scarlet/Violet's bodies), else, on an Unlit material, OpacityMap (2026-12-15: Legends
        // Z-A's six-layer Unlit fires, Mega Delphox's and Mega Emboar's, and Mega Rayquaza's beam: their layer 5 colour, UV set,
        // scale and scrolling UVScaleOffset5 tracks, and no OpacityMap1). Shipped under OpacityMap1's key either way.
        public static string Layer5Mask(MaterialData m) =>
            m.Textures.ContainsKey("OpacityMap1") ? "OpacityMap1" : m.Shader == "Unlit" && m.Textures.ContainsKey("OpacityMap") ? "OpacityMap" : null;

        static bool HasHighlight(MaterialData m) =>
            m.ShaderOptions.TryGetValue("EnableHighlight", out var h) && h == "True" &&
            (m.Colors.ContainsKey("EmissionColorLayer5") || m.Colors.ContainsKey("BaseColorLayer5"));

        static bool HasLayers(MaterialData m)
        {
            for (int i = 1; i <= 4; i++)
                if (m.Colors.ContainsKey("BaseColorLayer" + i)) return true;
            return false;
        }

        // Base color: start from the base map, then for each layer i blend toward base * BaseColorLayer_i by
        // mask channel i (R,G,B,A) scaled by LayerMaskScale_i; layer 5 (highlight) uses its own mask.
        // Emission: sum of mask_i * EmissionColorLayer_i * EmissionIntensityLayer_i.
        // HDR colors (flames go up to 4.0) are tone-mapped so their excess brightness reads as glow.
        // w, h: the baked size (the mask's, or the base map's when baked at that: Bake's baseSize).
        static (byte[] color, byte[] emission) BakeLayers(MaterialData m, Bntx.Texture baseTex, Bntx.Texture mask, Bntx.Texture highlight, int w, int h, float darkPaint, Vector3? baseTint = null)
        {
            // Legends Z-A's IkCharacter colours are linear: mixed with the (sRGB) base in linear space, back to sRGB after
            // (Lucario's chest layer 0.515, 0.49, 0.21 is its cream fur that way, a dark olive used as is). Scarlet/Violet's
            // layered materials stay as they were reviewed (the colours used as they are).
            bool linear = m.Shader == "IkCharacter";
            if (linear && IkLayerGlow > 0 && m.ShaderOptions.TryGetValue("EnableLerpBaseColorEmission", out var lerpOption) && lerpOption == "True")
                return BakeLerpLayers(m, baseTex, mask, w, h, baseTint);
            bool maskSize = w == mask.Width && h == mask.Height;
            var color = new byte[w * h * 4];
            var emission = new byte[w * h * 4];
            bool anyEmission = false;

            var layers = new Vector4?[4];
            var glow = new Vector3[4];
            var scales = new float[4];
            for (int i = 0; i < 4; i++)
            {
                if (m.Colors.TryGetValue("BaseColorLayer" + (i + 1), out var c)) layers[i] = c;
                scales[i] = m.Floats.TryGetValue("LayerMaskScale" + (i + 1), out var s) ? s : 1f;
                if (m.Colors.TryGetValue("EmissionColorLayer" + (i + 1), out var e))
                {
                    float intensity = m.Floats.TryGetValue("EmissionIntensityLayer" + (i + 1), out var k) ? k : 0f;
                    glow[i] = new Vector3(e.X, e.Y, e.Z) * intensity;
                }
            }

            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int p = (y * w + x) * 4;
                var b = Sample(baseTex, (x + 0.5f) / w, (y + 0.5f) / h);
                if (linear) b = ToLinear(b);
                var c = baseTint is Vector3 uncovered ? new Vector4(b.X * uncovered.X, b.Y * uncovered.Y, b.Z * uncovered.Z, b.W) : b; // (baseTint: Bake's baseColor)
                var e = Vector3.Zero;
                var weights = maskSize ? new Vector4(mask.Rgba[p], mask.Rgba[p + 1], mask.Rgba[p + 2], mask.Rgba[p + 3]) / 255f
                    : Sample(mask, (x + 0.5f) / w, (y + 0.5f) / h);
                // The layers' colours mixed by their share of the mask, then over the base by the total: where two
                // layers meet (half one, half the other) the edge goes straight from one colour to the next; applied one
                // after another, a quarter of the (white) base showed through as a pale seam along every boundary.
                var mix = Vector3.Zero;
                float total = 0;
                // Glow of layers painted black or dark (IsLight): light, not paint (Glimmet's and Glimmora's eyes, black
                // with a yellow glow of 9; Necrozma-Dawn-Wings' eyes and chest, paint 0.023 with a red glow of 1; Dusk Mane's
                // eyes, Golurk's, the Regis'...): theirs comes from the base map (white there), where the others' is multiplied
                // by the painted colour below (a dark paint puts it out: those eyes were black).
                var lit = Vector3.Zero;
                for (int i = 0; i < 4; i++)
                {
                    float weight = Math.Min(1f, (i == 0 ? weights.X : i == 1 ? weights.Y : i == 2 ? weights.Z : weights.W) * scales[i]);
                    if (weight <= 0) continue;
                    if (layers[i] is Vector4 layer)
                    {
                        mix += new Vector3(layer.X, layer.Y, layer.Z) * weight;
                        total += weight;
                        if (IsLight(Math.Max(layer.X, Math.Max(layer.Y, layer.Z)), Math.Max(glow[i].X, Math.Max(glow[i].Y, glow[i].Z)), darkPaint, m.Shader)) { lit += glow[i] * weight; continue; }
                    }
                    e += glow[i] * weight;
                }
                if (total > 0)
                {
                    var tint = mix / total;
                    c = Vector4.Lerp(c, new Vector4(b.X * tint.X, b.Y * tint.Y, b.Z * tint.Z, b.W), Math.Min(1f, total));
                }
                if (highlight != null)
                {
                    float hw = Sample(highlight, (x + 0.5f) / w, (y + 0.5f) / h).X;
                    if (hw > 0)
                    {
                        var hc = m.Colors.TryGetValue("BaseColorLayer5", out var b5) ? b5 :
                            m.Colors.TryGetValue("EmissionColorLayer5", out var e5) ? e5 : Vector4.One;
                        c = Vector4.Lerp(c, new Vector4(hc.X, hc.Y, hc.Z, c.W), hw);
                        float hi = m.Floats.TryGetValue("EmissionIntensityLayer5", out var k5) ? k5 : 1f;
                        var he = m.Colors.TryGetValue("EmissionColorLayer5", out var ec5) ? ec5 : hc;
                        e += new Vector3(he.X, he.Y, he.Z) * hi * hw;
                    }
                }
                var mapped = ToneMap(new Vector3(c.X, c.Y, c.Z));
                if (linear) mapped = ToSrgb(mapped);
                c = new Vector4(mapped, c.W);
                color[p] = ToByte(c.X); color[p + 1] = ToByte(c.Y); color[p + 2] = ToByte(c.Z); color[p + 3] = ToByte(c.W);
                var bl = linear ? ToSrgb(new Vector3(b.X, b.Y, b.Z)) : new Vector3(b.X, b.Y, b.Z);
                emission[p] = ToByte(e.X * c.X + lit.X * bl.X); emission[p + 1] = ToByte(e.Y * c.Y + lit.Y * bl.Y); emission[p + 2] = ToByte(e.Z * c.Z + lit.Z * bl.Z); emission[p + 3] = 255;
                if (e != Vector3.Zero || lit != Vector3.Zero) anyEmission = true;
            }
            return (color, anyEmission ? emission : null);
        }

        // IkLayerGlow: a Legends Z-A layered material that lerps its colour toward its glow, by the layer formula (linear; the base
        // map sRGB): m_i = mask_i x LayerMaskScale_i, base = saturate(1 - sum m_i), colour and glow each the Mix of base / layers
        // (v / w, RawLayers' note); colour X_i = base map x BaseColorLayer_i x (1 - EmissionIntensityLayer_i), glow X_i =
        // EmissionColorLayer_i x EmissionIntensityLayer_i (X_0 the base map / no glow, or with IkLayerGlow 2 EmissionColor x
        // EmissionIntensity and the base map x (1 - it)). The glow is written as is (sRGB-encoded, clipped at 1), not x the colour.
        static (byte[] color, byte[] emission) BakeLerpLayers(MaterialData m, Bntx.Texture baseTex, Bntx.Texture mask, int w, int h, Vector3? baseTint = null)
        {
            bool maskSize = w == mask.Width && h == mask.Height;
            var color = new byte[w * h * 4];
            var emission = new byte[w * h * 4];
            bool anyEmission = false;
            var paint = new Vector3[5];
            var glow = new Vector3[5];
            var keep = new float[5];
            var scales = new float[4];
            float intensity0 = IkLayerGlow >= 2 && m.Floats.TryGetValue("EmissionIntensity", out var k0) ? k0 : 0;
            var e0 = m.Colors.TryGetValue("EmissionColor", out var ec0) ? ec0 : Vector4.One;
            paint[0] = baseTint ?? Vector3.One; // (baseTint: Bake's baseColor)
            glow[0] = new Vector3(e0.X, e0.Y, e0.Z) * intensity0;
            keep[0] = Math.Max(0, 1 - intensity0);
            for (int i = 1; i <= 4; i++)
            {
                var c = m.Colors.TryGetValue("BaseColorLayer" + i, out var pc) ? pc : Vector4.One;
                paint[i] = new Vector3(c.X, c.Y, c.Z);
                float k = m.Floats.TryGetValue("EmissionIntensityLayer" + i, out var ki) ? ki : 0;
                var e = m.Colors.TryGetValue("EmissionColorLayer" + i, out var ei) ? ei : Vector4.One;
                glow[i] = new Vector3(e.X, e.Y, e.Z) * k;
                keep[i] = Math.Max(0, 1 - k);
                scales[i - 1] = m.Floats.TryGetValue("LayerMaskScale" + i, out var s) ? s : 1f;
            }
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int p = (y * w + x) * 4;
                var b4 = ToLinear(Sample(baseTex, (x + 0.5f) / w, (y + 0.5f) / h));
                var b = new Vector3(b4.X, b4.Y, b4.Z);
                var mk = maskSize ? new Vector4(mask.Rgba[p], mask.Rgba[p + 1], mask.Rgba[p + 2], mask.Rgba[p + 3]) / 255f
                    : Sample(mask, (x + 0.5f) / w, (y + 0.5f) / h);
                var mi = new[] { mk.X * scales[0], mk.Y * scales[1], mk.Z * scales[2], mk.W * scales[3] };
                float bw = Math.Clamp(1 - (mi[0] + mi[1] + mi[2] + mi[3]), 0, 1);
                var v = b * paint[0] * keep[0] * bw; var g = glow[0] * bw; float wsum = bw;
                for (int i = 0; i < 4; i++)
                {
                    float a = Math.Clamp(mi[i], 0, 1);
                    v = Vector3.Lerp(v, b * paint[i + 1] * keep[i + 1], a);
                    g = Vector3.Lerp(g, glow[i + 1], a);
                    wsum = wsum + (1 - wsum) * a;
                }
                v /= Math.Max(wsum, 1e-5f); g /= Math.Max(wsum, 1e-5f);
                var cs = ToSrgb(ToneMap(v));
                color[p] = ToByte(cs.X); color[p + 1] = ToByte(cs.Y); color[p + 2] = ToByte(cs.Z); color[p + 3] = ToByte(b4.W);
                var gs = ToSrgb(Vector3.Min(g, Vector3.One));
                emission[p] = ToByte(gs.X); emission[p + 1] = ToByte(gs.Y); emission[p + 2] = ToByte(gs.Z); emission[p + 3] = 255;
                if (g.X > 0 || g.Y > 0 || g.Z > 0) anyEmission = true;
            }
            return (color, anyEmission ? emission : null);
        }

        static float LinearOf(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        static float SrgbOf(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;
        static Vector4 ToLinear(Vector4 c) => new Vector4(LinearOf(c.X), LinearOf(c.Y), LinearOf(c.Z), c.W);
        static Vector3 ToSrgb(Vector3 c) => new Vector3(SrgbOf(Math.Max(0, c.X)), SrgbOf(Math.Max(0, c.Y)), SrgbOf(Math.Max(0, c.Z)));

        // Keeps hue for colors brighter than 1: the excess spills into the other channels, the way a
        // bright emissive looks with bloom (4.0 red -> hot red-orange, 2.5 orange -> yellow).
        static Vector3 ToneMap(Vector3 c)
        {
            var over = Vector3.Max(c - Vector3.One, Vector3.Zero);
            float spill = (over.X + over.Y + over.Z) * 0.06f;
            return Vector3.Min(Vector3.Max(c, Vector3.Zero) + new Vector3(spill), Vector3.One);
        }

        static Vector4 Sample(Bntx.Texture t, float u, float v)
        {
            if (t == null) return Vector4.One;
            int x = Math.Min(t.Width - 1, (int)(u * t.Width)), y = Math.Min(t.Height - 1, (int)(v * t.Height));
            int p = (y * t.Width + x) * 4;
            return new Vector4(t.Rgba[p], t.Rgba[p + 1], t.Rgba[p + 2], t.Rgba[p + 3]) / 255f;
        }

        static byte ToByte(float v) => (byte)Math.Max(0, Math.Min(255, (int)Math.Round(v * 255)));
    }
}
