using System;
using System.Collections.Generic;
using System.Linq;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Sword
{
    // Sword/Shield's faces are textures: an eye (or mouth) material shows one cell of an atlas, and the clips pick the cell
    // by sliding the material's colour UVs (its ColorUVTranslateU / V tracks). Every model measured (Cinderace, Pikachu,
    // Eevee, Charizard, Lucario, Gengar, Snorlax, Rillaboom, Inteleon) uses a 2 x 4 atlas: U 0 / -0.5 picks the column,
    // V 0 / 0.25 / 0.5 / 0.75 the row from the top, and the face clips eye01 / mouth01 step through all eight cells.
    // Scarlet/Violet's models of the same Pokemon close their eyes and mouths with bones instead (eye01: open at 0,
    // halfclose at 0.2, close at 0.5 of the clip; mouth01: open at 0, close at 0.5). So each cell is measured for how
    // open it is (the drawn area of the cell, against the most and least open cells of the atlas: an open eye covers the
    // most, a shut one is a line) and a SwSh clip's cell at each frame becomes that openness, which the importer turns
    // into the SV face clip's pose (SwshImport.BakeFace).
    public static class SwshFace
    {
        public sealed class Atlas
        {
            public string Layer;          // "eye" or "mouth"
            public List<string> Materials = new List<string>();
            public string Texture;
            public int Columns = 2, Rows = 4;
            public float StepU = 0.5f, StepV = 0.25f;
            public float[] Area;          // per cell (column-major: column * Rows + row), the drawn share of the cell
            public float[] Openness;      // per cell 0 (shut) .. 1 (open); -1 = a filler cell (nothing or all of it drawn)

            public int Cell(float u, float v)
            {
                int c = Mod((int)Math.Round(u / StepU), Columns), r = Mod((int)Math.Round(v / StepV), Rows);
                return c * Rows + r;
            }

            static int Mod(int a, int n) => ((a % n) + n) % n;
        }

        // The model's face atlases, found from its face clips (eye01, mouth01): the materials whose colour UVs they move.
        public static List<Atlas> Measure(SwshPack pack, Action<string> log = null)
        {
            var result = new List<Atlas>();
            var textures = pack.MaterialTextures();
            foreach (var (layer, clipName) in new[] { ("eye", "eye01"), ("mouth", "mouth01") })
            {
                var data = pack.ReadClip(clipName);
                if (data == null) continue;
                var channels = SwshReaders.ReadMaterialTracks(data).Where(c => c.Kind == "value" && (c.Name == "ColorUVTranslateU" || c.Name == "ColorUVTranslateV")).ToList();
                var moving = channels.Where(c => c.X.Values.Distinct().Count() > 1).Select(c => c.Material).Distinct().ToList();
                if (moving.Count == 0) continue;
                var atlas = new Atlas { Layer = layer, Materials = moving };
                // The grid from the steps the face clip takes (2 x 4 when an axis doesn't move).
                float Step(string name, float fallback)
                {
                    var values = channels.Where(c => c.Name == name).SelectMany(c => c.X.Values).Select(v => (float)Math.Round(v, 4)).Distinct().OrderBy(v => v).ToList();
                    float step = float.MaxValue;
                    for (int i = 1; i < values.Count; i++) if (values[i] - values[i - 1] > 1e-3f) step = Math.Min(step, values[i] - values[i - 1]);
                    return step == float.MaxValue ? fallback : step;
                }
                atlas.StepU = Step("ColorUVTranslateU", 0.5f);
                atlas.StepV = Step("ColorUVTranslateV", 0.25f);
                atlas.Columns = Math.Max(1, (int)Math.Round(1 / atlas.StepU));
                atlas.Rows = Math.Max(1, (int)Math.Round(1 / atlas.StepV));
                // The colour texture of the first moving material.
                string tex = null;
                if (textures.TryGetValue(moving[0], out var samplers))
                    tex = samplers.Where(kv => kv.Key.IndexOf("Col", StringComparison.OrdinalIgnoreCase) >= 0 || kv.Key.IndexOf("Base", StringComparison.OrdinalIgnoreCase) >= 0)
                        .Select(kv => kv.Value).FirstOrDefault(v => v != null && v.EndsWith("_col", StringComparison.OrdinalIgnoreCase))
                        ?? samplers.Values.FirstOrDefault(v => v != null && v.EndsWith("_col", StringComparison.OrdinalIgnoreCase));
                atlas.Texture = tex;
                var file = tex != null ? pack.ReadNamed(tex + ".bntx") : null;
                if (file == null) { log?.Invoke($"{pack.Model} {layer}: no texture for {moving[0]} ({tex ?? "none"})"); continue; }
                var image = Bntx.Read(file);
                MeasureCells(atlas, image);
                log?.Invoke($"{pack.Model} {layer} ({string.Join("/", moving)}, {tex} {image.Width}x{image.Height}, {atlas.Columns}x{atlas.Rows}): " +
                    string.Join(" ", Enumerable.Range(0, atlas.Area.Length).Select(i => $"[{i / atlas.Rows},{i % atlas.Rows}] {atlas.Area[i]:0.000}->{(atlas.Openness[i] < 0 ? "-" : atlas.Openness[i].ToString("0.00"))}")));
                result.Add(atlas);
            }
            return result;
        }

        // Per cell, the share of pixels that differ from the atlas's background (its most common colour, or transparent).
        static void MeasureCells(Atlas atlas, Bntx.Texture image)
        {
            int w = image.Width, h = image.Height, n = atlas.Columns * atlas.Rows;
            var px = image.Rgba;
            // The background: the commonest colour over the image (quantized), or see-through.
            var counts = new Dictionary<int, int>();
            for (int i = 0; i < w * h; i += 7)
            {
                int key = px[i * 4 + 3] < 128 ? -1 : (px[i * 4] >> 3) << 10 | (px[i * 4 + 1] >> 3) << 5 | px[i * 4 + 2] >> 3;
                counts.TryGetValue(key, out int c);
                counts[key] = c + 1;
            }
            int bg = counts.OrderByDescending(kv => kv.Value).First().Key;
            int br = (bg >> 10 & 31) << 3, bgG = (bg >> 5 & 31) << 3, bb = (bg & 31) << 3;
            atlas.Area = new float[n];
            atlas.Openness = new float[n];
            int cw = w / atlas.Columns, ch = h / atlas.Rows;
            var drawn = new bool[n][];
            for (int cell = 0; cell < n; cell++)
            {
                int c0 = cell / atlas.Rows * cw, r0 = cell % atlas.Rows * ch, ink = 0;
                drawn[cell] = new bool[cw * ch];
                for (int y = 0; y < ch; y++)
                    for (int x = 0; x < cw; x++)
                    {
                        int i = ((r0 + y) * w + c0 + x) * 4;
                        // Different from the background: drawn over a see-through one; over an opaque one, another colour or
                        // see-through itself (Cinderace's eye white is a hole in its grey skin, the eye layer shows through).
                        bool d = bg == -1 ? px[i + 3] >= 128
                            : px[i + 3] < 128 || Math.Abs(px[i] - br) + Math.Abs(px[i + 1] - bgG) + Math.Abs(px[i + 2] - bb) > 24;
                        drawn[cell][y * cw + x] = d;
                        if (d) ink++;
                    }
                atlas.Area[cell] = ink / (float)(cw * ch);
            }
            // Filler cells (nothing drawn, or the whole cell one flat colour: Cinderace's red square) say nothing.
            var known = Enumerable.Range(0, n).Where(i => atlas.Area[i] > 0.002f && atlas.Area[i] < 0.9f).ToList();
            // What a column draws in every one of its cells doesn't open or close (Cinderace's blue lash beside the eye:
            // its shut eye covered 90% of its open eye's area with it): only the rest counts. Per column: the second
            // column often holds the first one mirrored.
            var moving = new float[n];
            for (int col = 0; col < atlas.Columns; col++)
            {
                var cells = known.Where(i => i / atlas.Rows == col).ToList();
                if (cells.Count == 0) continue;
                for (int k = 0; k < cw * ch; k++)
                {
                    bool always = cells.Count > 1 && cells.All(i => drawn[i][k]);
                    if (always) continue;
                    foreach (int i in cells) if (drawn[i][k]) moving[i] += 1f / (cw * ch);
                }
            }
            // Against the rest cell (the first: every clip starts and ends there) and the extremes. An eye at rest is open
            // (SV's "open"): open 1 at rest, 0 for the least drawn; wider than at rest (a startled eye) stays 1. A mouth at
            // rest is shut (SV's "close"): 0 at rest, 1 for the most drawn. When the cells barely differ (Snorlax's slits)
            // the eyes all count as open.
            int rest = known.Contains(0) ? 0 : known.Count > 0 ? known[0] : 0;
            float min = known.Count > 0 ? known.Min(i => moving[i]) : 0, max = known.Count > 0 ? known.Max(i => moving[i]) : 1;
            bool eye = atlas.Layer == "eye";
            float lo = eye ? min : moving[rest], hi = eye ? moving[rest] : max;
            for (int i = 0; i < n; i++)
                atlas.Openness[i] = !known.Contains(i) ? -1
                    : hi - lo < 0.15f * Math.Max(hi, 1e-4f) ? (eye ? 1 : 0)
                    : Math.Max(0, Math.Min(1, (moving[i] - lo) / (hi - lo)));
        }

        // A clip's face: per frame, how open (0..1) the layer's cell is, from the first of the atlas's materials the clip
        // keys; null when the clip doesn't move it (the face stays as the body clip and the face layer leave it).
        public static float[] Openness(byte[] gfbanm, Atlas atlas, int frames)
        {
            var channels = SwshReaders.ReadMaterialTracks(gfbanm).Where(c => c.Kind == "value" && atlas.Materials.Contains(c.Material)).ToList();
            var u = channels.FirstOrDefault(c => c.Name == "ColorUVTranslateU")?.X;
            var v = channels.FirstOrDefault(c => c.Name == "ColorUVTranslateV")?.X;
            if (u == null && v == null) return null;
            var result = new float[Math.Max(1, frames)];
            bool changes = false;
            float first = -2;
            for (int f = 0; f < result.Length; f++)
            {
                int cell = atlas.Cell(Step(u, f), Step(v, f));
                float o = atlas.Openness[cell];
                result[f] = o < 0 ? (atlas.Layer == "eye" ? 1 : 0) : o;
                if (first == -2) first = result[f]; else if (Math.Abs(result[f] - first) > 1e-3f) changes = true;
            }
            // A clip that holds the face at rest throughout leaves it alone (most body clips key the atlas at its first cell).
            float restValue = atlas.Layer == "eye" ? 1 : 0;
            return changes || Math.Abs(first - restValue) > 0.01f ? result : null;
        }

        // A texture-swap track's value at a frame: the key at or before it (the cells step, they don't blend).
        static float Step(Keys<float> k, int f)
        {
            if (k == null || k.Values.Length == 0) return 0;
            int i = 0;
            while (i + 1 < k.Times.Length && k.Times[i + 1] <= f + 1e-3f) i++;
            return k.Values[i];
        }
    }
}
