using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Model;
using PokeModelExporter.Sword;

namespace PokeModelExporter.Ctr
{
    // Ultra Sun/Moon's people (owner 2026-11-30: "convert them all the human models and map them here ... remember we got map
    // the eyes / mouth uv animation for expression too"; "ensure they port with their motions"): the battle trainers of GARC
    // a/1/7/4 (316 entries: 0 / 1 the players' skeletons p1_base / p2_base, then tr0001_00 .. tr1010_00: Hau tr0003_00,
    // Kukui tr0004_00, Gladion tr0005_00, the Kahunas, the Captains, the classes...), for PokeSim's trainer bodies.
    //   Entry: a "CM" container of 6: 0 the model pack (the model, its textures, its fragment shaders), 1 the battle motions
    //   (a motion list: u32 count (19), count u32 offsets from byte 4, 0 = none; each a GF motion pack), 2 the look-at bones
    //   (Spine2, Neck, Head: not read), 3 empty, 4 the blink (the Eye material's UV), 5 a mouth loop (the Mouth material's UV:
    //   talking; not read).
    //   Rig: GF's CamelCase names as Sword/Shield's (Origin > Waist (the body) > Spine1-3 > Neck > Head; Waist > Hips (the
    //   pelvis) > L/RThigh > L/RLeg > L/RFoot > L/RToe; L/RShoulder > L/RArm > L/RForeArm > L/RHand > L/RFingerA-E 1-3), the
    //   mouth's bones (Upper / Lower Jaw, Lip, LipA, Teeth, SideLip), the twist helpers (L/RArmEX, ForeArmEX), hair, cloth and
    //   bag bones, EffBall under RHand; 60-110 bones. Rest Euler angles read X first (as the Pokemon of a/0/9/4: CtrTrainer.Bake).
    //   Faces: texture atlases (the Eye material, on many the Mouth too), the cell picked by unit 0's UV translation, which
    //   every battle motion keys (CtrPokemon's faces work the same way).
    //   Battle motion slots, read from renders of every slot with its face (usp1, H:\PokeSimWork\usp1\research and
    //   film1_sheet.png): 0 the intro pose (26 frames: eyes shut, then open and ready), 1 the throw (48), 2 the recall (70: an
    //   arm out, a smile), 3 a held reaction loop (40: a hand on the head, the face on one cell all along, Hau's sheepish grin:
    //   the loss), 4 the stance loop (40, the rest face), 5 a thinking idle (75-90: arms crossed, eyes shut, then a smile), 10 a
    //   quicker throw (35), 15 a point forward (44, the rest face: the order), and on the 21 story characters 6 / 7 / 8 (77 /
    //   75 / 57-70: a beckon, a big throw, a hand to the head) and on Hau / Kukui 11-18 (their special battles; left out).
    //   Which slot the game plays when is our reading of the poses and faces, not the battle code's.
    // ExportBody: the model as a GLB as CtrPokemon writes a Pokemon's (the combiner baked into one texture per material for
    // glTFast, the 3DS materials beside it for PokeSim's PicaPokemon shader; face materials kept as their atlases with their
    // rest transform in the material extras "FaceSTx/y/z/w", Unity's _ST), meshes the stance hides marked hidden, and the
    // same scale-compensation helper nodes the set's clips need. ExportSet: the skeleton alone with the battle set's clips
    // under Scarlet/Violet's names (PartOf) and per clip the channels PokeSim's Sword/Shield people already play (SwshPeople's
    // types: "uv:<material>@u/@v" the atlas offsets, "vis:<mesh>", the plain face "eye_l:eye_close" / "eye_r:eye_close" /
    // "mouth:mouth_a" for a VRM wearing the set).
    // Our own code from the layouts in the files (Docs/usum-research.md "People").
    public static class UsumPeople
    {
        // The output's version (PokeSim's UsumTrainerBodies / TrainerMotions stamps): bump when either export changes.
        public const int Version = 2; // 2: atlas cells held, not slid (Step); the quick blink eye_blink01 from the model's own shut / half cells (BlinkCells), the plain face's shut from them (usp1 round 2)

        public const string Garc = "a/1/7/4";

        // The player's own a/1/7/4 (null without it).
        public sealed class Source : IDisposable
        {
            readonly GarcFile _people;
            readonly object _lock = new object();
            public string RomFs { get; }
            public string Stamp { get; }
            public int Count => _people.Count;

            Source(string romfs)
            {
                RomFs = romfs;
                string path = Path.Combine(romfs, "a", "1", "7", "4");
                _people = new GarcFile(path);
                Stamp = "a174 " + new FileInfo(path).Length;
            }

            public static Source Open(string romfs)
            {
                if (romfs == null || !File.Exists(Path.Combine(romfs, "a", "1", "7", "4"))) return null;
                try { return new Source(romfs); }
                catch (Exception) { return null; }
            }

            public List<byte[]> Parts(int entry)
            {
                byte[] d;
                lock (_lock) { if (entry < 0 || entry >= _people.Count) return null; d = _people.Read(entry); }
                return d == null ? null : CtrTrainer.Container(Lz11.Maybe(d));
            }

            public void Dispose() => _people.Dispose();
        }

        // Battle slot -> Scarlet/Violet's part (TrainerMotions.Part), null = left out.
        public static string PartOf(int slot) => slot switch
        {
            0 => "advent01_start",
            1 => "ballthrow01",
            2 => "ballreturn01_start",
            3 => "lose01_start",
            4 => "battlewait01_loop",
            5 => "battle_idle01",
            7 => "ballthrow03",
            10 => "ballthrow02",
            15 => "order01",
            _ => null,
        };

        // The clip's name in PokeSim: "<model>_1<slot>_<part>" ("tr0003_00_10004_battlewait01_loop"); the blink
        // "<model>_80004_eye_close01".
        public static string ClipName(string model, int slot) => PartOf(slot) is string part ? $"{model}_1{slot:0000}_{part}" : null;

        // The motion list's slots (null where empty).
        public static List<byte[]> Motions(byte[] list)
        {
            if (list == null || list.Length < 8) return new List<byte[]>();
            int n = BitConverter.ToInt32(list, 0);
            if (n <= 0 || n > 64 || 4 + 4 * n > list.Length) return new List<byte[]>();
            var offsets = new int[n];
            for (int i = 0; i < n; i++) offsets[i] = BitConverter.ToInt32(list, 4 + 4 * i);
            var o = new List<byte[]>(n);
            for (int i = 0; i < n; i++)
            {
                if (offsets[i] <= 0) { o.Add(null); continue; }
                int start = offsets[i] + 4, end = list.Length;
                for (int j = 0; j < n; j++) if (offsets[j] > offsets[i] && offsets[j] + 4 < end) end = offsets[j] + 4;
                if (start >= end || end > list.Length) { o.Add(null); continue; }
                var b = new byte[end - start];
                Array.Copy(list, start, b, 0, b.Length);
                o.Add(GfMotion.IsMotion(b) ? b : null);
            }
            return o;
        }

        // The entry's model name ("tr0003_00"), or null.
        public static string ModelName(Source source, int entry)
        {
            var parts = source?.Parts(entry);
            if (parts == null || parts.Count == 0 || !GfModelPack.IsPack(parts[0])) return null;
            try { return GfModelPack.Read(parts[0]).Models.FirstOrDefault()?.Name; }
            catch (Exception) { return null; }
        }

        // Whether the entry has a battle set PokeSim keeps (its stance at least).
        public static bool HasSet(Source source, int entry)
        {
            var parts = source?.Parts(entry);
            if (parts == null || parts.Count < 2) return false;
            var slots = Motions(parts[1]);
            return slots.Count > 4 && slots[4] != null;
        }

        public sealed class Person
        {
            public GfModelPack Pack;
            public GfModelPack.Model Gf;
            public ModelData Model;
            public string Name;
            public Dictionary<string, GfModelPack.Bone> Rest = new Dictionary<string, GfModelPack.Bone>();
            public List<(AnimationData Clip, GfMotion Motion)> Clips = new List<(AnimationData, GfMotion)>();
            public GfMotion Blink;
            public HashSet<string> Faces = new HashSet<string>();
        }

        // (research: the probe's blink survey)
        public static (string material, (Vector2 shut, Vector2? half)? cells)[] BlinkSurvey(Source source, int entry)
        {
            var p = Read(source, entry, new List<string>());
            if (p == null) return new (string, (Vector2, Vector2?)?)[0];
            return p.Gf.Materials.Where(m => p.Faces.Contains(m.Name) && IsEye(m.Name)).Select(m => (m.Name, BlinkCells(p, m))).ToArray();
        }

        static Person Read(Source source, int entry, List<string> notes)
        {
            var parts = source?.Parts(entry);
            if (parts == null || parts.Count == 0 || !GfModelPack.IsPack(parts[0])) return null;
            var pack = GfModelPack.Read(parts[0]);
            var gf = pack.Models.FirstOrDefault(m => m.Meshes.Count > 0) ?? pack.Models.FirstOrDefault();
            if (gf == null || gf.Bones.Count == 0) return null;
            var p = new Person { Pack = pack, Gf = gf, Name = gf.Name };
            p.Model = GfModelConvert.ToModel(gf, pack, out var warnings, restXFirst: true);
            p.Model.Name = gf.Name;
            notes.AddRange(warnings);
            foreach (var n in p.Model.Nodes) n.ScaleCompensate = n.GfFlags >= 0 && (n.GfFlags & 1) != 0;
            foreach (var b in gf.Bones) if (!p.Rest.ContainsKey(b.Name)) p.Rest[b.Name] = b;
            var bones = new HashSet<string>(p.Model.Nodes.Select(n => n.Name));
            var slots = parts.Count > 1 ? Motions(parts[1]) : new List<byte[]>();
            for (int s = 0; s < slots.Count; s++)
            {
                string name = ClipName(gf.Name, s);
                if (name == null || slots[s] == null) continue;
                GfMotion motion;
                try { motion = GfMotion.Read(slots[s]); }
                catch (Exception e) { notes.Add($"slot {s}: {e.Message}"); continue; }
                var clip = CtrTrainer.Bake(name, motion, p.Rest, restXFirst: true);
                clip.Tracks.RemoveAll(t => !bones.Contains(t.Bone));
                clip.Loop = name.EndsWith("_loop", StringComparison.Ordinal);
                p.Clips.Add((clip, motion));
            }
            if (parts.Count > 4 && GfMotion.IsMotion(parts[4]))
                try { p.Blink = GfMotion.Read(parts[4]); } catch (Exception e) { notes.Add("blink: " + e.Message); }
            foreach (var m in p.Clips.Select(c => c.Motion).Concat(p.Blink != null ? new[] { p.Blink } : new GfMotion[0]))
                foreach (var u in m.Uvs.Where(u => u.Unit == 0))
                    if (Moves(u.Channels[3]) || Moves(u.Channels[4])) p.Faces.Add(u.Material);
            p.Faces.RemoveWhere(f => !gf.Materials.Any(m => m.Name == f));
            return p;
        }

        static bool Moves(GfMotion.Curve c) => c != null && c.Animated; // (a constant counts: a clip may hold another cell throughout)

        // A face material's _ST at a motion frame (scale S, offset -S x T; halved on a mirrored axis as the bake's copies).
        static Vector4 St(GfModelPack.Material mat, GfMotion motion, float f)
        {
            var tc = mat.TexCoords.FirstOrDefault(t => t.Unit == 0);
            if (tc == null) return new Vector4(1, 1, 0, 0);
            var track = motion?.Uvs.FirstOrDefault(u => u.Material == mat.Name && u.Unit == 0);
            float ku = tc.WrapU == 3 ? 0.5f : 1, kv = tc.WrapV == 3 ? 0.5f : 1;
            float su = CtrTrainer.Eval(track?.Channels[0], f, tc.Scale.X), sv = CtrTrainer.Eval(track?.Channels[1], f, tc.Scale.Y);
            // (the translation picks an atlas cell: held from its key to the next, never slid between: usp1 round 2, the owner saw
            // Hau's eyes pass through the happy cell; the keys come in pairs a frame apart, which Hermite turned into a slide)
            float tu = Step(track?.Channels[3], f, tc.Translation.X), tv = Step(track?.Channels[4], f, tc.Translation.Y);
            return new Vector4(su * ku, sv * kv, -su * tu * ku, -sv * tv * kv);
        }

        // A channel's value held from each key to the next.
        static float Step(GfMotion.Curve c, float f, float rest)
        {
            if (c == null || !c.Animated) return rest;
            if (c.Frames == null || c.Values == null || c.Frames.Length == 0) return c.Constant;
            int i = 0;
            while (i + 1 < c.Frames.Length && c.Frames[i + 1] <= f + 1e-3f) i++;
            return c.Values[i];
        }

        // ---- the blink (usp1 round 2) ----
        // Sub-file 4 is no blink: on Hau it walks open -> the sparkle cell -> shut -> the happy ^^ cell -> open -> happy over 80
        // frames (a look through the atlas). The game's blinks are in the battle clips: a cell held a frame or two between
        // longer holds (Hau's throw: shut 2 frames, the half lid 1, then open; Kiawe's recall: the shut cell 3-4 frames; Gladion's
        // throw 5). Per
        // eye material the most frequent such short run is the shut cell, the short run most often after it the half lid
        // (none on models that blink in one step). Null without one.
        public static (Vector2 shut, Vector2? half)? BlinkCells(Person p, GfModelPack.Material mat)
        {
            var r = St(mat, null, 0);
            var rest = new Vector2(r.Z, r.W);
            var firsts = new Dictionary<Vector2, int>();
            var after = new Dictionary<(Vector2, Vector2), int>();
            foreach (var (clip, motion) in p.Clips)
            {
                if (!motion.Uvs.Any(u => u.Material == mat.Name && u.Unit == 0)) continue;
                var runs = new List<(Vector2 cell, int length)>();
                for (int f = 0; f <= motion.FrameCount; f++)
                {
                    var s = St(mat, motion, f);
                    var cell = new Vector2((float)Math.Round(s.Z, 3), (float)Math.Round(s.W, 3));
                    if (runs.Count > 0 && runs[runs.Count - 1].cell == cell) runs[runs.Count - 1] = (cell, runs[runs.Count - 1].length + 1);
                    else runs.Add((cell, 1));
                }
                for (int i = 1; i + 1 < runs.Count; i++)
                {
                    // (a short run after a long hold, in the open eye's column: the atlas's other column holds the happy ^^ and
                    // the other expressions, never part of a blink)
                    if (runs[i].length > 6 || runs[i].cell == rest || runs[i - 1].length <= 6 || Math.Abs(runs[i].cell.X - rest.X) > 1e-3f) continue;
                    firsts[runs[i].cell] = firsts.TryGetValue(runs[i].cell, out int n) ? n + 1 : 1;
                    if (runs[i + 1].length <= 2 && i + 2 < runs.Count && runs[i + 1].cell != rest && Math.Abs(runs[i + 1].cell.X - rest.X) < 1e-3f)
                        after[(runs[i].cell, runs[i + 1].cell)] = after.TryGetValue((runs[i].cell, runs[i + 1].cell), out int m) ? m + 1 : 1;
                }
            }
            // Checked against sub-file 4, whose 10-frame holds list the eye's states (on most: open, half lid, shut, then the
            // happy and other cells): the clips' shut cell must be one of them (Gladion's clips' short runs pick an expression),
            // the half lid is the state just before it when it is in the open eye's column. Without a clip's answer, the
            // cell the thinking idle holds shut, else sub-file 4's first state after the open one.
            var states = new List<Vector2>();
            if (p.Blink != null)
                for (int f = 0; f <= p.Blink.FrameCount; f++)
                {
                    var s = St(mat, p.Blink, f);
                    var cell = new Vector2((float)Math.Round(s.Z, 3), (float)Math.Round(s.W, 3));
                    if (states.Count == 0 || states[states.Count - 1] != cell) states.Add(cell);
                }
            Vector2? Before(Vector2 shut)
            {
                int i = states.IndexOf(shut);
                return i > 0 && states[i - 1] != rest && Math.Abs(states[i - 1].X - rest.X) < 1e-3f ? states[i - 1] : (Vector2?)null;
            }
            foreach (var kv in firsts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key.X).ThenBy(kv => kv.Key.Y))
                if (states.Count == 0 || states.Contains(kv.Key))
                {
                    var halves = after.Where(a => a.Key.Item1 == kv.Key).OrderByDescending(a => a.Value).ToList();
                    return (kv.Key, Before(kv.Key) ?? (halves.Count > 0 ? halves[0].Key.Item2 : (Vector2?)null));
                }
            // (no short run: the eyes the thinking idle, slot 5, holds shut longest; else the first state after the open one)
            var think = p.Clips.FirstOrDefault(c => c.Clip.Name.EndsWith("_battle_idle01", StringComparison.Ordinal)).Motion;
            if (think != null)
            {
                var held = new Dictionary<Vector2, int>();
                for (int f = 0; f <= think.FrameCount; f++)
                {
                    var st = St(mat, think, f);
                    var cell = new Vector2((float)Math.Round(st.Z, 3), (float)Math.Round(st.W, 3));
                    if (cell != rest && Math.Abs(cell.X - rest.X) < 1e-3f) held[cell] = held.TryGetValue(cell, out int n) ? n + 1 : 1;
                }
                if (held.Count > 0) { var shut = held.OrderByDescending(kv => kv.Value).First().Key; return (shut, Before(shut)); }
            }
            if (states.Count >= 2 && states[1] != rest && Math.Abs(states[1].X - rest.X) < 1e-3f) return (states[1], null);
            return null;
        }

        // The eye materials (named Eye / LEye / REye...), not the mouth's.
        static bool IsEye(string material) => material.IndexOf("Eye", StringComparison.OrdinalIgnoreCase) >= 0;

        // ---- the body ----

        public static SwshPeople.Body ExportBody(Source source, int entry)
        {
            var result = new SwshPeople.Body();
            var p = Read(source, entry, result.Notes);
            if (p == null) return null;
            var model = p.Model;
            // Meshes the stance hides at its first frame start hidden (the clips show them: "vis:").
            var stance = p.Clips.FirstOrDefault(c => c.Clip.Name.EndsWith("_battlewait01_loop", StringComparison.Ordinal)).Motion;
            if (stance != null)
                foreach (var (mesh, shown) in stance.Visibility)
                    if (shown != null && shown.Length > 0 && !shown[0])
                        foreach (var md in MeshesOf(model, mesh)) md.Hidden = true;
            // The same helper nodes the set's skeleton gets (ScaleCompensation over the same clips), then no clips.
            model.Animations.AddRange(p.Clips.Select(c => c.Clip));
            ScaleCompensation.Apply(model);
            model.Animations.Clear();

            var baked = CtrPokemon.Bake(model, p.Gf, p.Pack, p.Faces, result.Notes);
            foreach (var mesh in model.Meshes) mesh.Colors = null; // (baked in)
            model.StandardVertexColors = false;
            CtrPokemon.Pica(model, p.Gf, p.Pack, p.Faces, baked);
            foreach (var mat in p.Gf.Materials)
            {
                if (!p.Faces.Contains(mat.Name)) continue;
                var data = model.Materials.FirstOrDefault(x => x.Name == mat.Name);
                if (data == null) continue;
                var st = St(mat, null, 0);
                data.Floats["FaceSTx"] = st.X; data.Floats["FaceSTy"] = st.Y; data.Floats["FaceSTz"] = st.Z; data.Floats["FaceSTw"] = st.W;
            }
            result.Glb = GlbWriter.Write(model, baked.Textures, m => baked.Mappings.TryGetValue(m.Name, out var map) ? map : MaterialMapping.Default(m), null);
            return result;
        }

        static IEnumerable<MeshData> MeshesOf(ModelData model, string mesh) =>
            model.Meshes.Where(m => m.Name == mesh || m.Name.StartsWith(mesh + "_", StringComparison.Ordinal));

        // ---- the set ----

        public static SwshPeople.Set ExportSet(Source source, int entry)
        {
            var result = new SwshPeople.Set();
            var p = Read(source, entry, result.Notes);
            if (p == null || !p.Clips.Any(c => c.Clip.Name.EndsWith("_battlewait01_loop", StringComparison.Ordinal))) return null;
            var model = p.Model;
            var materials = p.Gf.Materials.Where(m => p.Faces.Contains(m.Name)).OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
            var blinks = new Dictionary<string, (Vector2 shut, Vector2? half)>();
            foreach (var m in materials)
                if (IsEye(m.Name) && BlinkCells(p, m) is var cells && cells != null) blinks[m.Name] = cells.Value;
            var shut = blinks.Count > 0
                ? blinks.ToDictionary(kv => kv.Key, kv => { var r = St(materials.First(m => m.Name == kv.Key), null, 0); return (new Vector2(r.Z, r.W), kv.Value.shut); })
                : ShutCell(p, materials);
            foreach (var kv in blinks) result.Notes.Add($"blink {kv.Key}: shut {kv.Value.shut}, half {(kv.Value.half?.ToString() ?? "none")}");
            var meshes = new HashSet<string>(model.Meshes.Select(m => m.Name));
            var clips = new List<(AnimationData Clip, GfMotion Motion)>(p.Clips);
            // The blink as its own clip (its UVs only), for the body's blinking and the plain face's reach.
            if (p.Blink != null)
            {
                var eye = new AnimationData { Name = $"{p.Name}_80004_eye_close01", FramesPerSecond = 30, FrameCount = Math.Max(1, p.Blink.FrameCount + 1) };
                // (one still track, so the clip isn't dropped as empty on its way through glTF)
                var waist = model.Nodes.FirstOrDefault(x => x.Name == "Waist") ?? model.Nodes[0];
                var times = Enumerable.Range(0, eye.FrameCount).Select(f => (float)f).ToArray();
                eye.Tracks.Add(new BoneTrackData
                {
                    Bone = waist.Name,
                    Translation = new Keys<Vector3> { Times = times, Values = times.Select(_ => waist.Translation).ToArray() },
                    Rotation = new Keys<Quaternion> { Times = (float[])times.Clone(), Values = times.Select(_ => waist.Rotation).ToArray() },
                    Scale = new Keys<Vector3> { Times = (float[])times.Clone(), Values = times.Select(_ => waist.Scale).ToArray() },
                });
                eye.Loop = true;
                clips.Add((eye, p.Blink));
            }
            // The quick blink (usp1 round 2, owner: "the blink should happen quicker"; never the happy cell): open, shut for two
            // frames, the half lid for one (as the game's own blinks in the clips), open: 4 frames at 30 fps, ~0.13 s.
            AnimationData quick = null;
            if (blinks.Count > 0)
            {
                quick = new AnimationData { Name = $"{p.Name}_80005_eye_blink01", FramesPerSecond = 30, FrameCount = 5 };
                var waist = model.Nodes.FirstOrDefault(x => x.Name == "Waist") ?? model.Nodes[0];
                var times = Enumerable.Range(0, quick.FrameCount).Select(f => (float)f).ToArray();
                quick.Tracks.Add(new BoneTrackData
                {
                    Bone = waist.Name,
                    Translation = new Keys<Vector3> { Times = times, Values = times.Select(_ => waist.Translation).ToArray() },
                    Rotation = new Keys<Quaternion> { Times = (float[])times.Clone(), Values = times.Select(_ => waist.Rotation).ToArray() },
                    Scale = new Keys<Vector3> { Times = (float[])times.Clone(), Values = times.Select(_ => waist.Scale).ToArray() },
                });
                var names = new List<string>();
                var cols = new List<float[]>();
                foreach (var m in materials)
                {
                    var r = St(m, null, 0);
                    var rest = new Vector2(r.Z, r.W);
                    var seq = new[] { rest, rest, rest, rest, rest };
                    if (blinks.TryGetValue(m.Name, out var b)) seq = new[] { rest, b.shut, b.shut, b.half ?? b.shut, rest };
                    names.Add($"uv:{m.Name}@u"); cols.Add(seq.Select(v => v.X).ToArray());
                    names.Add($"uv:{m.Name}@v"); cols.Add(seq.Select(v => v.Y).ToArray());
                }
                var shutness = new[] { 0f, 1, 1, 0.5f, 0 };
                names.Add("eye_l:eye_close"); cols.Add(shutness);
                names.Add("eye_r:eye_close"); cols.Add(shutness);
                var ch = new SwshPeople.Channels { Frames = 5, Names = names.ToArray(), Values = new float[5 * names.Count] };
                for (int f = 0; f < 5; f++) for (int c = 0; c < names.Count; c++) ch.Values[f * names.Count + c] = cols[c][f];
                result.Channels[quick.Name] = ch;
                model.Animations.Add(quick);
            }
            foreach (var (clip, motion) in clips)
            {
                result.Channels[clip.Name] = Sample(clip, motion, materials, shut, model, meshes);
                model.Animations.Add(clip);
            }
            ScaleCompensation.Apply(model);
            foreach (var (clip, _) in clips) result.Moving[clip.Name] = SwshPeople.Moving(model, clip);
            if (quick != null) result.Moving[quick.Name] = SwshPeople.Moving(model, quick);
            model.Meshes.Clear();
            model.Materials.Clear();
            result.Glb = GlbWriter.Write(model, new Dictionary<string, byte[]>(), null, null);
            return result;
        }

        // Per eye material: its rest offset and the blink's farthest one (the shut eye's cell).
        static Dictionary<string, (Vector2 rest, Vector2 shut)> ShutCell(Person p, List<GfModelPack.Material> materials)
        {
            var o = new Dictionary<string, (Vector2, Vector2)>();
            if (p.Blink == null) return o;
            foreach (var mat in materials)
            {
                if (!p.Blink.Uvs.Any(u => u.Material == mat.Name && u.Unit == 0)) continue;
                var r = St(mat, null, 0);
                var rest = new Vector2(r.Z, r.W);
                var far = rest;
                for (int f = 0; f <= p.Blink.FrameCount; f++)
                {
                    var s = St(mat, p.Blink, f);
                    var at = new Vector2(s.Z, s.W);
                    if ((at - rest).LengthSquared() > (far - rest).LengthSquared()) far = at;
                }
                if ((far - rest).LengthSquared() > 1e-6f) o[mat.Name] = (rest, far);
            }
            return o;
        }

        // A clip's channels at SwshPeople.Channels.Fps (the motions run at 30 too): the face atlases' offsets, the meshes'
        // visibility, the plain face (each eye's shut from the eye atlas against the blink's cell: 1 there, the part of the way
        // along that line elsewhere on it, 0 off it; the mouth's opening from the lower jaw's turn, as Sword/Shield's).
        static SwshPeople.Channels Sample(AnimationData clip, GfMotion motion, List<GfModelPack.Material> materials, Dictionary<string, (Vector2 rest, Vector2 shut)> shut, ModelData model, HashSet<string> meshes)
        {
            int frames = Math.Max(2, clip.FrameCount);
            var names = new List<string>();
            var columns = new List<Func<int, float>>();
            foreach (var mat in materials)
            {
                var m = mat;
                names.Add($"uv:{m.Name}@u"); columns.Add(f => St(m, motion, f).Z);
                names.Add($"uv:{m.Name}@v"); columns.Add(f => St(m, motion, f).W);
            }
            foreach (var (mesh, shown) in motion.Visibility)
            {
                if (shown == null || shown.Length == 0) continue;
                foreach (var md in MeshesOf(model, mesh))
                {
                    if (!meshes.Contains(md.Name) || names.Contains("vis:" + md.Name)) continue;
                    var s = shown;
                    names.Add("vis:" + md.Name);
                    columns.Add(f => s[Math.Min(f, s.Length - 1)] ? 1 : 0);
                }
            }
            var eye = materials.FirstOrDefault(x => shut.ContainsKey(x.Name));
            if (eye != null)
            {
                var (rest, closed) = shut[eye.Name];
                var line = closed - rest;
                float reach = line.LengthSquared();
                Func<int, float> close = f =>
                {
                    var s = St(eye, motion, f);
                    var d = new Vector2(s.Z, s.W) - rest;
                    float t = Vector2.Dot(d, line) / reach;
                    var off = d - line * t;
                    return off.LengthSquared() > reach * 0.01f ? 0 : Math.Max(0, Math.Min(1, t));
                };
                names.Add("eye_l:eye_close"); columns.Add(close);
                names.Add("eye_r:eye_close"); columns.Add(close);
            }
            var jaw = model.Nodes.FirstOrDefault(n => n.Name == "LowerJaw");
            var jawTrack = clip.Tracks.FirstOrDefault(t => t.Bone == "LowerJaw")?.Rotation;
            if (jaw != null && jawTrack != null && jawTrack.Values.Length > 0)
            {
                names.Add("mouth:mouth_a");
                columns.Add(f =>
                {
                    var q = Quaternion.Normalize(jawTrack.Values[Math.Min(f, jawTrack.Values.Length - 1)]);
                    float angle = 2 * (float)Math.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(q, jaw.Rotation)))) * 180 / (float)Math.PI;
                    return Math.Max(0, Math.Min(1, (angle - 2) / 15));
                });
            }
            var result = new SwshPeople.Channels { Frames = frames, Names = names.ToArray(), Values = new float[frames * names.Count] };
            for (int f = 0; f < frames; f++)
                for (int c = 0; c < names.Count; c++) result.Values[f * names.Count + c] = columns[c](f);
            return result;
        }
    }
}
