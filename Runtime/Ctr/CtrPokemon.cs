using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Model;
using PokeModelExporter.Scarlet;

namespace PokeModelExporter.Ctr
{
    // An Ultra Sun/Moon Pokemon as its own model (owner 2026-11-20: "support usum exclusive models so we have ultra necrozma"),
    // for the species and forms none of Scarlet/Violet, Legends Z-A and Sword/Shield have: a GLB and actor.json written like
    // the others (ActorManifest), so the game loads it as any model.
    //   Where: GARC a/0/9/4. Entry 0 is the game's table, one row per National Dex number (u16 first model, u8 model count,
    //   u8 flags: 2 = a female model after form 0's, 4 = forms); model k is entries 1 + 9k .. 9k + 9: 0 the model (a "PC"
    //   container of the model packs, the full model first, then the shadow model, and "PS" / "PC" containers of their
    //   fragment shaders), 1 its textures, 2 the shiny textures, 3 extra textures, 4 the battle motions (32 slots), 5 the
    //   Pokemon Refresh motions, 6 the field motions (0 wait, 2 walk, 3 run), 7 more, 8 data. Forms that look like another
    //   (Totems, Pumpkaboo's sizes, Battle Bond Greninja) have a 384-byte placeholder instead of a model.
    //   Skeleton: the bones' rest pose read X first (CtrTrainer.Bake, the motions' rest); names in Scarlet/Violet's spelling
    //   (UsumZClips.SnakeName, or a donor's names through the structural map, so SvExporter.BorrowClips finds them).
    //   Clips: battle slots 0 wait, 1 appear (roar01), 5 / 6 landing, 7 the forme change's pose (FormeChangeClip), 8 / 9 physical,
    //   12 / 13 special, 16 damage, 17 faint;
    //   field 0 / 2 / 3; renamed to Scarlet/Violet's clip names so the actor slots find them (SvName); 30 fps.
    //   Materials: the combiner (CtrTev) baked into one colour texture per material over the mesh's UVs with its vertex
    //   colours (CtrPokemon.Bake), drawn with Scarlet/Violet's lit shader; faces (materials whose UV translation the motions
    //   animate: the eye / iris / mouth atlases) are baked in the texture's own space and every clip carries their UV
    //   transform as "UVScaleOffset" tracks (as Sword/Shield's), the blink (battle slot 19 / 20) a texture-only face layer.
    // Our own code from the layouts in the files (Docs/usum-research.md "Pokemon models").
    public static class CtrPokemon
    {
        // The output's version (PokeSim's GameModels stamp for these models).
        public const int Version = 5; // 5: battle slot 7 kept as a clip (FormeChangeClip: Ultra Necrozma's burst for Ultra Sun/Moon's Ultra Burst scene 923, ultra1); 4: GF's segment scale compensation honoured (ScaleCompensate: bone flag bit 0, ScaleCompensation.Apply's helper nodes; usn1: Ultra Necrozma's hips no longer widen its legs); 3: the 3DS materials kept beside the bake (Pica: the units' textures, the lighting LUTs, rest normals in UV 1 / 2, tangents) for PokeSim's PicaPokemon shader (usm1); 2: textures read with v down from the decoded image's top (Sample): the face atlases showed the wrong cell
        public const string Game = "ultra-sun-moon";
        // (usn1 2026-11-28) GF's bone flag bit 0 = Maya's segment scale compensation [data + footage: every joint of the 44
        // Pokemon models has it (0x01; 0x02 the root, Origin and the skin nodes, 0x00 a few helpers); the clips key the scale of
        // each bone of a chain on its own (Taillow's hidden wings: arm_01, arm_02, hand and finger each 0.01), and Ultra
        // Necrozma's hips widen to 1.46 in its idle and Light That Burns the Sky while the game's legs keep their size (zref 21)].
        // Unity inherits every parent's scale, so the joints marked get ScaleCompensation.Apply's helper nodes. PokeSim's
        // POKESIM_USUM_SSC=before (GameModels' stamp " ssc0") = the scale passed down as before.
        public static bool ScaleCompensate = !string.Equals(Environment.GetEnvironmentVariable("POKESIM_USUM_SSC"), "before", StringComparison.OrdinalIgnoreCase);

        public sealed class Result
        {
            public ModelData Model;
            public byte[] Glb;
            public string ActorManifest, ModelName;
            public readonly List<string> Notes = new List<string>();
        }

        // ---- the index ----

        // The a/0/9/4 entry of a Pokemon's model (its first of nine files), or -1 when Ultra Sun/Moon has none for it.
        public static int Entry(UsumZClips.Source source, int dex, int form, int gender)
        {
            if (dex < 1 || dex > 1000 || form < 0) return -1;
            var table = source.Model(0);
            if (table == null || dex * 4 > table.Length) return -1;
            int at = (dex - 1) * 4;
            int first = BitConverter.ToUInt16(table, at), count = table[at + 2], flags = table[at + 3];
            if (count == 0) return -1;
            bool female = (flags & 2) != 0;
            int forms = count - (female ? 1 : 0);
            if (form >= forms) return -1;
            int k = first + (female ? (form == 0 ? (gender == 1 ? 1 : 0) : form + 1) : form);
            return 1 + 9 * k;
        }

        // Whether the entry holds a model (a placeholder is a few hundred bytes with empty sub-files).
        public static bool HasModel(UsumZClips.Source source, int entry)
        {
            if (entry < 0) return false;
            var subs = CtrTrainer.Container(source.Model(entry));
            return subs != null && subs.Count > 0 && subs[0] != null && subs[0].Length > 0x100;
        }

        static readonly string[] TypeNames =
            { "Normal", "Fighting", "Flying", "Poison", "Ground", "Rock", "Bug", "Ghost", "Steel", "Fire", "Water", "Grass", "Electric", "Psychic", "Ice", "Dragon", "Dark", "Fairy" };

        // A form's base stats (Showdown's order: HP, Atk, Def, SpA, SpD, Spe) and types from the personal table (a/0/1/7), or
        // nulls. Alternate forms: the species' entry names the first one (0x1C) and how many forms it has (0x20).
        public static (int[] Stats, string[] Types) Personal(UsumZClips.Source source, int dex, int form)
        {
            var p = source.Personal(dex);
            if (p == null || p.Length < 0x54) return (null, null);
            if (form > 0)
            {
                int index = BitConverter.ToUInt16(p, 0x1C), forms = p[0x20];
                if (index == 0 || form >= forms) return (null, null);
                p = source.Personal(index + form - 1);
                if (p == null || p.Length < 0x54) return (null, null);
            }
            var types = p[6] == p[7] ? new[] { Type(p[6]) } : new[] { Type(p[6]), Type(p[7]) };
            return (new int[] { p[0], p[1], p[2], p[4], p[5], p[3] }, types);
        }

        static string Type(byte t) => t < TypeNames.Length ? TypeNames[t] : "?";

        // ---- the export ----

        // Battle slot 7: the pose a form takes as it comes out of its forme change (Ultra Necrozma's, 90 frames: its light core
        // alone to frame 25, the body out of it from frame 33, by the slot's own mesh visibility), played by Ultra Sun/Moon's
        // Ultra Burst scene 923 (14 0 7 at 106) and every Mega Evolution scene (1168-1215, 14 0 7 at 80-113). No Scarlet/Violet
        // name: PokeSim plays it by this one (StagePresenter.UltraBurst).
        public const string FormeChangeClip = "00360_formechange01";

        // Battle motion slots -> Scarlet/Violet's clip names (null: left out).
        static string SvName(int slot) => slot switch
        {
            0 => "00001_battlewait01_loop",
            1 => "00300_roar01",
            7 => FormeChangeClip,
            5 => "00155_land02",
            6 => "00156_land01",
            8 => "00400_attack01",
            9 => "00410_attack02",
            12 => "00450_rangeattack01",
            13 => "00451_rangeattack03",
            16 => "00500_damage01",
            17 => "00520_down01_start",
            _ => null,
        };

        static string FieldName(int slot) => slot switch
        {
            0 => "00000_defaultwait01_loop",
            2 => "00030_walk01_loop",
            3 => "00100_run01_loop",
            _ => null,
        };

        // donor: the species' base form in Scarlet/Violet (its bone names, missing clips and look-at), null without one.
        // extend: more clips (the exclusive Z-Moves' motions: UsumZClips), as SvExporter.Options.Extend.
        public static Result Export(UsumZClips.Source source, int dex, int form, int gender, bool shiny, SvExporter.Donor donor = null,
            Func<ModelData, SvAnimController, Action<JsonWriter>> extend = null, Action<string> log = null)
        {
            int entry = Entry(source, dex, form, gender);
            if (!HasModel(source, entry) && gender == 1) entry = Entry(source, dex, form, 0);
            if (!HasModel(source, entry)) return null;
            var result = new Result();

            // The model, its fragment shaders and its textures as one pack.
            var blobs = new List<byte[]>();
            void Add(byte[] d)
            {
                var subs = CtrTrainer.Container(d) ?? Ps(d);
                if (subs == null) { if (d != null && d.Length > 0) blobs.Add(d); }
                else foreach (var x in subs) Add(x);
            }
            foreach (var s in CtrTrainer.Container(source.Model(entry))) Add(s);
            var texEntry = CtrTrainer.Container(source.Model(entry + (shiny ? 2 : 1))) ?? CtrTrainer.Container(source.Model(entry + 1));
            if (texEntry != null) foreach (var s in texEntry) Add(s);
            var pack = GfModelPack.FromBlobs("m", blobs);
            var gf = pack.Models.FirstOrDefault(m => m.Meshes.Count > 0 && !m.Materials.All(x => (x.FragmentShader ?? "").StartsWith("PressShadow", StringComparison.Ordinal)));
            if (gf == null || gf.Bones.Count == 0) return null;
            string modelName = result.ModelName = gf.Bones[0].Name;
            var model = result.Model = GfModelConvert.ToModel(gf, pack, out var warnings, restXFirst: true);
            model.Name = modelName;
            if (ScaleCompensate) foreach (var n in model.Nodes) n.ScaleCompensate = n.GfFlags >= 0 && (n.GfFlags & 1) != 0; // (usn1)
            foreach (var w in warnings) result.Notes.Add(w);
            var rest = new Dictionary<string, GfModelPack.Bone>();
            foreach (var b in gf.Bones) if (!rest.ContainsKey(b.Name)) rest[b.Name] = b;

            // ---- Clips (on the 3DS names first) ----
            var motions = new List<(string Name, GfMotion Motion)>();
            void Read(int file, Func<int, string> name)
            {
                var subs = CtrTrainer.Container(source.Model(entry + file));
                if (subs == null) return;
                for (int i = 0; i < subs.Count; i++)
                {
                    string n = name(i);
                    if (n == null || subs[i] == null || !GfMotion.IsMotion(subs[i])) continue;
                    try { motions.Add((n, GfMotion.Read(subs[i]))); }
                    catch (Exception e) { result.Notes.Add($"motion {file}/{i}: {e.Message}"); }
                }
            }
            Read(4, SvName);
            Read(6, FieldName);
            if (!motions.Any(m => m.Name == "00155_land02")) motions = motions.Select(m => m.Name == "00156_land01" ? ("00155_land02", m.Motion) : m).ToList();
            // The blink (battle slots 19 / 20: one per eye on some models) and the mouth (22) for the face layers.
            var blink = new List<GfMotion>();
            {
                var subs = CtrTrainer.Container(source.Model(entry + 4));
                if (subs != null)
                    foreach (int i in new[] { 19, 20 })
                        if (i < subs.Count && subs[i] != null && GfMotion.IsMotion(subs[i]))
                            try { var m = GfMotion.Read(subs[i]); if (m.Uvs.Count > 0) blink.Add(m); } catch (Exception) { }
            }

            // Face materials: unit 0's translation animated by some motion.
            var faceMaterials = new HashSet<string>();
            foreach (var m in motions.Select(x => x.Motion).Concat(blink))
                foreach (var u in m.Uvs.Where(u => u.Unit == 0))
                    if (Moves(u.Channels[3]) || Moves(u.Channels[4])) faceMaterials.Add(u.Material);

            var controller = new SvAnimController();
            foreach (var (name, motion) in motions)
            {
                var clip = CtrTrainer.Bake(name, motion, rest, restXFirst: true);
                clip.Loop = name.EndsWith("_loop", StringComparison.Ordinal);
                Visibility(clip, motion, model);
                if (FaceTracks(clip, motion, gf, faceMaterials, model) && !name.StartsWith("08", StringComparison.Ordinal))
                    controller.ClipFlags[name] = new List<string> { "blink_disable" };
                if (name.Contains("walk01_loop") || name.Contains("run01_loop")) PinOrigin(clip);
                model.Animations.Add(clip);
            }
            if (blink.Count > 0 && faceMaterials.Count > 0)
            {
                var eye = new AnimationData { Name = "08000_eye01", FramesPerSecond = 30, FrameCount = blink.Max(b => b.FrameCount + 1) };
                foreach (var b in blink) FaceTracks(eye, b, gf, faceMaterials, model, only: b.Uvs.Where(u => u.Unit == 0).Select(u => u.Material));
                // (the materials the blink leaves alone keep their rest transform in it too)
                FaceTracks(eye, new GfMotion(), gf, new HashSet<string>(faceMaterials.Where(f => !eye.MaterialTracks.Any(t => t.Material == f))), model);
                model.Animations.Add(eye);
                if (EyeLayer(eye, blink, gf) is SvAnimController.FaceLayer layer)
                {
                    controller.Faces.Add(layer);
                    result.Notes.Add("face eye01: " + string.Join(", ", layer.Poses.Select(p => $"{p.Name} {p.Time:0.###}")));
                }
            }

            // ---- Names: Scarlet/Violet's (the donor's by structure, else by spelling) ----
            var rename = new Dictionary<string, string>();
            if (donor != null)
                try
                {
                    var donorSkeleton = TrinityModelReader.ReadSkeletonOnly(donor.ModelName + ".trmdl", donor.Read);
                    if (donorSkeleton != null)
                        foreach (var kv in Sword.SwshImport.StructuralMap(donorSkeleton, model, unit: 1f)) rename[kv.Key] = kv.Value;
                    result.Notes.Add($"{rename.Count} bones named as {donor.ModelName}'s");
                }
                catch (Exception e) { result.Notes.Add("donor's skeleton: " + e.Message); }
            var taken = new HashSet<string>(rename.Values);
            foreach (var n in model.Nodes)
            {
                if (rename.ContainsKey(n.Name)) continue;
                string sn = UsumZClips.SnakeName(n.Name);
                if (sn != null && taken.Add(sn)) rename[n.Name] = sn;
            }
            foreach (var n in model.Nodes) if (rename.TryGetValue(n.Name, out var to)) n.Name = to;
            foreach (var c in model.Animations) foreach (var t in c.Tracks) if (rename.TryGetValue(t.Bone, out var to)) t.Bone = to;
            AddLocators(model);

            // The exclusive Z-Move motions (UsumZClips: they map by structure, so the names don't matter) and the donor's clips.
            Action<JsonWriter> more = null;
            if (extend != null)
                try { more = extend(model, controller); }
                catch (Exception e) { result.Notes.Add("extra clips left out: " + e.Message); }
            if (donor != null)
            {
                try { SvExporter.BorrowClips(model, donor, mainSetOnly: true); }
                catch (Exception e) { result.Notes.Add("borrowing: " + e.Message); }
                if (donor.Controller?.LookAt != null && donor.Controller.LookAt.Bones.All(b => model.Nodes.Any(n => n.Name == b.Name)))
                {
                    var look = new SvAnimController.LookAtInfo { Bone = donor.Controller.LookAt.Bone, MaxAngle = donor.Controller.LookAt.MaxAngle, Speed = donor.Controller.LookAt.Speed, Weight = donor.Controller.LookAt.Weight };
                    look.Bones.AddRange(donor.Controller.LookAt.Bones);
                    controller.LookAt = look; // (its eyes are another model's: left out)
                }
            }

            // (usn1) GF's segment scale compensation: after every clip is in (the Z clips, the donor's) and the node list is final.
            if (ScaleCompensate) result.Notes.Add($"scale compensation: {ScaleCompensation.Apply(model)} helper nodes");

            // ---- Materials and the file ----
            // The idle motion sets combiner constants (colour tracks, by the material's constant index): Ultra Necrozma's crystal
            // material turns its golden "Inc" texture on that way (constant 2's alpha 0 in the material, 1 in every motion).
            var idle = motions.FirstOrDefault(m => m.Name == "00001_battlewait01_loop").Motion ?? motions.FirstOrDefault().Motion;
            if (idle != null)
                foreach (var c in idle.Colors)
                {
                    var data = model.Materials.FirstOrDefault(m => m.Name == c.Material);
                    if (data == null) continue;
                    for (int s = 0; s < 6; s++)
                    {
                        if (!data.Floats.TryGetValue("ConstAssign" + s, out float assign) || (int)assign != c.Index) continue;
                        var v = data.Colors.TryGetValue("Constant" + s, out var old) ? old : Vector4.One;
                        data.Colors["Constant" + s] = new Vector4(CtrTrainer.Eval(c.Channels[0], 0, v.X), CtrTrainer.Eval(c.Channels[1], 0, v.Y),
                            CtrTrainer.Eval(c.Channels[2], 0, v.Z), CtrTrainer.Eval(c.Channels[3], 0, v.W));
                    }
                }
            var baked = Bake(model, gf, pack, faceMaterials, result.Notes);
            foreach (var mesh in model.Meshes) mesh.Colors = null; // (baked in)
            model.StandardVertexColors = false;
            Pica(model, gf, pack, faceMaterials, baked);
            result.Glb = GlbWriter.Write(model, baked.Textures, m => baked.Mappings.TryGetValue(m.Name, out var map) ? map : MaterialMapping.Default(m), null);
            var catalogEntry = new SvCatalog.Entry(dex, form, gender, modelName, "", "", new string[0], new string[0], "");
            result.ActorManifest = ActorManifest.Write(model, catalogEntry, null, shiny, controller, donor?.Controller, w =>
            {
                w.Name("game").Value(Game).Name("usumModel").Value(modelName).Name("usumEntry").Value(entry);
                more?.Invoke(w);
            });
            foreach (var n in result.Notes) log?.Invoke($"[Usum] {modelName}: {n}");
            return result;
        }

        static List<byte[]> Ps(byte[] d)
        {
            if (d == null || d.Length < 8 || d[0] != (byte)'P' || d[1] != (byte)'S') return null;
            var copy = (byte[])d.Clone();
            copy[1] = (byte)'C'; // (the same container layout under another tag: the fragment shaders)
            return CtrTrainer.Container(copy);
        }

        static bool Moves(GfMotion.Curve c) => c != null && c.Animated && c.Frames != null && c.Values != null && c.Values.Distinct().Count() > 1;

        // Mesh visibility per frame (motion section 6) onto every mesh the GF mesh became.
        static void Visibility(AnimationData clip, GfMotion motion, ModelData model)
        {
            foreach (var (mesh, shown) in motion.Visibility)
            {
                if (shown == null || shown.Length == 0) continue;
                foreach (var md in model.Meshes.Where(m => m.Name == mesh || m.Name.StartsWith(mesh + "_", StringComparison.Ordinal)))
                {
                    if (shown.All(x => x == shown[0])) { clip.VisibilityTracks.Add(new VisibilityTrackData { Mesh = md.Name, Fixed = shown[0] }); continue; }
                    var times = new List<float>(); var values = new List<bool>();
                    for (int f = 0; f < shown.Length; f++)
                        if (f == 0 || shown[f] != shown[f - 1]) { times.Add(f); values.Add(shown[f]); }
                    clip.VisibilityTracks.Add(new VisibilityTrackData { Mesh = md.Name, Keys = new Keys<bool> { Times = times.ToArray(), Values = values.ToArray() } });
                }
            }
        }

        // The face materials' unit-0 UV transform per frame as "UVScaleOffset" (Unity's _ST: scale S, offset -S x T, the GF
        // transform uv' = S (uv - T) with no rotation; a mirrored axis is baked as two copies, so its _ST is halved).
        // True when the motion moves a face.
        static bool FaceTracks(AnimationData clip, GfMotion motion, GfModelPack.Model gf, HashSet<string> faceMaterials, ModelData model, IEnumerable<string> only = null)
        {
            bool moves = false;
            var which = only != null ? new HashSet<string>(only.Where(faceMaterials.Contains)) : faceMaterials;
            foreach (var name in which)
            {
                var mat = gf.Materials.FirstOrDefault(m => m.Name == name);
                var tc = mat?.TexCoords.FirstOrDefault(t => t.Unit == 0);
                if (tc == null) continue;
                var track = motion.Uvs.FirstOrDefault(u => u.Material == name && u.Unit == 0);
                float ku = tc.WrapU == 3 ? 0.5f : 1, kv = tc.WrapV == 3 ? 0.5f : 1;
                int frames = Math.Max(1, clip.FrameCount);
                var times = new List<float>(); var bu = new List<float>(); var bv = new List<float>();
                for (int f = 0; f < frames; f++)
                {
                    float su = CtrTrainer.Eval(track?.Channels[0], f, tc.Scale.X), sv = CtrTrainer.Eval(track?.Channels[1], f, tc.Scale.Y);
                    float tu = CtrTrainer.Eval(track?.Channels[3], f, tc.Translation.X), tv = CtrTrainer.Eval(track?.Channels[4], f, tc.Translation.Y);
                    float ou = -su * tu * ku, ov = -sv * tv * kv;
                    if (f > 0 && Math.Abs(ou - bu[bu.Count - 1]) < 1e-5f && Math.Abs(ov - bv[bv.Count - 1]) < 1e-5f) continue;
                    // (held cells: a key just before each change holds the old one)
                    if (f > 0 && f - 1 > times[times.Count - 1]) { times.Add(f - 1); bu.Add(bu[bu.Count - 1]); bv.Add(bv[bv.Count - 1]); }
                    times.Add(f); bu.Add(ou); bv.Add(ov);
                }
                if (times.Count > 1) moves = true;
                Keys<float> Const(float x) => new Keys<float> { Times = new[] { 0f }, Values = new[] { x } };
                string mesh = model.Meshes.FirstOrDefault(m => m.SubMeshes.Any(sm => sm.Material == name))?.Name;
                clip.MaterialTracks.Add(new MaterialTrackData
                {
                    Mesh = mesh, Material = name, Parameter = "UVScaleOffset",
                    R = Const(tc.Scale.X * ku), G = Const(tc.Scale.Y * kv),
                    B = new Keys<float> { Times = times.ToArray(), Values = bu.ToArray() },
                    A = new Keys<float> { Times = (float[])times.ToArray().Clone(), Values = bv.ToArray() },
                });
            }
            return moves;
        }

        // The blink as a face layer: open at the frame showing the rest cell, shut at the frame farthest from it, half shut
        // at a frame between (if any) before it; normalized times of the eye01 clip.
        static SvAnimController.FaceLayer EyeLayer(AnimationData eye, List<GfMotion> blink, GfModelPack.Model gf)
        {
            var b = blink[0];
            var u = b.Uvs.FirstOrDefault(x => x.Unit == 0 && Moves(x.Channels[4])) ?? b.Uvs.FirstOrDefault(x => x.Unit == 0 && Moves(x.Channels[3]));
            if (u == null) return null;
            var tc = gf.Materials.FirstOrDefault(m => m.Name == u.Material)?.TexCoords.FirstOrDefault(t => t.Unit == 0);
            int frames = b.FrameCount + 1;
            int ch = Moves(u.Channels[4]) ? 4 : 3;
            float restValue = ch == 4 ? (tc?.Translation.Y ?? 0) : (tc?.Translation.X ?? 0);
            var d = Enumerable.Range(0, frames).Select(f => Math.Abs(CtrTrainer.Eval(u.Channels[ch], f, restValue) - restValue)).ToArray();
            int open = Array.FindIndex(d, x => x < 1e-3f);
            float max = d.Max();
            int close = Array.FindIndex(d, x => x > max - 1e-3f);
            if (open < 0 || close < 0 || max < 1e-3f) return null;
            int half = -1;
            for (int f = 0; f < close; f++) if (d[f] > 1e-3f && d[f] < max - 1e-3f) { half = f; break; }
            float n = Math.Max(1, eye.FrameCount - 1);
            var layer = new SvAnimController.FaceLayer { Name = "eye01", Clip = eye.Name, Parameter = "eye_int" };
            layer.Poses.Add(new SvAnimController.FacePose { Name = "open", Value = 1, Time = open / n });
            if (half >= 0) layer.Poses.Add(new SvAnimController.FacePose { Name = "halfclose", Value = 2, Time = half / n });
            layer.Poses.Add(new SvAnimController.FacePose { Name = "close", Value = 3, Time = close / n });
            if (close > open) layer.Blink.Add(new SvAnimController.FaceSegment { From = open / n, To = close / n, Speed = 2.5f });
            return layer;
        }

        // Walking and running loops carry the body forward on the origin: pinned in place, the speed kept (as SvExporter's).
        static void PinOrigin(AnimationData clip)
        {
            var track = clip.Tracks.FirstOrDefault(t => (t.Bone == "Origin" || t.Bone == "origin") && t.Translation != null && t.Translation.Values.Length > 1);
            if (track == null) return;
            var keys = track.Translation;
            var first = keys.Values[0]; var last = keys.Values[keys.Values.Length - 1];
            float travel = new Vector2(last.X - first.X, last.Z - first.Z).Length();
            if (travel < 1e-3f) return;
            for (int i = 0; i < keys.Values.Length; i++) keys.Values[i] = new Vector3(first.X, keys.Values[i].Y, first.Z);
            float seconds = (keys.Times[keys.Times.Length - 1] - keys.Times[0]) / 30f;
            if (seconds > 0) clip.RootSpeed = travel / seconds;
        }

        // The effect points the stage anchors on (the 3DS models have none of Scarlet/Violet's): the head's centre, the
        // mouth, the body's centre, on the bones that carry them.
        static void AddLocators(ModelData model)
        {
            int Find(params string[] names)
            {
                foreach (var n in names) { int i = model.Nodes.FindIndex(x => x.Name == n); if (i >= 0) return i; }
                return -1;
            }
            void Add(string name, int bone)
            {
                if (bone < 0 || model.Nodes.Any(n => n.Name == name)) return;
                model.Nodes.Add(new NodeData { Name = name, Parent = bone, IsLocator = true, LocatorSet = "usum" });
            }
            Add("eff_headcenter01", Find("head"));
            Add("eff_mouth01", Find("jaw", "mouth", "head"));
            Add("eff_center01", Find("spine_01", "spine", "waist"));
        }

        // ---- the bake ----

        public sealed class Baked
        {
            public readonly Dictionary<string, byte[]> Textures = new Dictionary<string, byte[]>();
            public readonly Dictionary<string, MaterialMapping> Mappings = new Dictionary<string, MaterialMapping>();
        }

        // Each material's combiner evaluated into one colour texture: over the mesh's first UV set (rasterised per triangle,
        // with its vertex colours), or for a face material over its own texture (the clips move the UVs over it).
        public static Baked Bake(ModelData model, GfModelPack.Model gf, GfModelPack pack, HashSet<string> faceMaterials, List<string> notes)
        {
            var result = new Baked();
            var textures = new Dictionary<string, GfModelPack.Texture>();
            foreach (var t in pack.Textures)
                if (t.Rgba != null)
                {
                    textures[t.Name] = t;
                    string bare = t.Name.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) ? t.Name.Substring(0, t.Name.Length - 4) : t.Name + ".tga";
                    if (!textures.ContainsKey(bare)) textures[bare] = t;
                }
            for (int mi = 0; mi < gf.Materials.Count && mi < model.Materials.Count; mi++)
            {
                var mat = gf.Materials[mi];
                var data = model.Materials[mi];
                var map = new MaterialMapping { Roughness = 0.8f };
                result.Mappings[data.Name] = map;
                data.Shader = "Standard"; // (PokeSim/SvPokemon's lit path: SvMaterials)
                data.ShaderOptions["CtrShader"] = mat.FragmentShader ?? "";
                // Render state: alpha test (0x104: enable bit 0, reference bits 8-15), blending (0x100 bit 8), culling (0x040).
                uint alphaTest = Reg(data, "pica.alphaTest"), colorOp = Reg(data, "pica.colorOp"), cull = Reg(data, "pica.cull");
                bool blend = (colorOp & 0x100) != 0 && (Reg(data, "pica.blend") & 0xFFFF0000) != 0x01010000;
                map.AlphaBlend = blend;
                if (!blend && (alphaTest & 1) != 0) map.AlphaCutoff = Math.Max(0.02f, (alphaTest >> 8 & 0xFF) / 255f);
                map.DoubleSided = (cull & 3) == 0;
                data.AlphaType = blend ? "Blend" : null;

                var tev = new CtrTev(data);
                var units = new (GfModelPack.Texture Tex, GfModelPack.TexCoord Tc)[4];
                foreach (var tc in mat.TexCoords)
                    if (tc.Unit >= 0 && tc.Unit < 4 && units[tc.Unit].Tex == null && textures.TryGetValue(tc.Texture, out var tx)) units[tc.Unit] = (tx, tc);
                if (units[0].Tex == null && !tev.Valid) { notes.Add($"material {mat.Name}: no texture, no combiner"); continue; }
                bool face = faceMaterials.Contains(mat.Name);
                int w0 = units[0].Tex?.Width ?? 64, h0 = units[0].Tex?.Height ?? 64;
                var s0 = units[0].Tc?.Scale ?? Vector2.One;
                byte[] rgba; int w, h;
                if (face)
                {
                    // Over the texture (two copies on a mirrored axis: FaceTracks halves the _ST there).
                    int sx = units[0].Tc?.WrapU == 3 ? 2 : 1, sy = units[0].Tc?.WrapV == 3 ? 2 : 1;
                    w = w0 * sx; h = h0 * sy;
                    rgba = new byte[w * h * 4];
                    var tex = new Vector4[4];
                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                        {
                            // (the output is read by the engine with v up from its bottom row: its row y is the material's v at 1 - y / h)
                            float u = (x + 0.5f) / w * sx, v = (1 - (y + 0.5f) / h) * sy;
                            for (int k = 0; k < 4; k++)
                                tex[k] = units[k].Tex == null ? Vector4.One : Sample(units[k].Tex, u, v, units[k].Tc.WrapU, units[k].Tc.WrapV);
                            Put(rgba, (y * w + x) * 4, tev.Valid ? tev.Eval(Vector4.One, tex) : tex[0]);
                        }
                }
                else
                {
                    int tiles(float s) => Math.Max(1, Math.Min(4, (int)Math.Ceiling(Math.Abs(s) - 1e-3f)));
                    w = Math.Min(2048, w0 * tiles(s0.X)); h = Math.Min(2048, h0 * tiles(s0.Y));
                    rgba = new byte[w * h * 4];
                    var covered = new bool[w * h];
                    foreach (var mesh in model.Meshes)
                        foreach (var sm in mesh.SubMeshes.Where(s => s.Material == data.Name))
                            Raster(mesh, sm, units, tev, rgba, covered, w, h);
                    if (!covered.Any(c => c)) { notes.Add($"material {mat.Name}: no triangles"); continue; }
                    Dilate(rgba, covered, w, h, 8);
                }
                string file = mat.Name + "_color.png";
                result.Textures[file] = Png.Encode(rgba, w, h);
                map.BaseColorTexture = file;
                data.Textures["BaseColorMap"] = file;
            }
            return result;
        }

        // ---- the 3DS materials as they are (usm1, owner 2026-11-28: "also work on usum shaders for the pokemon") ----
        // Beside the bake (which stays the GLB's base colour: the browser's glTFast materials and POKESIM_USUM_PICA=before draw
        // it), what PokeSim's PicaPokemon shader needs to draw each material as the 3DS does, lit by the scene's light:
        //   maps PicaTex0..2     the material's texture units as decoded (rows top-down: the material's v after its transform
        //                        runs down from the top row), PicaLut its lighting tables (256 x 1: R / G / B = the tables in
        //                        slots 6 / 5 / 4, reflection R / G / B, ordered by input from -1 to 1 for a signed input)
        //   options pica.pokemon "1"; floats Face (1: unit 0's transform is the clips' UVScaleOffset track, halved on a
        //                        mirrored axis as the bake's: FaceMirrorU / V = 2)
        //   UV sets 1 / 2        the rest normal (GF space): (x, y), (z, 0) as the engine reads them (stored v-flipped); the
        //                        Pokemon's normal maps are in the model's own space (bump unit 2 of the PokeNormal vertex shader,
        //                        which turns the light into the skinned model frame: Docs/usum-research.md "Fragment lighting")
        //   TANGENT              a tangent made from the rest normal alone (RestTangent), so the shader rebuilds each vertex's
        //                        skinning rotation from (rest normal, rest tangent) -> (skinned normal, skinned tangent).
        public static void Pica(ModelData model, GfModelPack.Model gf, GfModelPack pack, HashSet<string> faceMaterials, Baked baked)
        {
            var textures = new Dictionary<string, GfModelPack.Texture>();
            foreach (var t in pack.Textures)
                if (t.Rgba != null)
                {
                    textures[t.Name] = t;
                    string bare = t.Name.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) ? t.Name.Substring(0, t.Name.Length - 4) : t.Name + ".tga";
                    if (!textures.ContainsKey(bare)) textures[bare] = t;
                }
            for (int mi = 0; mi < gf.Materials.Count && mi < model.Materials.Count; mi++)
            {
                var mat = gf.Materials[mi];
                var data = model.Materials[mi];
                if (!baked.Mappings.TryGetValue(data.Name, out var map)) baked.Mappings[data.Name] = map = new MaterialMapping { Roughness = 0.8f };
                data.ShaderOptions["pica.pokemon"] = "1";
                foreach (var tc in mat.TexCoords)
                {
                    if (tc.Unit < 0 || tc.Unit > 2 || map.Maps.ContainsKey("PicaTex" + tc.Unit) || !textures.TryGetValue(tc.Texture, out var tex)) continue;
                    string file = "pica_" + tex.Name + ".png";
                    if (!baked.Textures.ContainsKey(file)) baked.Textures[file] = Png.Encode(tex.Rgba, tex.Width, tex.Height);
                    map.Maps["PicaTex" + tc.Unit] = file;
                }
                bool face = faceMaterials.Contains(mat.Name);
                data.Floats["Face"] = face ? 1 : 0;
                var tc0 = mat.TexCoords.FirstOrDefault(t => t.Unit == 0);
                data.Floats["FaceMirrorU"] = face && tc0?.WrapU == 3 ? 2 : 1;
                data.Floats["FaceMirrorV"] = face && tc0?.WrapV == 3 ? 2 : 1;
                // The lighting tables: R / G / B = slots 6 / 5 / 4 (reflection R / G / B), by input (0x1D0's abs-off bits
                // 25 / 21 / 17: signed, -1..1 over the row; else 0..1).
                var state = mat.Commands.Length > 0 ? Ctr.Pica.Last(mat.Commands) : new Dictionary<int, uint>();
                uint absOff = state.TryGetValue(0x1D0, out var ab) ? ab : 0;
                var rgba = new byte[256 * 4];
                int found = 0;
                for (int ch = 0; ch < 3; ch++)
                {
                    int slot = 6 - ch;
                    GfModelPack.Lut lut = null;
                    foreach (var h in mat.LutHashes) if (h != 0 && gf.Luts.TryGetValue(h, out var l) && l.Slot == slot) { lut = l; break; }
                    if (lut != null) found++;
                    bool signed = (absOff >> (25 - 4 * ch) & 1) != 0;
                    for (int j = 0; j < 256; j++)
                    {
                        float v = lut == null ? 0 : lut.Values[signed ? (j - 128) & 255 : j];
                        rgba[j * 4 + ch] = (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
                    }
                }
                for (int j = 0; j < 256; j++) rgba[j * 4 + 3] = 255;
                if (found > 0)
                {
                    string lutFile = mat.Name + "_lut.png";
                    baked.Textures[lutFile] = Png.Encode(rgba, 256, 1);
                    map.Maps["PicaLut"] = lutFile;
                }
            }
            foreach (var mesh in model.Meshes)
            {
                if (mesh.Normals == null || mesh.Positions == null) continue;
                int n = mesh.Positions.Length;
                while (mesh.TexCoords.Count < 3) mesh.TexCoords.Add(new Vector2[n]);
                var a = new Vector2[n]; var b = new Vector2[n];
                mesh.Tangents = new Vector4[n];
                for (int v = 0; v < n; v++)
                {
                    var nr = mesh.Normals[v];
                    a[v] = new Vector2(nr.X, 1 - nr.Y); b[v] = new Vector2(nr.Z, 1); // (glTF v down: the engine reads 1 - v)
                    mesh.Tangents[v] = new Vector4(RestTangent(nr), 1);
                }
                mesh.TexCoords[1] = a; mesh.TexCoords[2] = b;
            }
        }

        // A tangent from the normal alone (the shader makes the same one from the rest normal in UV 1 / 2).
        public static Vector3 RestTangent(Vector3 n)
        {
            var axis = Math.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
            var t = Vector3.Cross(n, axis);
            return t.LengthSquared() > 1e-12f ? Vector3.Normalize(t) : Vector3.UnitX;
        }

        static uint Reg(MaterialData m, string key) =>
            m.ShaderOptions.TryGetValue(key, out var s) && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : 0;

        static void Put(byte[] o, int at, Vector4 c)
        {
            o[at] = (byte)Math.Round(Math.Clamp(c.X, 0, 1) * 255); o[at + 1] = (byte)Math.Round(Math.Clamp(c.Y, 0, 1) * 255);
            o[at + 2] = (byte)Math.Round(Math.Clamp(c.Z, 0, 1) * 255); o[at + 3] = (byte)Math.Round(Math.Clamp(c.W, 0, 1) * 255);
        }

        // One sub-mesh's triangles over the output (its first UV set, glTF's v down = image rows), every texel's combiner
        // inputs interpolated: the vertex colour and each unit's texture at that unit's transform of the UVs (S (uv - T)).
        static void Raster(MeshData mesh, SubMeshData sm, (GfModelPack.Texture Tex, GfModelPack.TexCoord Tc)[] units, CtrTev tev, byte[] o, bool[] covered, int w, int h)
        {
            if (mesh.TexCoords.Count == 0) return;
            var uv0 = mesh.TexCoords[0];
            var idx = sm.Indices;
            var tex = new Vector4[4];
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                int a = idx[t], b = idx[t + 1], c = idx[t + 2];
                var pa = uv0[a]; var pb = uv0[b]; var pc = uv0[c];
                // (a triangle past the 0..1 tile is moved back into it: the sampler repeats)
                var shift = new Vector2(MathF.Floor(Math.Min(pa.X, Math.Min(pb.X, pc.X)) + 1e-4f), MathF.Floor(Math.Min(pa.Y, Math.Min(pb.Y, pc.Y)) + 1e-4f));
                var A = (pa - shift) * new Vector2(w, h); var B = (pb - shift) * new Vector2(w, h); var C = (pc - shift) * new Vector2(w, h);
                float area = (B.X - A.X) * (C.Y - A.Y) - (C.X - A.X) * (B.Y - A.Y);
                if (Math.Abs(area) < 1e-8f) continue;
                int x0 = Math.Max(0, (int)MathF.Floor(Math.Min(A.X, Math.Min(B.X, C.X)))), x1 = Math.Min(w - 1, (int)MathF.Ceiling(Math.Max(A.X, Math.Max(B.X, C.X))));
                int y0 = Math.Max(0, (int)MathF.Floor(Math.Min(A.Y, Math.Min(B.Y, C.Y)))), y1 = Math.Min(h - 1, (int)MathF.Ceiling(Math.Max(A.Y, Math.Max(B.Y, C.Y))));
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        var p = new Vector2(x + 0.5f, y + 0.5f);
                        float wa = ((B.X - p.X) * (C.Y - p.Y) - (C.X - p.X) * (B.Y - p.Y)) / area;
                        float wb = ((C.X - p.X) * (A.Y - p.Y) - (A.X - p.X) * (C.Y - p.Y)) / area;
                        float wc = 1 - wa - wb;
                        const float e = -0.02f;
                        if (wa < e || wb < e || wc < e) continue;
                        var col = mesh.Colors != null ? mesh.Colors[a] * wa + mesh.Colors[b] * wb + mesh.Colors[c] * wc : Vector4.One;
                        for (int k = 0; k < 4; k++)
                        {
                            if (units[k].Tex == null) { tex[k] = Vector4.One; continue; }
                            var set = mesh.TexCoords[0];
                            var g = set[a] * wa + set[b] * wb + set[c] * wc; // glTF space (v down)
                            var tc = units[k].Tc;
                            float u = tc.Scale.X * (g.X - tc.Translation.X), v = tc.Scale.Y * ((1 - g.Y) - tc.Translation.Y);
                            tex[k] = Sample(units[k].Tex, u, v, tc.WrapU, tc.WrapV);
                        }
                        int at = y * w + x;
                        Put(o, at * 4, tev.Valid ? tev.Eval(col, tex) : tex[0] * col);
                        covered[at] = true;
                    }
            }
        }

        // Nearest texel at the material's (u, v), wrapped per axis (PICA: 0 clamp, 1 border, 2 repeat, 3 mirror). The decoded
        // image (PicaTexture) runs v down from its top row [data: the face atlases: Castform's and Pikachu's eye meshes sit at
        // v 0.77-0.99 (fraction) at rest, which must show the open eye, the atlas's bottom row, and +0.25 in V steps one row up:
        // the half-shut eye; read with v up, the rest pose showed the top row's shut eye]. A mesh-space bake is the same either
        // way (the output follows the UVs); the face atlases, whose UVs the clips move, are not.
        static Vector4 Sample(GfModelPack.Texture t, float u, float v, uint wu, uint wv)
        {
            u = Fold(u, wu); v = Fold(v, wv);
            int px = Math.Min(t.Width - 1, Math.Max(0, (int)(u * t.Width))), py = Math.Min(t.Height - 1, Math.Max(0, (int)(v * t.Height)));
            int i = (py * t.Width + px) * 4;
            return new Vector4(t.Rgba[i], t.Rgba[i + 1], t.Rgba[i + 2], t.Rgba[i + 3]) / 255f;
        }

        static float Fold(float c, uint mode)
        {
            switch (mode)
            {
                case 0: case 1: return Math.Clamp(c, 0, 0.99999f);
                case 3: { float m = c - 2 * MathF.Floor(c / 2); return m > 1 ? 2 - m : m; }
                default: return c - MathF.Floor(c);
            }
        }

        // Texels no triangle covered take their covered neighbours' colour (no seams where the filtering reaches past an edge).
        static void Dilate(byte[] o, bool[] covered, int w, int h, int passes)
        {
            for (int p = 0; p < passes; p++)
            {
                var next = (bool[])covered.Clone();
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int at = y * w + x;
                        if (covered[at]) continue;
                        int n = 0; int r = 0, g = 0, b = 0, a = 0;
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int xx = x + dx, yy = y + dy;
                                if (xx < 0 || yy < 0 || xx >= w || yy >= h || !covered[yy * w + xx]) continue;
                                int q = (yy * w + xx) * 4;
                                r += o[q]; g += o[q + 1]; b += o[q + 2]; a += o[q + 3]; n++;
                            }
                        if (n == 0) continue;
                        o[at * 4] = (byte)(r / n); o[at * 4 + 1] = (byte)(g / n); o[at * 4 + 2] = (byte)(b / n); o[at * 4 + 3] = (byte)(a / n);
                        next[at] = true;
                    }
                Array.Copy(next, covered, covered.Length);
            }
        }
    }
}
