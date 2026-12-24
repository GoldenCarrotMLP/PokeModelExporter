using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;
using PokeModelExporter.Scarlet;

namespace PokeModelExporter.Sword
{
    // A Sword/Shield Pokemon as its own model (owner 2026-11-17: for the forms only Sword/Shield has: the G-Max forms,
    // Eternamax), written like Scarlet/Violet's: a GLB (meshes, its own skeleton, baked textures, clips) and actor.json
    // (ActorManifest), so the game loads it as any other model.
    //   Skeleton and meshes: SwshModelReader (metres). Clips: the archive's battle clips (ba*), the field's wait / walk / run
    //   (fi*), two camp emotes and the face clips, renamed to Scarlet/Violet's clip names so the actor slots find them
    //   (SvName); translations x 0.01, events in SV's terms (SwshImport.SvEvents).
    //   Faces: the eyes and mouths are atlases whose cell the clips pick by the material's colour UV translation
    //   (SwshFace): those materials keep their texture as it is and every clip carries their translation as a
    //   "UVScaleOffset" material track (Unity's _ST: offset = -translation, see Uv); eye01 / mouth01 become texture-only
    //   face layers (open / halfclose / close from the cells' openness) so the actor blinks and speaks with them.
    //   Materials: baked (SwshMaterials) to a colour texture as the game samples it over the mesh's UVs (scale, translation,
    //   mirror wrap), its colour layer mixed in by the layer's alpha, its emission mask's red channel as glow.
    //   Skipped: the normal maps (their own UV layout), ambient maps, the light table / rim / sphere-map shading, the
    //   Dynamax projection glow (EffectTex, gloop01) and the material scrolls of loop01 (fire): see game-sources.md.
    public static class SwshModelExport
    {
        // The output's own version (PokeSim's GameModels.SwshStamp: the Sword/Shield models reconvert when it changes). 1: a
        // material whose colour map is the game's "dummy_col" placeholder takes its colour from its layer (SwshMaterials.Bake layerOnBlank:
        // G-Max Sandaconda's sand coil, BodyB / BodyCVco, was baked plain white).
        // 2 (toon2): the materials' toon values and maps for PokeSim/Toon (SwshMaterials.Toon).
        // 3 (faceblink, 2026-12-15): an eye atlas drawn over its iris layer (SwitchPriority) gets the iris baked under its
        // see-through cells (SwshMaterials.Bake irisUnder): Kingler's open eye is such a hole, and it showed the skin-coloured
        // texels hidden under it, so its eyes looked shut at rest and "opened" on every blink (owner 2026-12-15).
        public const int Version = 3;

        public sealed class Result
        {
            public ModelData Model;
            public byte[] Glb;
            public string ActorManifest;
            public readonly List<string> Notes = new List<string>();
        }

        // Sword/Shield clip names -> Scarlet/Violet's (ActorAnim slots: ModelActor.Slots); null = left out.
        public static string SvName(string clip)
        {
            switch (clip)
            {
                case "ba10_waitA01": return "00001_battlewait01_loop";
                case "ba10_waitB01": return "00011_battleidle01";
                case "ba01_land01": case "ba01_landC01": return "00155_land01";
                case "ba02_roar01": return "00300_roar01";
                case "ba20_buturi01": return "00400_attack01";
                case "ba20_buturi02": return "00410_attack02";
                case "ba21_tokusyu01": return "00450_rangeattack01";
                case "ba21_tokusyu02": return "00451_tokusyu02";
                case "ba30_damageS01": return "00500_damage01";
                case "ba30_damageL01": return "00501_damage02";
                case "ba41_down01": return "00520_down01_start";
                case "fi01_wait01": return "00000_defaultwait01_loop";
                case "fi20_walk01": return "00030_walk01_loop";
                case "fi21_run01": return "00100_run01_loop";
                case "kw30_hate01": return "00563_hate01";
                case "kw32_happyB01": return "00550_glad01";
                case "eye01": return "08000_eye01";
                case "mouth01": return "08100_mouth01";
                case "loop01": return "08200_loop01_loop";
                case "loop02": return "08201_loop02_loop";
            }
            // The signature / G-Max move clips, named as the Scarlet/Violet models' imported ones (SwshImport.Prefix).
            if (clip.StartsWith("ba50_wideuse", StringComparison.Ordinal)) return SwshImport.Prefix + clip;
            return null;
        }

        static readonly string[] Loops = { "battlewait01_loop", "defaultwait01_loop", "walk01_loop", "run01_loop", "_loop" };

        // (lgpe1) What another game of the same family reads differently (Let's Go: LgpeModelExport); null = Sword/Shield's.
        public sealed class Dialect
        {
            public string Game = "sword-shield", ModelKey = "swshModel"; // actor.json "game" and the model's name key
            public int Palette;                  // SwshModelReader's joint numbering (2: every bone)
            public bool FaceLayers;              // a face atlas's colour layer (Let's Go's iris) baked into its cells
            public bool Heights = true;          // the config's model / battle heights written (swshModelHeight / swshBattleHeight)
            public bool Shiny;                   // the shiny model (<model>_rare.gfbmdl)
            public Func<string, bool> ClipVisibility; // false: the clips' visibility tracks of this mesh left out
            public Func<string, bool> HiddenAtRest;   // true: the mesh hidden at rest
            public Func<ModelData, IEnumerable<SvAnimController.FaceLayer>> Faces; // face layers of its own where the atlases give none
            // (export-all 2026-12-09, for other engines) every clip of the archive under its own name (nothing renamed or left
            // out), its loop flag and events as the file has them, root motion kept (no PinOrigin); the face clips' material
            // tracks as with the curated set. False: PokeSim's curated set (SvName), byte for byte as before.
            public bool AllClips;
        }

        // moves: the signature moves its species owns (SwshSource.MovesOf), written as actor.json's "moves" as an SV owner's are
        // (SwshImport.Result.WriteMoves): Blacephalon's Mind Blown, whose model comes from here (zs2 2026-11-28); null = none.
        public static Result Export(SwshPack pack, int species, int form, int gender, bool shiny, Action<string> log = null, IEnumerable<SwshSignatures.Entry> moves = null, Dialect dialect = null)
        {
            var result = new Result();
            bool rare = dialect != null ? dialect.Shiny : shiny;
            var modelFile = (rare ? pack.ReadNamed(pack.Model + "_rare.gfbmdl") : null) ?? pack.ReadNamed(pack.Model + ".gfbmdl") ?? pack.ModelFile;
            if (modelFile == null) throw new InvalidOperationException(pack.Model + " has no model file");
            var read = SwshModelReader.Read(modelFile, pack.Model, dialect?.Palette ?? 0);
            var model = result.Model = read.Model;
            if (dialect?.HiddenAtRest != null) foreach (var mesh in model.Meshes) if (dialect.HiddenAtRest(mesh.Name)) mesh.Hidden = true;
            var materials = read.Materials.ToDictionary(m => m.Name);

            // The face atlases and the materials that slide over them (kept as they are: Uv).
            List<SwshFace.Atlas> atlases;
            try { atlases = SwshFace.Measure(pack, log); }
            catch (Exception e) { atlases = new List<SwshFace.Atlas>(); result.Notes.Add("faces not measured: " + e.Message); }
            var faceMaterials = new HashSet<string>(atlases.SelectMany(a => a.Materials));
            foreach (var m in read.Materials)
                if (Math.Abs(m.Value("ColorBaseU", 0)) > 1e-4f || Math.Abs(m.Value("ColorBaseV", 0)) > 1e-4f) faceMaterials.Add(m.Name);

            AddSvLocators(model);
            // (zs5) the clips' material tracks (alpha, added colour: SwshMaterialTracks; the layer is in the bake already)
            SwshMaterialTracks.Context matTracks = null;
            try { matTracks = SwshMaterialTracks.Prepare(model, read, pack, same: true); }
            catch (Exception e) { result.Notes.Add("material tracks left out: " + e.Message); }

            // ---- Clips ----
            var controller = new SvAnimController();
            var faceData = new Dictionary<string, (byte[] Data, int Frames)>();
            foreach (var kv in pack.Clips.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                bool all = dialect?.AllClips ?? false;
                string name = all ? kv.Key : SvName(kv.Key);
                if (name == null) continue;
                byte[] data;
                AnimationData clip;
                if (dialect != null && model.Animations.Any(a => a.Name == name)) continue; // (lgpe1: one clip per name)
                try { data = pack.Archive.Read(kv.Value); clip = SwshReaders.ReadClip(data, name); }
                catch (Exception e) { result.Notes.Add($"{kv.Key}: {e.Message}"); continue; }
                foreach (var t in clip.Tracks)
                    if (t.Translation != null)
                        for (int i = 0; i < t.Translation.Values.Length; i++) t.Translation.Values[i] *= SwshModelReader.Unit;
                if (!all && Loops.Any(l => name.EndsWith(l, StringComparison.Ordinal))) clip.Loop = true;
                if (!all) clip.Events = SwshImport.SvEvents(clip.Events);
                clip.VisibilityTracks.AddRange(SwshReaders.ReadVisibility(data).Where(v => model.Meshes.Any(m => m.Name == v.Mesh) && (dialect?.ClipVisibility == null || dialect.ClipVisibility(v.Mesh))));
                bool faceMoves = FaceTracks(clip, SwshReaders.ReadMaterialTracks(data), faceMaterials, model, materials);
                if (matTracks != null) SwshMaterialTracks.AddTracks(matTracks, data, clip, faceMaterials);
                if (!all && (name.Contains("walk01_loop") || name.Contains("run01_loop"))) PinOrigin(clip);
                // A body clip that changes the face itself keeps it (as Scarlet/Violet's attack clips): no blinks over it.
                bool faceClip = all ? kv.Key == "eye01" || kv.Key == "mouth01" || kv.Key.StartsWith("loop0", StringComparison.Ordinal) : name.StartsWith("08", StringComparison.Ordinal);
                if (faceMoves && !faceClip) controller.ClipFlags[name] = new List<string> { "blink_disable" };
                if (kv.Key == "eye01" || kv.Key == "mouth01") faceData[kv.Key] = (data, clip.FrameCount);
                model.Animations.Add(clip);
            }

            // ---- Faces: texture-only layers (ModelFace) ----
            foreach (var a in atlases)
            {
                string clipKey = a.Layer == "eye" ? "eye01" : "mouth01";
                if (!faceData.TryGetValue(clipKey, out var fd)) continue;
                var open = SwshFace.Openness(fd.Data, a, fd.Frames);
                if (open == null) continue;
                var layer = FaceLayer(a.Layer, dialect?.AllClips == true ? clipKey : SvName(clipKey), open, Cells(fd.Data, a, fd.Frames));
                if (layer != null) { controller.Faces.Add(layer); result.Notes.Add($"face {layer.Name}: " + string.Join(", ", layer.Poses.Select(p => $"{p.Name} {p.Time:0.###}"))); }
            }
            if (dialect?.Faces != null)
                foreach (var layer in dialect.Faces(model) ?? Enumerable.Empty<SvAnimController.FaceLayer>())
                    if (!controller.Faces.Any(f => f.Name == layer.Name))
                    {
                        controller.Faces.Add(layer);
                        result.Notes.Add($"face {layer.Name} (its own): " + string.Join(", ", layer.Poses.Select(p => $"{p.Name} {p.Time:0.###}")));
                    }
            // Loops that move bones (Eternamax's loop01) play on their own layer, as Scarlet/Violet's loop01_loop.
            foreach (var loop in model.Animations.Where(c => c.Name.StartsWith("082", StringComparison.Ordinal)))
                controller.Faces.Add(new SvAnimController.FaceLayer { Name = loop.Name.Substring(6, loop.Name.Length - 6 - 5), Clip = loop.Name });

            ScaleCompensation.Apply(model);

            // ---- Materials and the file ----
            // (padnon1) the atlases' grids, for the face layers' rest cells
            var grids = new Dictionary<string, (int, int)>();
            foreach (var a in atlases) foreach (var name in a.Materials) grids[name] = (a.Columns, a.Rows);
            var baked = SwshMaterials.Bake(read, pack, faceMaterials, result.Notes, layerOnBlank: true, faceLayers: dialect?.FaceLayers ?? false, faceGrids: grids,
                toon: dialect == null || dialect.Game == "sword-shield", // (toon2: Sword/Shield's own models; Let's Go keeps its look)
                flames: read.Materials.Any(m => m.Shader == "PokeFireCoreShader1") ? SwshFlames.Loop.Of(pack) : null,
                irisUnder: true); // (faceblink: Sword/Shield's eyes drawn over their iris, Let's Go's design; Let's Go bakes every face layer anyway)
            result.Glb = GlbWriter.Write(model, baked.Textures, m => baked.Mappings[m.Name], null);
            var (modelHeight, battleHeight) = pack.BattleSize;
            var entry = new SvCatalog.Entry(species, form, gender, pack.Model, "", "", new string[0], new string[0], "");
            result.ActorManifest = ActorManifest.Write(model, entry, null, shiny, controller, null, w =>
            {
                w.Name("game").Value(dialect?.Game ?? "sword-shield").Name(dialect?.ModelKey ?? "swshModel").Value(pack.Model);
                SwshMaterialTracks.WriteManifest(w, matTracks); // (zs5)
                var own = (moves ?? Enumerable.Empty<SwshSignatures.Entry>()).Select(e =>
                {
                    var first = e.Clips.FirstOrDefault();
                    string clip = first.Clip != null && model.Animations.Any(a => a.Name == SwshImport.Prefix + first.Clip) ? SwshImport.Prefix + first.Clip : null;
                    return new SwshImport.MoveClip { Entry = e, Clip = clip, ClipFrame = first.Clip != null ? first.Frame : 0 };
                }).ToList();
                if (own.Count > 0) SwshImport.Result.WriteMoves(w, own);
                if (modelHeight > 0 && battleHeight > 0 && (dialect?.Heights ?? true))
                    w.Name("swshModelHeight").Raw(modelHeight.ToString("0.###", CultureInfo.InvariantCulture))
                        .Name("swshBattleHeight").Raw(battleHeight.ToString("0.###", CultureInfo.InvariantCulture));
            });
            if (matTracks != null) result.Notes.AddRange(matTracks.Notes);
            foreach (var n in result.Notes) log?.Invoke($"{pack.Model}: {n}");
            return result;
        }

        // Scarlet/Violet's names for the effect points the engine anchors on (eff_mouth01, eff_center01...: the SwSh
        // sequences' bones map to them too, Vfx.SwshMoveFx.Bone), as locators on the same spot; the Sword/Shield ones stay.
        static void AddSvLocators(ModelData model)
        {
            var have = new HashSet<string>(model.Nodes.Select(n => n.Name));
            int count = model.Nodes.Count;
            for (int i = 0; i < count; i++)
            {
                var n = model.Nodes[i];
                if (!n.IsLocator) continue;
                string sv = Vfx.SwshMoveFx.Bone(n.Name);
                if (sv == n.Name || have.Contains(sv)) continue;
                have.Add(sv);
                model.Nodes.Add(new NodeData { Name = sv, Parent = i, IsLocator = true, LocatorSet = "swsh" });
            }
        }

        // The face materials' colour UV transform as "UVScaleOffset" tracks (Unity's _ST). The game samples a face atlas at
        // (uv - ColorUVTranslate) x ColorUVScale + ColorBase in its own UVs (v up), which are Unity's too (the glTF stores
        // 1 - v, glTFast flips it back): G-Max Pikachu's eye (scale 2 mirrored, base -0.5) maps each eye's half of the mesh's
        // cell onto the whole cell, the two eyes mirrored, and its clips' -0.5 in U picks the second column. A mirrored axis is
        // baked as two copies (SwshMaterials.Bake), so its _ST is halved there. True when the clip moves a face.
        static bool FaceTracks(AnimationData clip, List<SwshReaders.MaterialChannel> channels, HashSet<string> faceMaterials, ModelData model,
            Dictionary<string, SwshModelReader.Material> materials)
        {
            bool moves = false;
            foreach (var g in channels.Where(c => c.Kind == "value" && faceMaterials.Contains(c.Material)).GroupBy(c => c.Material))
            {
                if (!materials.TryGetValue(g.Key, out var mat)) continue;
                var u = g.FirstOrDefault(c => c.Name == "ColorUVTranslateU")?.X;
                var v = g.FirstOrDefault(c => c.Name == "ColorUVTranslateV")?.X;
                if (u == null && v == null) continue;
                var (wu, wv) = SwshMaterials.WrapOf(mat, "Col0Tex");
                float su = mat.Value("ColorUVScaleU", 1), sv = mat.Value("ColorUVScaleV", 1);
                float bu = mat.Value("ColorBaseU", 0), bv = mat.Value("ColorBaseV", 0);
                float ku = wu == 2 ? 0.5f : 1, kv = wv == 2 ? 0.5f : 1;
                string mesh = model.Meshes.FirstOrDefault(m => m.SubMeshes.Any(sm => sm.Material == g.Key))?.Name;
                Keys<float> Const(float x) => new Keys<float> { Times = new[] { 0f }, Values = new[] { x } };
                // (the cells step: each value held to the next key, which the engine's curves would blend, so a key just
                // before each change holds the old one)
                Keys<float> Offset(Keys<float> k, float scale, float baseValue, float half)
                {
                    float Of(float t) => (baseValue - t * scale) * half;
                    if (k == null) return Const(Of(mat.Value(scale == su ? "ColorUVTranslateU" : "ColorUVTranslateV", 0)));
                    var times = new List<float>(); var values = new List<float>();
                    for (int i = 0; i < k.Values.Length; i++)
                    {
                        float x = Of(k.Values[i]);
                        if (i > 0 && x == values[values.Count - 1]) continue;
                        if (i > 0 && k.Times[i] - 0.01f > times[times.Count - 1]) { times.Add(k.Times[i] - 0.01f); values.Add(values[values.Count - 1]); }
                        times.Add(k.Times[i]); values.Add(x);
                    }
                    return new Keys<float> { Times = times.ToArray(), Values = values.ToArray() };
                }
                clip.MaterialTracks.Add(new MaterialTrackData
                {
                    Mesh = mesh, Material = g.Key, Parameter = "UVScaleOffset",
                    R = Const(su * ku), G = Const(sv * kv), B = Offset(u, su, bu, ku), A = Offset(v, sv, bv, kv),
                });
                if ((u != null && u.Values.Distinct().Count() > 1) || (v != null && v.Values.Distinct().Count() > 1)) moves = true;
            }
            return moves;
        }

        // A face layer from its clip's openness per frame: the eye's open (rest), halfclose and close; the mouth's close
        // (rest) and open, as normalized times of the clip; the eye blinks from open to close (ModelFace: back on its own).
        // The eye goes by the clips' own order rather than the measure: every eye01 measured (Pikachu, Charizard, Snorlax,
        // Cinderace...) steps down the first column open (row 0), half shut (1), shut (2), and the attack clips blink the
        // same way (Pikachu's tokusyu01: 0 -> 0.25 -> 0.5 -> 0.25 -> 0 in V); the drawn-area measure misreads atlases
        // whose lids and lashes cover as much as the eye (G-Max Charizard's). The mouth uses the measure (shut at rest).
        static SvAnimController.FaceLayer FaceLayer(string kind, string clip, float[] open, int[] cells)
        {
            if (kind == "eye" && cells != null)
            {
                int Frame(int cell) => Array.IndexOf(cells, cell);
                int fo = Frame(0), fh = Frame(1), fc = Frame(2);
                if (fo >= 0 && fc > fo)
                {
                    float n = Math.Max(1, cells.Length - 1);
                    var eye = new SvAnimController.FaceLayer { Name = "eye01", Clip = clip, Parameter = "eye_int" };
                    eye.Poses.Add(new SvAnimController.FacePose { Name = "open", Value = 1, Time = fo / n });
                    if (fh > fo && fh < fc) eye.Poses.Add(new SvAnimController.FacePose { Name = "halfclose", Value = 2, Time = fh / n });
                    eye.Poses.Add(new SvAnimController.FacePose { Name = "close", Value = 3, Time = fc / n });
                    eye.Blink.Add(new SvAnimController.FaceSegment { From = fo / n, To = fc / n, Speed = 2.5f });
                    return eye;
                }
            }
            int frames = open.Length;
            if (frames < 2) return null;
            float span = frames - 1;
            int First(Func<float, bool> test) { for (int f = 0; f < frames; f++) if (test(open[f])) return f; return -1; }
            var layer = new SvAnimController.FaceLayer { Name = kind + "01", Clip = clip, Parameter = kind + "_int" };
            float min = open.Min(), max = open.Max();
            if (kind == "eye")
            {
                int o = First(x => x >= max - 1e-3f), c = First(x => x <= min + 1e-3f);
                if (o < 0 || c < 0 || max - min < 0.2f) return null;
                int h = -1; float best = float.MaxValue;
                for (int f = 0; f < c; f++) if (Math.Abs(open[f] - 0.5f) < best && open[f] > min + 0.1f && open[f] < max - 0.1f) { best = Math.Abs(open[f] - 0.5f); h = f; }
                layer.Poses.Add(new SvAnimController.FacePose { Name = "open", Value = 1, Time = o / span });
                if (h >= 0) layer.Poses.Add(new SvAnimController.FacePose { Name = "halfclose", Value = 2, Time = h / span });
                layer.Poses.Add(new SvAnimController.FacePose { Name = "close", Value = 3, Time = c / span });
                if (c > o) layer.Blink.Add(new SvAnimController.FaceSegment { From = o / span, To = c / span, Speed = 2.5f });
            }
            else
            {
                int c = First(x => x <= min + 1e-3f), o = First(x => x >= max - 1e-3f);
                if (o < 0 || c < 0 || max - min < 0.2f) return null;
                layer.Poses.Add(new SvAnimController.FacePose { Name = "close", Value = 1, Time = c / span });
                layer.Poses.Add(new SvAnimController.FacePose { Name = "open", Value = 2, Time = o / span });
            }
            return layer;
        }

        // The atlas cell (column * rows + row) a clip shows per frame, from the first of the atlas's materials it keys.
        static int[] Cells(byte[] gfbanm, SwshFace.Atlas atlas, int frames)
        {
            var channels = SwshReaders.ReadMaterialTracks(gfbanm).Where(c => c.Kind == "value" && atlas.Materials.Contains(c.Material)).ToList();
            var u = channels.FirstOrDefault(c => c.Name == "ColorUVTranslateU")?.X;
            var v = channels.FirstOrDefault(c => c.Name == "ColorUVTranslateV")?.X;
            if (u == null && v == null) return null;
            float Step(Keys<float> k, int f)
            {
                if (k == null || k.Values.Length == 0) return 0;
                int i = 0;
                while (i + 1 < k.Times.Length && k.Times[i + 1] <= f + 1e-3f) i++;
                return k.Values[i];
            }
            var cells = new int[Math.Max(1, frames)];
            for (int f = 0; f < cells.Length; f++) cells[f] = atlas.Cell(Step(u, f), Step(v, f));
            return cells;
        }

        // Walking and running loops carry the body forward on Origin (Scarlet/Violet's "origin": SvExporter.PinRootMotion).
        static void PinOrigin(AnimationData clip)
        {
            var track = clip.Tracks.FirstOrDefault(t => t.Bone == "Origin" && t.Translation != null && t.Translation.Values.Length > 1);
            if (track == null) return;
            var keys = track.Translation;
            var first = keys.Values[0];
            var last = keys.Values[keys.Values.Length - 1];
            float travel = new Vector2(last.X - first.X, last.Z - first.Z).Length();
            if (travel < 1e-3f) return;
            for (int i = 0; i < keys.Values.Length; i++) keys.Values[i] = new Vector3(first.X, keys.Values[i].Y, first.Z);
            float seconds = (keys.Times[keys.Times.Length - 1] - keys.Times[0]) / (clip.FramesPerSecond > 0 ? clip.FramesPerSecond : 60);
            if (seconds > 0) clip.RootSpeed = travel / seconds;
        }
    }

    // Sword/Shield's materials (PokeDefaultShader and kin) as glTF materials with baked textures. The game samples a texture
    // at (uv - ColorUVTranslate) x ColorUVScale + ColorBase in its own UVs (v up) with the sampler's wrap per axis
    // (Material.fbs UVWrapMode: 0 repeat, 1 clamp, 2 mirror, 3 border): most bodies are half textures, scale (2, 1)
    // mirrored in U, the way Legends Z-A's are. Baked here over the mesh's 0..1 so plain glTF UVs (repeating) show it. The
    // formula is fitted to the face atlases, where every part of it shows (G-Max Pikachu's eye: scale 2, base -0.5, its
    // clips' translation -0.5 in U = the second column, +0.25 in V = one row down the image).
    public static class SwshMaterials
    {
        public sealed class Result
        {
            public readonly Dictionary<string, byte[]> Textures = new Dictionary<string, byte[]>();
            public readonly Dictionary<string, MaterialMapping> Mappings = new Dictionary<string, MaterialMapping>();
        }

        public static Result Bake(SwshModelReader.Result model, SwshPack pack, HashSet<string> faceMaterials, List<string> notes, bool layerOnBlank = false, bool faceLayers = false,
            IReadOnlyDictionary<string, (int Columns, int Rows)> faceGrids = null, bool toon = false, bool irisUnder = false, SwshFlames.Loop flames = null) =>
            Bake(model, file => pack.ReadNamed(file + ".bntx"), faceMaterials, notes, layerOnBlank, faceLayers, faceGrids, toon, irisUnder, flames);

        // readTexture: a texture's .bntx by its name (the material's file name), null when missing (scene models: their
        // folder's files, SwshEffectModel).
        // layerOnBlank: a colour map that isn't in the files (the game's white "dummy_col" placeholder) with a colour layer on is
        // the layer over the material's ConstantColor0 [data: G-Max Sandaconda's BodyB / BodyCVco: Col0Tex dummy_col, LyCol0Tex
        // pm0937_81_00_BodyB_lyc / BodyC_lyc, Layer1Enable 1; the footage's sand coil is that layer's tan and brown bands, ours
        // was baked as the plain constant, white]. Only the Pokemon models ask for it (SwshModelExport.Version 1); the move
        // scene models (SwshEffectModel) keep the old bake until their own version moves.
        // faceLayers (lgpe1, Let's Go): a face atlas's colour layer is baked into it too. Let's Go's eyes are an atlas of lids and
        // whites with see-through holes (Eye_col) over an iris layer (LyCol0Tex Iris_col at 4 x 4, mirrored in U, the material's
        // SwitchPriority: the colour over the layer). The layer is sampled at the mesh's UVs, whichever cell the clips show; its
        // tiles repeat on the atlas's grid (a quarter in V, half in U mirrored), so each kept cell takes the layer at the mesh UVs
        // its rest cell maps there: uv = (g - base) / scale + translation (g the game's atlas coordinate, unfolded).
        // (padnon1, a player's report: Lapras's and Rattata's right eye blank) The layer's base is in the mesh's UV units,
        // before the scale: (uv - translation + base) x scale. Read as the colour's (after the scale), EyeR (the mirror
        // image of EyeL's cell: Lapras's both eyes share Layer1 scale 4, translation 1, base 0.25, mirrored in U) sampled
        // the plain side of the iris tile and showed white; with it before the scale the two eyes see the iris as mirror
        // images (the people's layers have base 0: the same either way). faceGrids (material -> the atlas's columns x rows,
        // SwshFace): each cell then takes the layer at the material's own rest cell (where its mesh's UVs sit, the cell
        // offset kept), so a mirrored rest cell (EyeR's: the copy's last column) and every cell its clips move to get the
        // iris at the same place; without a grid, the mesh UVs the texel's own position maps to (the people's bake).
        // toon (PokeSim's toon look, toon2 2026-12-14: Sword/Shield's own models and people, never Let's Go's): each material's toon
        // values and its own ambient, emission-mask, light-table and sphere maps as they are (Toon below).
        // irisUnder (faceblink 2026-12-15, Sword/Shield's own Pokemon): faceLayers' bake for the face atlases whose material draws
        // its colour over its layer (SwitchPriority on: Let's Go's eye of lids and whites over an Iris layer, which Sword/Shield
        // carries on Kingler, Krabby, Goldeen, Smoochum, Miltank, Celebi, the Galarian Zigzagoon line, Swoobat, Archen, Shelmet,
        // Sizzlipede... 22 forms of the owner's cache). [data: pm0099_00 LEye / REye: Col0Tex Eye_col (its rest cell's eye
        // see-through, alpha 0 over a skin-orange rgb), LyCol0Tex Iris_lyc (a white tile with the pupil) at 4 x 4, Layer1Enable 1,
        // SwitchPriority 1, as Let's Go's pm0099_00 EyeL / EyeR with its Iris_col.] Left out, the rest cell's hidden rgb showed:
        // Kingler's eyes looked shut at rest and "opened" on each blink, whose cells are drawn opaque. The materials with
        // SwitchPriority off keep their bake (their layers sit over an opaque colour, or what they show isn't read yet).
        public static Result Bake(SwshModelReader.Result model, Func<string, byte[]> readTexture, HashSet<string> faceMaterials, List<string> notes, bool layerOnBlank = false, bool faceLayers = false,
            IReadOnlyDictionary<string, (int Columns, int Rows)> faceGrids = null, bool toon = false, bool irisUnder = false, SwshFlames.Loop flames = null)
        {
            var result = new Result();
            var decoded = new Dictionary<string, Bntx.Texture>();
            Bntx.Texture Load(string file)
            {
                if (file == null) return null;
                if (decoded.TryGetValue(file, out var t)) return t;
                var bytes = readTexture(file);
                try { return decoded[file] = bytes != null ? Bntx.Read(bytes) : null; }
                catch (Exception e) { notes.Add($"texture {file}: {e.Message}"); return decoded[file] = null; }
            }

            string Keep(string file)
            {
                if (!(Load(file) is Bntx.Texture t)) return null;
                if (!result.Textures.ContainsKey(file)) result.Textures[file] = Png.Encode(t.Rgba, t.Width, t.Height);
                return file;
            }

            for (int mi = 0; mi < model.Materials.Count; mi++)
            {
                var m = model.Materials[mi];
                var data = model.Model.Materials[mi];
                var map = new MaterialMapping { Roughness = 0.8f };
                bool face = faceMaterials.Contains(m.Name);
                string colFile = m.Texture("Col0Tex");
                var col = m.Flags.TryGetValue("useColorTex", out var use) && !use ? null : Load(colFile);
                bool blankBase = false;
                // (its layer may sample the second UV set, Layer1UvIdx 1 (read as the int bits, > 0): Sandaconda's both do; the
                // material's own vertices then take that set as their first, UvOneAsFirst, when no other material shares them)
                bool layerUv1 = m.StaticValue("Layer1UvIdx", 0) > 0;
                if (col == null && layerOnBlank && !face && m.Flag("Layer1Enable") && Load(m.Texture("LyCol0Tex")) is Bntx.Texture onBlank
                    && (!layerUv1 || UvOneAsFirst(model.Model, m.Name, notes)))
                {
                    var c0 = m.Colors.TryGetValue("ConstantColor0", out var k0) ? k0 : Vector3.One;
                    int bw = Math.Min(4096, onBlank.Width * Tiles(m.Value("Layer1UVScaleU", 1))), bh = Math.Min(4096, onBlank.Height * Tiles(m.Value("Layer1UVScaleV", 1)));
                    var blank = new Bntx.Texture { Width = bw, Height = bh, Rgba = new byte[bw * bh * 4] };
                    byte r0 = (byte)Math.Round(Math.Max(0, Math.Min(1, c0.X)) * 255), g0 = (byte)Math.Round(Math.Max(0, Math.Min(1, c0.Y)) * 255), b0 = (byte)Math.Round(Math.Max(0, Math.Min(1, c0.Z)) * 255);
                    for (int t = 0; t < bw * bh; t++) { blank.Rgba[4 * t] = r0; blank.Rgba[4 * t + 1] = g0; blank.Rgba[4 * t + 2] = b0; blank.Rgba[4 * t + 3] = 255; }
                    col = blank;
                    blankBase = true;
                    notes.Add($"material {m.Name}: colour map {colFile ?? "-"} missing, its layer {m.Texture("LyCol0Tex")} over ConstantColor0");
                }
                data.Shader = "Standard"; // (PokeSim/SvPokemon's lit path: SvMaterials)
                data.ShaderOptions["SwshShader"] = m.Shader ?? "";
                if (toon) Toon(m, data, map, Load, result);
                // (2026-12-24) a flame: its own numbers and textures (SwshFlames), no colour map
                if (toon && SwshFlames.Write(m, data, map, Keep, flames)) { result.Mappings[m.Name] = map; continue; }
                if (colFile != null) data.Textures["BaseColorMap"] = colFile;

                // Transparency and culling.
                bool blend = m.Blend == 1 || m.Blend == 5 || m.StaticValue("BlendMode", 0) > 0;
                bool discard = m.StaticValue("DiscardEnable", 0) > 0 || m.StaticValue("TextureAlphaTestEnable", 0) > 0;
                map.AlphaBlend = blend;
                if (blend) data.AlphaType = "Blend";
                if (!blend && discard)
                {
                    float cut = m.Values.TryGetValue("DiscardValuie", out var dv) ? dv : m.Value("DiscardValue", 0.5f); // (the files' own spelling)
                    map.AlphaCutoff = Math.Max(0.01f, cut);
                    data.ShaderOptions["EnableAlphaTest"] = "True";
                    data.Floats["DiscardValue"] = map.AlphaCutoff;
                }
                map.DoubleSided = m.Cull != 1;

                if (col == null)
                {
                    var c = m.Colors.TryGetValue("ConstantColor0", out var cc) ? cc : Vector3.One;
                    map.BaseColorFactor = new[] { c.X, c.Y, c.Z, 1f };
                    result.Mappings[m.Name] = map;
                    continue;
                }

                // The colour as the game samples it, at (uv - translation) x scale + base in its UV space (v up; image rows
                // run down: row = 1 - v). The face atlases are kept (their clips move them: the _ST tracks), only their
                // mirrored axes laid out as two copies, the texture's own tile and its mirror image, so a repeating sampler
                // shows what the game's mirroring sampler does.
                var (wu, wv) = Wrap(m, "Col0Tex");
                float su = m.Value("ColorUVScaleU", 1), sv = m.Value("ColorUVScaleV", 1);
                float tu = m.Value("ColorUVTranslateU", 0), tv = m.Value("ColorUVTranslateV", 0);
                float bu = m.Value("ColorBaseU", 0), bv = m.Value("ColorBaseV", 0);
                int sx = face ? (wu == 2 ? 2 : 1) : Tiles(su), sy = face ? (wv == 2 ? 2 : 1) : Tiles(sv);
                int w = Math.Min(4096, col.Width * sx), h = Math.Min(4096, col.Height * sy);
                // Where an output texel (its u, v over the mesh's 0..1) samples the game's texture.
                (float, float) At(float u, float v) => face ? (u * sx, v * sy) : ((u - tu) * su + bu, (v - tv) * sv + bv);

                Bntx.Texture layer = null;
                if (!face && m.Flag("Layer1Enable") && (m.StaticValue("Layer1UvIdx", 0) == 0 || blankBase)) layer = Load(m.Texture("LyCol0Tex"));
                // (lgpe1) a face atlas's own layer under its holes (faceLayers; faceblink: irisUnder where its colour is drawn over it)
                bool under = face && (faceLayers || irisUnder && m.Flag("SwitchPriority")) && m.Flag("Layer1Enable") && m.StaticValue("Layer1UvIdx", 0) == 0 && Load(m.Texture("LyCol0Tex")) != null;
                // (faceblink 2026-12-15) A layer left unset, Let's Go's shared defaults (chara_d_white / chara_d_alpha: the people's
                // unused slots, as their NormalMap, SphereMap and EmissionMask), lays nothing under the atlas: its own colours stay
                // [data: tr0011_00_grass (Erika) draws her irises under its eyes' alpha 0 (44% dark there), L1ColTex chara_d_white;
                // the white layer laid under them made her eyes blank white. The player characters' layers are real irises
                // (tr0001_00_eye_lyc_99) under white holes; Misty's, Lance's and Trace's holes are white texels themselves].
                bool unset = under && (m.Texture("LyCol0Tex") ?? "").StartsWith("chara_d_", StringComparison.Ordinal);
                if (unset) under = false;
                if (under) layer = Load(m.Texture("LyCol0Tex"));
                var emi = m.Flag("EmissionMaskUse") ? Load(m.Texture("EmissionMaskTex")) : null;
                float emiScale = m.Value("EmissionMaskVal", 1);

                var color = new byte[w * h * 4];
                byte[] glow = emi != null ? new byte[w * h * 4] : null;
                bool anyGlow = false;
                var (lu, lv) = Wrap(m, "LyCol0Tex");
                var (eu, ev) = Wrap(m, "EmissionMaskTex");
                float lsu = m.Value("Layer1UVScaleU", 1), lsv = m.Value("Layer1UVScaleV", 1), ltu = m.Value("Layer1UVTranslateU", 0), ltv = m.Value("Layer1UVTranslateV", 0);
                float lbu = m.Value("Layer1BaseU", 0), lbv = m.Value("Layer1BaseV", 0);
                // (padnon1) the rest cells of the material's mesh (its triangles' centres), in the baked texture's cells
                // (sx x columns across: a mirrored axis's two copies are one period of the game's sampler)
                int gridU = 0, gridV = 0;
                HashSet<int> restU = null, restV = null;
                if (under && faceGrids != null && faceGrids.TryGetValue(m.Name, out var grid))
                {
                    int nu = sx * grid.Columns, nv = sy * grid.Rows;
                    restU = new HashSet<int>(); restV = new HashSet<int>();
                    foreach (var c in Centres(model.Model, m.Name))
                    {
                        restU.Add(Mod((int)Math.Floor(((c.X - tu) * su + bu) * grid.Columns), nu));
                        restV.Add(Mod((int)Math.Floor(((c.Y - tv) * sv + bv) * grid.Rows), nv));
                    }
                    if (restU.Count > 0) { gridU = grid.Columns; gridV = grid.Rows; }
                }
                var l = new byte[4];
                var e = new byte[4];
                for (int y = 0; y < h; y++)
                {
                    float v = 1 - (y + 0.5f) / h;
                    for (int x = 0; x < w; x++)
                    {
                        float u = (x + 0.5f) / w;
                        var (gu, gv) = At(u, v);
                        int o = (y * w + x) * 4;
                        Sample(col, gu, gv, wu, wv, color, o);
                        if (under)
                        {
                            // the mesh UV this texel shows at the rest cell, the layer there, under the atlas by its alpha
                            float ru = gu, rv = gv;
                            if (gridU > 0)
                            {
                                ru += ToRest(restU, (int)Math.Floor(gu * gridU), sx * gridU) / (float)gridU;
                                rv += ToRest(restV, (int)Math.Floor(gv * gridV), sy * gridV) / (float)gridV;
                            }
                            float mu = (ru - bu) / (Math.Abs(su) > 1e-6f ? su : 1) + tu, mv = (rv - bv) / (Math.Abs(sv) > 1e-6f ? sv : 1) + tv;
                            Sample(layer, (mu - ltu + lbu) * lsu, (mv - ltv + lbv) * lsv, lu, lv, l, 0);
                            float a = color[o + 3] / 255f;
                            for (int c = 0; c < 3; c++) color[o + c] = (byte)Math.Round(l[c] + (color[o + c] - l[c]) * a);
                            color[o + 3] = 255;
                        }
                        else if (unset) color[o + 3] = 255; // (faceblink) the atlas's own colours, opaque as the under-bake leaves them
                        else if (layer != null)
                        {
                            Sample(layer, (u - ltu) * lsu + lbu, (v - ltv) * lsv + lbv, lu, lv, l, 0);
                            float a = l[3] / 255f;
                            for (int c = 0; c < 3; c++) color[o + c] = (byte)Math.Round(color[o + c] + (l[c] - color[o + c]) * a);
                        }
                        if (emi != null)
                        {
                            Sample(emi, gu, gv, eu, ev, e, 0);
                            float k = e[0] / 255f * emiScale;
                            if (k > 0.004f) anyGlow = true;
                            for (int c = 0; c < 3; c++) glow[o + c] = (byte)Math.Min(255, Math.Round(color[o + c] * k));
                            glow[o + 3] = 255;
                        }
                    }
                }
                string colorName = m.Name + "_color.png";
                result.Textures[colorName] = Png.Encode(color, w, h);
                map.BaseColorTexture = colorName;
                if (anyGlow)
                {
                    string glowName = m.Name + "_emission.png";
                    result.Textures[glowName] = Png.Encode(glow, w, h);
                    map.EmissiveTexture = glowName;
                }
                result.Mappings[m.Name] = map;
            }
            return result;
        }

        // (toon2) PokeDefaultShader's toon inputs for PokeSim/Toon (PokeSim's ToonMaterials; the program's reading: Docs/swsh-vfx-research.md
        // section 10): option Toon = "swsh"; the values and colours its light table, shadow colours, specular, sphere map and rim
        // read, the flags as 0 / 1; the colour's UV transform (the maps share it); the maps as the game's own pictures, unbaked
        // (rows top-down, as every PNG here): SwshAmbientMaskMap (AmbientTex), SwshEmissionMaskMap (EmissionMaskTex: r emission,
        // g the specular / rim / sphere mask), SwshLightTableMaskMap (LightTblTex, 16 rows), SwshSphereMap (SphereMapTex), and the
        // first two's wraps (AmbientWrapU / V, EmissionWrapU / V: 0 repeat, 1 clamp, 2 mirror; the GLB has one repeating sampler).
        static readonly string[] ToonValues =
        {
            "ColorUVScaleU", "ColorUVScaleV", "ColorUVTranslateU", "ColorUVTranslateV", "ColorBaseU", "ColorBaseV",
            "ConstantColor0Val", "ConstantColorSd0Val", "ConstantColorVal", "LightTblIndex", "LightMul", "SpecularPower", "SpecularScale",
            "RimPower", "RimStrength", "RimColorVal", "EmissionMaskVal", "OnGameEmissionVal", "SphereMapColorVal",
        };
        static readonly string[] ToonColors = { "ConstantColor0", "ConstantColorSd0", "ConstantColor", "DeepShadowColor", "SpecularColor", "RimColor", "RimColorShadow", "SphereMapColor" };
        static readonly string[] ToonFlags = { "AmbientMapEnable", "LightTableEnable", "RimMaskEnable", "SpecularMaskEnable", "EmissionMaskUse", "BaseColorAddEnable", "SphereMapEnable", "SphereMaskEnable" };

        static void Toon(SwshModelReader.Material m, MaterialData data, MaterialMapping map, Func<string, Bntx.Texture> load, Result result)
        {
            data.ShaderOptions["Toon"] = "swsh";
            foreach (var k in ToonValues) if (m.Values.TryGetValue(k, out var v)) data.Floats[k] = v;
            foreach (var k in ToonFlags) data.Floats[k] = m.Flag(k) ? 1 : 0;
            foreach (var k in ToonColors) if (m.Colors.TryGetValue(k, out var c)) data.Colors[k] = new Vector4(c.X, c.Y, c.Z, 1);
            void Map(string sampler, string slot, string wrap = null)
            {
                string file = m.Texture(sampler);
                if (file == null || !(load(file) is Bntx.Texture t)) return;
                if (!result.Textures.ContainsKey(file)) result.Textures[file] = Png.Encode(t.Rgba, t.Width, t.Height);
                data.Textures[slot] = file;
                map.Maps[slot] = file;
                if (wrap != null && m.Textures.TryGetValue(sampler, out var w)) { data.Floats[wrap + "WrapU"] = w.WrapU; data.Floats[wrap + "WrapV"] = w.WrapV; }
            }
            if (m.Flag("AmbientMapEnable")) Map("AmbientTex", "SwshAmbientMaskMap", "Ambient");
            Map("EmissionMaskTex", "SwshEmissionMaskMap", "Emission");
            if (m.Flag("LightTableEnable")) Map("LightTblTex", "SwshLightTableMaskMap");
            if (m.Flag("SphereMapEnable")) Map("SphereMapTex", "SwshSphereMap");
        }

        // (padnon1) The centres of the triangles drawn with this material in its first UV set (the game's: v up; stored v down).
        static IEnumerable<Vector2> Centres(ModelData model, string material)
        {
            foreach (var mesh in model.Meshes)
            {
                if (mesh.TexCoords.Count == 0 || mesh.TexCoords[0] == null) continue;
                var uv = mesh.TexCoords[0];
                foreach (var sub in mesh.SubMeshes)
                    if (sub.Material == material)
                        for (int i = 0; i + 2 < sub.Indices.Length; i += 3)
                        {
                            var c = (uv[sub.Indices[i]] + uv[sub.Indices[i + 1]] + uv[sub.Indices[i + 2]]) / 3;
                            yield return new Vector2(c.X, 1 - c.Y);
                        }
            }
        }

        // (padnon1) The cell step (-n/2..n/2) from cell k to the nearest rest cell on a ring of n cells (0 when k is one).
        static int ToRest(HashSet<int> rest, int k, int n)
        {
            k = Mod(k, n);
            for (int d = 0; d <= n / 2; d++)
            {
                if (rest.Contains(Mod(k + d, n))) return d;
                if (rest.Contains(Mod(k - d, n))) return -d;
            }
            return 0;
        }

        static int Mod(int a, int n) => ((a % n) + n) % n;

        // The vertices drawn with this material take their second UV set as their first (the bake is over the first), when the
        // mesh has one and no other material of the mesh draws those vertices; false (left as it is) otherwise.
        static bool UvOneAsFirst(ModelData model, string material, List<string> notes)
        {
            bool any = false;
            foreach (var mesh in model.Meshes)
            {
                var mine = new HashSet<int>();
                var others = new HashSet<int>();
                foreach (var sub in mesh.SubMeshes)
                    foreach (int i in sub.Indices) (sub.Material == material ? mine : others).Add(i);
                if (mine.Count == 0) continue;
                if (mesh.TexCoords.Count < 2 || mesh.TexCoords[0] == null || mesh.TexCoords[1] == null || mine.Overlaps(others))
                {
                    notes.Add($"material {material}: its layer's second UV set can't be moved to the first on {mesh.Name}");
                    return false;
                }
                foreach (int i in mine) mesh.TexCoords[0][i] = mesh.TexCoords[1][i];
                any = true;
            }
            return any;
        }

        static (int U, int V) Wrap(SwshModelReader.Material m, string sampler) => WrapOf(m, sampler);

        public static (int U, int V) WrapOf(SwshModelReader.Material m, string sampler) =>
            m.Textures.TryGetValue(sampler, out var t) ? (t.WrapU, t.WrapV) : (0, 0);

        // How many copies of the texture one 0..1 of the mesh's UVs spans (the baked size), 1..4.
        static int Tiles(float scale) => Math.Max(1, Math.Min(4, (int)Math.Ceiling(Math.Abs(scale) - 1e-3f)));

        // Nearest texel at (u, v) (the game's UVs, v up: image row 1 - v), wrapped per axis.
        static void Sample(Bntx.Texture t, float u0, float v0, int wrapU, int wrapV, byte[] dst, int at)
        {
            float u = Fold(u0, wrapU), v = Fold(v0, wrapV);
            int px = Math.Min(t.Width - 1, Math.Max(0, (int)(u * t.Width))), py = Math.Min(t.Height - 1, Math.Max(0, (int)((1 - v) * t.Height)));
            Buffer.BlockCopy(t.Rgba, (py * t.Width + px) * 4, dst, at, 4);
        }

        static float Fold(float c, int mode)
        {
            switch (mode)
            {
                case 1: case 3: return Math.Max(0, Math.Min(0.99999f, c));
                case 2:
                {
                    float m = c - 2 * (float)Math.Floor(c / 2);
                    return m > 1 ? 2 - m : m;
                }
                default: return c - (float)Math.Floor(c);
            }
        }
    }
}
