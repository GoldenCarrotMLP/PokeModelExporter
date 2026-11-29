using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Model;
using PokeModelExporter.Scarlet;

namespace PokeModelExporter.Ctr
{
    // Ultra Sun/Moon's exclusive Z-Moves as clips on Scarlet/Violet's models (SvExporter.Options.Extend, beside Sword/Shield's
    // signature clips): each exclusive Z-Move is a pair of battle scripts (a/0/8/8: the Pokemon's power-up, then the attack)
    // whose command 15 plays the Pokemon's own motions (a/0/8/7) one after another. Per species they are chained on the
    // scripts' frames (each motion from its record's frame until the next starts; held on its last frame, or looped when
    // flagged), baked on Ultra Sun/Moon's skeleton of that species (a/0/9/4, rest Euler X first: CtrTrainer.Bake) and moved
    // onto the Scarlet/Violet model:
    //   rename: the rigs are the same (every keyed USUM joint has an SV node with the same parent and rest pose:
    //           SwshImport.StructuralMap, metres both sides), the tracks renamed;
    //   aimed:  joints the structural map misses but SV has by name (CamelCase -> snake case, the limbs by role) take their
    //           USUM counterpart's change of world orientation from its rest pose, on SV's rest (bone lengths SV's).
    // The 3DS faces are texture atlases (the eye / mouth material's UV offset picks a cell): the cells are read per frame and
    // baked onto SV's face bones (SwshImport.BakeFace) where the atlas layout is checked by eye (Pikachu's family, Lycanroc).
    // Clips: "usum_z<move>_power" (the power-up script's motions) and "usum_z<move>" (the attack script's), registered in
    // actor.json "usumMoves" (ModelManifest.Moves, game "ultra-sun-moon"). Docs/usum-research.md "Exclusive Z-Move motions".
    public static partial class UsumZClips
    {
        public const string Prefix = "usum_z";
        public const string Game = "ultra-sun-moon";

        // An exclusive Z-Move of one Showdown species: the move's number, Ultra Sun/Moon's model of it (a/0/9/4 entry, its
        // root bone's name to check it), its two scripts, and whether its face atlas is the checked layout.
        public sealed class Entry
        {
            public int Move; public string MoveName, Species, Model; public int ModelEntry, PowerScript, AttackScript; public bool Face;
            public Entry(int move, string moveName, string species, string model, int modelEntry, int power, bool face)
            { Move = move; MoveName = moveName; Species = species; Model = model; ModelEntry = modelEntry; PowerScript = power; AttackScript = power + 1; Face = face; }
            // (usg2 2026-11-28) A Pokemon-specific signature scene (UsumZClips.Signatures): one script, its Pokemon's battle slots
            // (command 14 on the attacker: a/0/9/4 entry + 4, sub-file = slot) chained, no power-up; Names: 3DS bones -> the
            // target model's where neither the structure nor SnakeName finds them (Mega Rayquaza's streamers).
            public bool Signature;
            public Dictionary<string, string> Names;
            public Entry(int move, string moveName, string species, string model, int modelEntry, int script, Dictionary<string, string> names)
            { Move = move; MoveName = moveName; Species = species; Model = model; ModelEntry = modelEntry; PowerScript = 0; AttackScript = script; Signature = true; Names = names; }
            public string ClipName => Signature ? SignaturePrefix + Move : Prefix + Move;
        }

        // Found from the files (pokemodelexporter ctr-zmatch: the a/0/9/4 models whose bones hold every bone the scripts'
        // motions key; ctr-zbones --summary: the SV model of the species has the same rig). Script pairs 966-1009 and
        // 1010/1011; 982/983 (Guardian of Alola) and 994 move no Pokemon (the Tapus' spirit is a model of the scene).
        public static readonly Entry[] All =
        {
            new Entry(658, "Catastropika", "Pikachu", "pm0025_00", 334, 966, true),
            new Entry(702, "Extreme Evoboost", "Eevee", "pm0133_00", 1738, 968, false),
            new Entry(701, "Pulverizing Pancake", "Snorlax", "pm0143_00", 1837, 970, false),
            new Entry(703, "Genesis Supernova", "Mew", "pm0151_00", 1927, 972, false),
            new Entry(695, "Sinister Arrow Raid", "Decidueye", "pm0843_00", 9325, 974, false),
            new Entry(696, "Malicious Moonsault", "Incineroar", "pm0846_00", 9352, 976, false),
            new Entry(697, "Oceanic Operetta", "Primarina", "pm0849_00", 9379, 978, false),
            new Entry(700, "Stoked Sparksurfer", "Raichu-Alola", "pm0026_61", 433, 980, false),
            new Entry(699, "Soul-Stealing 7-Star Strike", "Marshadow", "pm0883_00", 10486, 984, false),
            new Entry(719, "10,000,000 Volt Thunderbolt", "Pikachu-Original", "pm0025_18", 352, 986, true),
            new Entry(719, "10,000,000 Volt Thunderbolt", "Pikachu-Hoenn", "pm0025_18", 361, 986, true),
            new Entry(719, "10,000,000 Volt Thunderbolt", "Pikachu-Sinnoh", "pm0025_18", 370, 986, true),
            new Entry(719, "10,000,000 Volt Thunderbolt", "Pikachu-Unova", "pm0025_18", 379, 986, true),
            new Entry(719, "10,000,000 Volt Thunderbolt", "Pikachu-Kalos", "pm0025_18", 388, 986, true),
            new Entry(719, "10,000,000 Volt Thunderbolt", "Pikachu-Alola", "pm0025_18", 397, 986, true),
            new Entry(719, "10,000,000 Volt Thunderbolt", "Pikachu-Partner", "pm0025_24", 406, 986, true),
            // (two scripts, two models of one skeleton: taken as the disguised form's first, as the models' order)
            new Entry(726, "Let's Snuggle Forever", "Mimikyu", "pm0819_11", 10198, 988, false),
            new Entry(726, "Let's Snuggle Forever", "Mimikyu-Busted", "pm0819_11", 10207, 990, false),
            new Entry(728, "Clangorous Soulblaze", "Kommo-o", "pm0818_00", 10279, 992, false),
            new Entry(727, "Splintered Stormshards", "Lycanroc", "pm0829_11", 9568, 996, true),
            new Entry(727, "Splintered Stormshards", "Lycanroc-Midnight", "pm0829_12", 9577, 998, true),
            new Entry(727, "Splintered Stormshards", "Lycanroc-Dusk", "pm0829_13", 9586, 1000, true),
            new Entry(724, "Searing Sunraze Smash", "Necrozma-Dusk-Mane", "pm0865_12", 10441, 1008, false),
            new Entry(725, "Menacing Moonraze Maelstrom", "Lunala", "pm0874_00", 10360, 1002, false),
            new Entry(725, "Menacing Moonraze Maelstrom", "Necrozma-Dawn-Wings", "pm0865_13", 10450, 1004, false),
            new Entry(724, "Searing Sunraze Smash", "Solgaleo", "pm0873_00", 10351, 1006, false),
            new Entry(723, "Light That Burns the Sky", "Necrozma-Ultra", "pm0865_14", 10459, 1010, false),
        };

        // (research, ctr-zclips --aim: every joint but the root by name and aimed, to check the aimed path on a rig whose
        // answer is known)
        public static bool AimAllForTest;
        // The motions' mesh visibility carried onto the clips (false: bones only, as before UsumZVersion 4).
        public static bool CarryVisibility = true;
        // The script's speed records on the attacker (19) applied to the chain (false: every motion runs on, as before UsumZVersion 4).
        public static bool HoldOnSpeed = true;
        // The 3DS's one-letter side prefixes in mesh names (LWingSkin, RCloakSkin, LCapSkin) matched to SV's left_ / right_ meshes
        // when the visibility is carried over (false: dropped, as before UsumZVersion 8: Decidueye's spread wings never showed).
        public static bool SideMeshNames = true;
        public static string TraceBone; // (research, ctr-zclips --trace <bone>: its world position every 15 frames)

        // The trainer's own motions in the exclusive scripts (command 161 on target 4: a/0/8/7 entries of the player's poses,
        // the near side's (20) and the far side's (21)), each with whether a script loops it. For TrainerMotions (PokeSim:
        // retargeted onto the avatar as "zusum_<id>", like the type Z dances).
        public static List<(int Id, bool Loop)> TrainerMotionsOf(Func<int, byte[]> script)
        {
            var found = new Dictionary<int, bool>();
            foreach (int s in All.SelectMany(e => new[] { e.PowerScript, e.AttackScript }).Distinct())
            {
                Sesd seq;
                try { seq = Sesd.Read(script(s)); } catch (Exception) { continue; }
                foreach (var r in seq.Records.Where(r => r.Command == 161 && r.Int(0) == 4))
                    found[r.Int(1)] = (found.TryGetValue(r.Int(1), out bool l) && l) || r.Bool(2);
            }
            return found.Select(kv => (kv.Key, kv.Value)).OrderBy(x => x.Key).ToList();
        }

        public static Entry For(string species) => All.FirstOrDefault(e => string.Equals(e.Species, species, StringComparison.OrdinalIgnoreCase));

        // One clip as built: its name, the script and how it went (for the log and the report).
        public sealed class Built
        {
            public Entry Entry;
            public string Power, Attack, Path, Face, Shown = "";
            public int PowerFrames, AttackFrames, Impact, Mapped, Keyed, Aimed;
            public float WorstMm, PowerTravel, AttackTravel; public int AttackTravelFrame; public string WorstBone;
        }

        // The model's "usumMoves" (ModelManifest reads them into Moves, as Sword/Shield's "moves").
        public static Action<JsonWriter> Manifest(Built b) => w =>
        {
            if (b == null || b.Attack == null) return;
            w.Name("usumMoves").BeginObject()
                .Name(b.Entry.Move.ToString(System.Globalization.CultureInfo.InvariantCulture)).BeginObject()
                .Name("game").Value(Game).Name("sequence").Value(b.Entry.AttackScript.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Name("clip").Value(b.Attack).Name("clipFrame").Value(0).Name("frames").Value(b.AttackFrames).Name("fps").Value(30)
                .Name("impact").Value(b.Impact);
            if (b.Power != null) w.Name("powerClip").Value(b.Power).Name("powerFrames").Value(b.PowerFrames);
            w.EndObject().EndObject();
        };

        // The player's Ultra Sun/Moon files (an extracted RomFS with a/0/8/7, a/0/8/8 and a/0/9/4), read entry by entry.
        public sealed class Source : IDisposable
        {
            readonly GarcFile _models, _motions, _scripts;
            readonly object _lock = new object();
            public readonly string RomFs, Stamp;

            Source(string romfs)
            {
                RomFs = romfs;
                _models = new GarcFile(Path.Combine(romfs, "a", "0", "9", "4"));
                _motions = new GarcFile(Path.Combine(romfs, "a", "0", "8", "7"));
                _scripts = new GarcFile(Path.Combine(romfs, "a", "0", "8", "8"));
                long Len(string p) => new FileInfo(Path.Combine(romfs, "a", "0", p.Substring(0, 1), p.Substring(1))).Length;
                Stamp = $"{Len("94")}-{Len("87")}-{Len("88")}";
            }

            // The extracted RomFS in a games folder (<games>/ultra-sun-moon/[update|base]/RomFS), or null.
            public static string FindRomFs(string games)
            {
                if (games == null) return null;
                string root = Path.Combine(games, Game);
                foreach (var sub in new[] { "update", "base", "" })
                    foreach (var romfs in new[] { Path.Combine(root, sub, "RomFS"), Path.Combine(root, sub, "romfs"), Path.Combine(root, sub) })
                        if (File.Exists(Path.Combine(romfs, "a", "0", "8", "7")) && File.Exists(Path.Combine(romfs, "a", "0", "8", "8"))) return romfs;
                return null;
            }

            // Null without the three files.
            public static Source TryOpen(string romfs)
            {
                if (romfs == null) return null;
                foreach (var p in new[] { "9/4", "8/7", "8/8" })
                    if (!File.Exists(Path.Combine(romfs, "a", "0", p.Replace('/', Path.DirectorySeparatorChar)))) return null;
                return new Source(romfs);
            }

            public byte[] Model(int entry) { lock (_lock) return _models.Read(entry); }
            public byte[] Motion(int id) { lock (_lock) return _motions.Read(id); }
            public byte[] Script(int id) { lock (_lock) return _scripts.Read(id); }
            // The personal table (a/0/1/7: one 0x54-byte entry per species, then the alternate forms'), for CtrPokemon's
            // form check; null without the file.
            GarcFile _personal;
            public byte[] Personal(int i)
            {
                lock (_lock)
                {
                    if (_personal == null)
                    {
                        string path = Path.Combine(RomFs, "a", "0", "1", "7");
                        if (!File.Exists(path)) return null;
                        _personal = new GarcFile(path);
                    }
                    return i >= 0 && i < _personal.Count ? _personal.Read(i) : null;
                }
            }

            // The hook for SvExporter.Options.Extend; null when the species has no exclusive Z-Move with motions.
            public Func<ModelData, SvAnimController, Action<JsonWriter>> ExtendFor(string species, Action<string> log = null, Action<Built> built = null)
            {
                var entry = For(species);
                var z = entry == null ? null : (Func<ModelData, SvAnimController, Action<JsonWriter>>)((sv, controller) =>
                {
                    var b = Apply(sv, controller, this, entry, log);
                    built?.Invoke(b);
                    return Manifest(b);
                });
                // (usg2) and its Pokemon-specific signature scene (Signatures; off: SignaturesOn = false)
                var sig = SignatureFor(species);
                var s = sig == null ? null : (Func<ModelData, SvAnimController, Action<JsonWriter>>)((sv, controller) =>
                {
                    var b = Apply(sv, controller, this, sig, log);
                    built?.Invoke(b);
                    return SignatureManifest(b);
                });
                return Both(z, s);
            }

            public void Dispose() { _models.Dispose(); _motions.Dispose(); _scripts.Dispose(); _personal?.Dispose(); }
        }

        // Combines two Extend hooks (Sword/Shield's and these): both add to the model, both write their manifest parts.
        public static Func<ModelData, SvAnimController, Action<JsonWriter>> Both(Func<ModelData, SvAnimController, Action<JsonWriter>> a, Func<ModelData, SvAnimController, Action<JsonWriter>> b)
        {
            if (a == null) return b;
            if (b == null) return a;
            return (m, c) =>
            {
                var wa = a(m, c);
                var wb = b(m, c);
                return w => { wa?.Invoke(w); wb?.Invoke(w); };
            };
        }

        // ---- the conversion ----

        // Ultra Sun/Moon's skeleton of a model entry (rest Euler X first, metres) and its bones' rest values for baking.
        public static (ModelData Skeleton, Dictionary<string, GfModelPack.Bone> Bones) Skeleton(Source source, Entry e, Action<string> log)
        {
            var subs = CtrTrainer.Container(source.Model(e.ModelEntry));
            if (subs == null || subs.Count == 0) return (null, null);
            var blobs = new List<byte[]>();
            void Add(byte[] d) { var s = CtrTrainer.Container(d); if (s == null) blobs.Add(d); else foreach (var x in s) Add(x); }
            foreach (var s in subs) Add(s);
            var pack = GfModelPack.FromBlobs(e.Model, blobs);
            var gf = pack.Models.OrderByDescending(m => m.Bones.Count).FirstOrDefault();
            if (gf == null || gf.Bones.Count == 0) return (null, null);
            if (!gf.Bones[0].Name.StartsWith(e.Model, StringComparison.Ordinal))
                log?.Invoke($"[UsumZ] a/0/9/4 entry {e.ModelEntry} is {gf.Bones[0].Name}, not {e.Model}: another dump? left out");
            if (!gf.Bones[0].Name.StartsWith(e.Model, StringComparison.Ordinal)) return (null, null);
            var skel = new ModelData { Name = e.Model };
            var index = new Dictionary<string, int>();
            var rest = new Dictionary<string, GfModelPack.Bone>();
            foreach (var b in gf.Bones)
            {
                index[b.Name] = skel.Nodes.Count;
                rest[b.Name] = b;
                skel.Nodes.Add(new NodeData { Name = b.Name, Translation = b.Translation * GfModelConvert.Scale, Rotation = XFirst(b.Rotation), Scale = b.Scale });
            }
            for (int i = 0; i < gf.Bones.Count; i++)
                if (!string.IsNullOrEmpty(gf.Bones[i].Parent) && index.TryGetValue(gf.Bones[i].Parent, out int p) && p < i) skel.Nodes[i].Parent = p;
            return (skel, rest);
        }

        static Quaternion XFirst(Vector3 e) =>
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, e.Z) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, e.Y) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, e.X);

        // A script's Pokemon clip: its command-15 motions on the attacker (target 0; the near side's, variant 20, or
        // both sides' 0) chained on the script's frames, through the end of the last motion that doesn't loop (a looping
        // last motion runs to the script's end). Face rows per frame: eye U, V, mouth U, V offsets. Null without motions.
        // slotsEntry (a signature scene, usg2): its command 14 on the attacker instead, each a battle slot of the model entry
        // (slot 0, the wait loop it goes back to at the end, and 16, the damage reaction, aren't part of the move's motion).
        static (AnimationData Clip, float[][] Face, bool Eye, bool Mouth, int Impact, List<VisibilityTrackData> Shown) Chain(Source source, int script, string name, ModelData skel, Dictionary<string, GfModelPack.Bone> rest, int slotsEntry = -1)
        {
            var seq = Sesd.Read(source.Script(script));
            int playCommand = slotsEntry >= 0 ? 14 : 15;
            var plays = seq.Records.Where(r => r.Command == playCommand && r.Int(0) == 0 && (r.Variant == 0 || r.Variant == 20) && (slotsEntry < 0 || (r.Int(1) != 0 && r.Int(1) != 16))).OrderBy(r => r.Start)
                .Select(r => (r.Start, Id: r.Int(1), Loop: r.Bool(2))).ToList();
            // (a signature scene with the move kind's motion instead, 18 (who, code): Ash-Greninja's 1057 plays code 41 at 7, its slot 12)
            if (slotsEntry >= 0 && plays.Count == 0)
                plays = seq.Records.Where(r => r.Command == 18 && r.Int(0) == 0 && (r.Variant == 0 || r.Variant == 20) && MotionCodeSlot.ContainsKey(r.Int(1))).OrderBy(r => r.Start)
                    .Select(r => (r.Start, Id: MotionCodeSlot[r.Int(1)], Loop: false)).ToList();
            if (plays.Count == 0) return (null, null, false, false, 0, null);
            var motions = new Dictionary<int, GfMotion>();
            var slots = slotsEntry >= 0 ? CtrTrainer.Container(source.Model(slotsEntry + 4)) : null;
            foreach (var p in plays)
                if (!motions.ContainsKey(p.Id))
                {
                    if (slotsEntry >= 0)
                    {
                        if (slots == null || p.Id >= slots.Count || slots[p.Id] == null || !GfMotion.IsMotion(slots[p.Id])) return (null, null, false, false, 0, null);
                        motions[p.Id] = GfMotion.Read(slots[p.Id]);
                        continue;
                    }
                    var d = source.Motion(p.Id);
                    var subs = GfMotion.IsMotion(d) ? null : CtrTrainer.Container(d);
                    motions[p.Id] = GfMotion.Read(subs != null && subs.Count > 0 ? subs[0] : d);
                }
            var last = plays[plays.Count - 1];
            // (the clip starts at the first motion's record: the script starts it there, CtrSequencePlayer's command 15)
            int offset = plays[0].Start;
            // (a signature scene's last motion runs to its own end past the script's: Ash-Greninja's rangeattack01 keeps the back
            // shuriken hidden to 47 of its 50 frames, the 37-frame scene handing back at 30 of them)
            int frames = (last.Loop ? seq.Length : slotsEntry >= 0 ? last.Start + motions[last.Id].FrameCount + 1 : Math.Min(Math.Max(1, seq.Length), last.Start + motions[last.Id].FrameCount + 1)) - offset;
            frames = Math.Max(frames, 2);
            // The hit on the foe (the attack script): its first damage motion (command 14 on target 1, motion 16 [code
            // Battle.cro 0x56630]), else the damage moment (118: the HP gauge drains [code 0x4dff4]), else its first shake
            // (26), else where it is shown again after being hidden, else the end of the motions. (Before UsumZVersion 3 a
            // shake came first: Lunala's and Solgaleo's early shakes at 209 / 161 instead of their hits at 643 / 626.)
            int First(Func<Sesd.Record, bool> which) => seq.Records.Where(which).Select(r => r.Start).DefaultIfEmpty(-1).Min();
            int impact = First(r => r.Command == 14 && r.Int(0) == 1 && r.Int(1) == 16);
            if (impact < 0) impact = First(r => r.Command == 118);
            if (impact < 0) impact = First(r => (r.Command == 14 && r.Int(0) == 1 && r.Int(1) != 0) || (r.Command == 26 && r.Int(0) == 1));
            if (impact < 0)
            {
                bool hidden = false;
                foreach (var r in seq.Records.Where(r => r.Command == 10 && r.Int(0) == 1).OrderBy(r => r.Start))
                {
                    if (!r.Bool(1)) hidden = true;
                    else if (hidden && r.Start > 0) { impact = r.Start; break; }
                }
            }
            impact -= offset;
            if (impact < 0 || impact >= frames) impact = frames - 1;

            var baked = motions.ToDictionary(kv => kv.Key, kv => CtrTrainer.Bake("m", kv.Value, rest, restXFirst: true));
            // The attacker's motion speed (19 on target 0: Snuggle Forever's freeze 15-35 holds the motion, the trainer's (162) and
            // the camera clip's (48) with it) [data + footage, wave 11]: a motion's own frame counts only the frames it ran.
            var speedAt = new Dictionary<int, float>();
            foreach (var r in seq.Records.Where(r => r.Command == 19 && r.Int(0) == 0 && (r.Variant == 0 || r.Variant == 20)).OrderBy(r => r.Start))
                speedAt[r.Start] = r.Float(1);
            float Speed(int scriptFrame) { float v = 1; foreach (var kv in speedAt) if (kv.Key <= scriptFrame) v = kv.Value; return v; }
            var pick = new (int Id, int T)[frames];
            for (int f = 0; f < frames; f++)
            {
                var p = plays[0];
                foreach (var x in plays) if (x.Start <= f + offset) p = x;
                int len = motions[p.Id].FrameCount + 1, t = Math.Max(0, f + offset - p.Start);
                if (speedAt.Count > 0 && HoldOnSpeed)
                {
                    float run = 0;
                    for (int k = p.Start; k < f + offset; k++) run += Speed(k);
                    t = Math.Max(0, (int)MathF.Floor(run + 1e-4f));
                }
                pick[f] = (p.Id, p.Loop ? t % Math.Max(1, len - 1) : Math.Min(t, len - 1));
            }
            var clip = new AnimationData { Name = name, FramesPerSecond = 30, FrameCount = frames, Loop = false };
            var times = Enumerable.Range(0, frames).Select(i => (float)i).ToArray();
            foreach (string bone in baked.Values.SelectMany(c => c.Tracks.Select(t => t.Bone)).Distinct())
            {
                var node = skel.Nodes.FirstOrDefault(n => n.Name == bone);
                if (node == null) continue;
                var tr = new Vector3[frames]; var ro = new Quaternion[frames]; var sc = new Vector3[frames];
                for (int f = 0; f < frames; f++)
                {
                    var track = baked[pick[f].Id].Tracks.FirstOrDefault(t => t.Bone == bone);
                    int k = pick[f].T;
                    tr[f] = track != null ? track.Translation.Values[Math.Min(k, track.Translation.Values.Length - 1)] : node.Translation;
                    ro[f] = track != null ? track.Rotation.Values[Math.Min(k, track.Rotation.Values.Length - 1)] : node.Rotation;
                    sc[f] = track != null ? track.Scale.Values[Math.Min(k, track.Scale.Values.Length - 1)] : node.Scale;
                    if (f > 0 && Quaternion.Dot(ro[f], ro[f - 1]) < 0) ro[f] = Quaternion.Negate(ro[f]);
                }
                clip.Tracks.Add(new BoneTrackData
                {
                    Bone = bone,
                    Translation = new Keys<Vector3> { Times = times, Values = tr },
                    Rotation = new Keys<Quaternion> { Times = (float[])times.Clone(), Values = ro },
                    Scale = new Keys<Vector3> { Times = (float[])times.Clone(), Values = sc },
                });
            }
            // The face's atlas offsets per frame (unit 0 of the eye and mouth materials): eye U, V (the first eye material),
            // mouth U, V, then the left and the right eye's U, V where the model has one material per eye (LEye / REye: a wink),
            // else the first eye's twice.
            float[] Row(GfMotion m, int f)
            {
                var le = m.Uvs.FirstOrDefault(u => u.Material.EndsWith("Eye") && u.Unit == 0);
                var mo = m.Uvs.FirstOrDefault(u => u.Material == "Mouth" && u.Unit == 0);
                var l = m.Uvs.FirstOrDefault(u => u.Material == "LEye" && u.Unit == 0) ?? le;
                var r = m.Uvs.FirstOrDefault(u => u.Material == "REye" && u.Unit == 0) ?? le;
                return new[] { CtrTrainer.Eval(le?.Channels[3], f, 1), Snap(CtrTrainer.Eval(le?.Channels[4], f, 0)), CtrTrainer.Eval(mo?.Channels[3], f, 1), Snap(CtrTrainer.Eval(mo?.Channels[4], f, 0)),
                    CtrTrainer.Eval(l?.Channels[3], f, 1), Snap(CtrTrainer.Eval(l?.Channels[4], f, 0)), CtrTrainer.Eval(r?.Channels[3], f, 1), Snap(CtrTrainer.Eval(r?.Channels[4], f, 0)) };
            }
            var face = Enumerable.Range(0, frames).Select(f => Row(motions[pick[f].Id], pick[f].T)).ToArray();
            bool eye = motions.Values.Any(m => m.Uvs.Any(u => u.Material.EndsWith("Eye") && u.Unit == 0));
            bool mouth = motions.Values.Any(m => m.Uvs.Any(u => u.Material == "Mouth" && u.Unit == 0));
            return (clip, face, eye, mouth, impact, Shown(motions, pick));
        }

        // The motions' mesh visibility (section 6: Marshadow's flaming head and aura parts, 6659 frame 179-180) per frame of
        // the chain, on Ultra Sun/Moon's mesh names. A motion that doesn't list a mesh leaves it as it was (the last frame
        // that did; before any, the first listed value).
        static List<VisibilityTrackData> Shown(Dictionary<int, GfMotion> motions, (int Id, int T)[] pick)
        {
            var result = new List<VisibilityTrackData>();
            foreach (string mesh in motions.Values.SelectMany(m => m.Visibility.Select(v => v.Mesh)).Distinct())
            {
                var at = new bool?[pick.Length];
                for (int f = 0; f < pick.Length; f++)
                {
                    var row = motions[pick[f].Id].Visibility.FirstOrDefault(v => v.Mesh == mesh).Shown;
                    if (row != null && row.Length > 0) at[f] = row[Math.Min(pick[f].T, row.Length - 1)];
                }
                bool? first = at.FirstOrDefault(x => x.HasValue);
                if (first == null) continue;
                bool cur = first.Value;
                var times = new List<float>(); var values = new List<bool>();
                for (int f = 0; f < at.Length; f++)
                {
                    bool v = at[f] ?? cur;
                    if (f == 0 || v != cur) { times.Add(f); values.Add(v); }
                    cur = v;
                }
                result.Add(values.Count == 1 ? new VisibilityTrackData { Mesh = mesh, Fixed = values[0] }
                    : new VisibilityTrackData { Mesh = mesh, Keys = new Keys<bool> { Times = times.ToArray(), Values = values.ToArray() } });
            }
            return result;
        }

        static float Snap(float v) => MathF.Round(v * 4) / 4;

        // (research, ctr-zface) The face rows of a species' two clips as Chain reads them (eye U, V, mouth U, V per clip frame),
        // with each clip's first script frame and whether its motions key the eye / mouth materials.
        public static List<(string Clip, int Script, int Offset, float[][] Rows, bool Eye, bool Mouth)> FaceRows(Source source, Entry e, Action<string> log = null)
        {
            var list = new List<(string, int, int, float[][], bool, bool)>();
            var (skel, rest) = Skeleton(source, e, log);
            if (skel == null) return list;
            foreach (var (script, name) in new[] { (e.PowerScript, Prefix + e.Move + "_power"), (e.AttackScript, Prefix + e.Move) })
            {
                var part = Chain(source, script, name, skel, rest);
                if (part.Clip == null) continue;
                var seq = Sesd.Read(source.Script(script));
                int offset = seq.Records.Where(r => r.Command == 15 && r.Int(0) == 0 && (r.Variant == 0 || r.Variant == 20)).Select(r => r.Start).DefaultIfEmpty(0).Min();
                list.Add((name, script, offset, part.Face, part.Eye, part.Mouth));
            }
            return list;
        }

        // Adds the species' exclusive Z clips to `sv` (an SV model with its clips loaded, before ScaleCompensation). Null when
        // nothing could be built (the reason logged).
        public static Built Apply(ModelData sv, SvAnimController controller, Source source, Entry e, Action<string> log = null)
        {
            var (skel, rest) = Skeleton(source, e, log);
            if (skel == null) return null;
            var map = Sword.SwshImport.StructuralMap(sv, skel, unit: 1f);
            if (AimAllForTest) map = map.Where(kv => skel.Nodes.FindIndex(n => n.Name == kv.Key) < 2).ToDictionary(kv => kv.Key, kv => kv.Value);
            var b = new Built { Entry = e };
            var power = e.PowerScript > 0 ? Chain(source, e.PowerScript, Prefix + e.Move + "_power", skel, rest) : default;
            var attack = Chain(source, e.AttackScript, e.ClipName, skel, rest, e.Signature ? e.ModelEntry : -1);
            if (attack.Clip == null) { log?.Invoke($"[UsumZ] {e.Species}: script {e.AttackScript} plays no Pokemon motion"); return null; }
            // Keyed USUM bones (not the skins and the root's own name) the structural map misses: by name, aimed.
            var keyed = new HashSet<string>(new[] { power.Clip, attack.Clip }.Where(c => c != null).SelectMany(c => c.Tracks.Select(t => t.Bone)));
            var byName = new Dictionary<string, string>();
            var svNames = new HashSet<string>(sv.Nodes.Where(n => !n.IsLocator).Select(n => n.Name));
            var mappedSv = new HashSet<string>(map.Values);
            foreach (var bone in keyed.Where(k => !map.ContainsKey(k)))
                if ((e.Names != null && e.Names.TryGetValue(bone, out var given) ? given : SnakeName(bone)) is string sn && svNames.Contains(sn) && !mappedSv.Contains(sn)) byName[bone] = sn;
            b.Keyed = keyed.Count;
            b.Mapped = keyed.Count(k => map.ContainsKey(k));
            b.Aimed = byName.Count;
            b.Path = byName.Count == 0 ? "rename" : "rename + aimed";
            foreach (var (part, isPower) in new[] { (power, true), (attack, false) })
            {
                if (part.Clip == null) continue;
                var o = Moved(sv, skel, part.Clip, map, byName);
                // Mesh visibility onto the target model's meshes by name (pm0883_00_HeadBSkin -> ..._head_b_mesh_shape;
                // USUM's EyeOffset has no counterpart and is left to the model).
                if (part.Shown != null && CarryVisibility) o.VisibilityTracks.AddRange(Sword.SwshImport.Visibility(part.Shown, sv, SideMeshNames));
                b.Shown += (b.Shown.Length > 0 ? "; " : "") + o.Name + ": " + (o.VisibilityTracks.Count == 0 ? "no meshes"
                    : string.Join(", ", o.VisibilityTracks.Select(v => v.Mesh + (v.Fixed is bool fx ? (fx ? " on" : " off") : " " + string.Join("/", v.Keys.Times.Zip(v.Keys.Values, (t, x) => (x ? "+" : "-") + t))))));
                string faceNote = "face left to SV's (blinks off)";
                if (FaceExpressions && controller != null && FaceCells.TryGetValue(e.Model, out var cells))
                    faceNote = BakeExpressions(sv, controller, o, part.Face, part.Eye, part.Mouth, cells, out _, out _, e.Model);
                else if (e.Face && controller != null)
                {
                    var (eyes, mouth) = Openness(part.Face);
                    string en = part.Eye ? Sword.SwshImport.BakeFace(sv, controller, o, "eye", eyes) : "no eye track";
                    string mn = part.Mouth ? Sword.SwshImport.BakeFace(sv, controller, o, "mouth", mouth) : "no mouth track";
                    faceNote = $"eyes {en}; mouth {mn}";
                }
                var (worst, who) = Distance(sv, skel, part.Clip, o, map, byName);
                if (worst > b.WorstMm) { b.WorstMm = worst; b.WorstBone = who; }
                sv.Animations.Add(o);
                if (controller != null) controller.ClipFlags[o.Name] = new List<string> { "blink_disable", "lookat_disable" };
                if (isPower) { b.Power = o.Name; b.PowerFrames = o.FrameCount; }
                else { b.Attack = o.Name; b.AttackFrames = o.FrameCount; b.Impact = part.Impact; }
                b.Face = faceNote;
                // How far the body travels from its place (the stage's camera may lose it: Splintered Stormshards' leaps).
                float far = 0; int farAt = 0;
                var rest0 = World(sv, Pose(sv, null, 0));
                for (int f = 0; f < o.FrameCount; f += 2)
                {
                    var w = World(sv, Pose(sv, o, f));
                    for (int i = 0; i < w.Length; i++)
                    {
                        float d = new Vector2(w[i].P.X - rest0[i].P.X, w[i].P.Z - rest0[i].P.Z).Length();
                        if (d > far) { far = d; farAt = f; }
                    }
                }
                if (isPower) b.PowerTravel = far; else { b.AttackTravel = far; b.AttackTravelFrame = farAt; }
                if (TraceBone != null)
                {
                    int ti = sv.Nodes.FindIndex(n => n.Name == TraceBone);
                    if (ti >= 0)
                        for (int f = 0; f < o.FrameCount; f += 15)
                        {
                            var w = World(sv, Pose(sv, o, f));
                            log?.Invoke(FormattableString.Invariant($"[UsumZ] trace {o.Name} {TraceBone} frame {f}: {w[ti].P.X:0.00} {w[ti].P.Y:0.00} {w[ti].P.Z:0.00} (rest {rest0[ti].P.X:0.00} {rest0[ti].P.Y:0.00} {rest0[ti].P.Z:0.00})"));
                        }
                }
                log?.Invoke($"[UsumZ] {e.Species} {e.MoveName}: {o.Name} {o.FrameCount} frames, {o.Tracks.Count} tracks, travels up to {far:0.0} m (frame {farAt}); {faceNote}");
            }
            log?.Invoke($"[UsumZ] {e.Species} visibility: {b.Shown}");
            log?.Invoke($"[UsumZ] {e.Species}: {b.Path}, {b.Mapped} of {b.Keyed} keyed joints by structure, {b.Aimed} aimed by name; largest joint distance from USUM's {b.WorstMm:0.#} mm ({b.WorstBone})");
            return b;
        }

        // The 3DS cells as openness (1 open .. 0 shut). The eye atlas (Pikachu's and Lycanroc's alike), cells by column (U
        // offset) and row (V offset from the bottom): usual eyes (U 1): 0 open, 0.25 half shut, 0.5 / 0.75 shut; the other
        // column (U 0.5): 0 open and narrowed, 0.25 shut (smiling), 0.5 open looking aside. The mouth (U 1): 0 shut, 0.25 /
        // 0.5 open, 0.75 shut.
        static (float[] Eye, float[] Mouth) Openness(float[][] rows)
        {
            var eye = rows.Select(r =>
            {
                bool other = MathF.Abs(r[0] - 0.5f) < 0.25f;
                float ev = r[1];
                return !other ? (ev < 0.1f ? 1f : ev < 0.35f ? 0.5f : 0f) : (ev < 0.1f ? 1f : ev < 0.35f ? 0f : ev < 0.6f ? 1f : 0f);
            }).ToArray();
            var mouth = rows.Select(r => r[3] > 0.1f && r[3] < 0.6f ? 1f : 0f).ToArray();
            return (eye, mouth);
        }

        // The clip on SV's bones: structural pairs renamed; name-only pairs aimed (world orientation change carried over).
        static AnimationData Moved(ModelData sv, ModelData skel, AnimationData clip, Dictionary<string, string> map, Dictionary<string, string> byName)
        {
            var o = new AnimationData { Name = clip.Name, FramesPerSecond = clip.FramesPerSecond, FrameCount = clip.FrameCount, Loop = clip.Loop };
            foreach (var t in clip.Tracks)
                if (map.TryGetValue(t.Bone, out var svBone))
                    o.Tracks.Add(new BoneTrackData { Bone = svBone, Translation = t.Translation, Rotation = t.Rotation, Scale = t.Scale });
            if (byName.Count == 0) return o;
            // Aimed: per frame, SV's world pose under the renamed tracks; each aimed SV node turned so its world rotation is
            // USUM's world rotation x (USUM rest world)^-1 x SV rest world, then made local to its posed parent.
            int n = clip.FrameCount;
            var svIx = Index(sv);
            var usIx = Index(skel);
            var restU = World(skel, Pose(skel, null, 0));
            var restV = World(sv, Pose(sv, null, 0));
            var aimed = byName.Where(kv => usIx.ContainsKey(kv.Key) && svIx.ContainsKey(kv.Value))
                .OrderBy(kv => svIx[kv.Value]).ToList(); // parents first
            var keys = aimed.ToDictionary(kv => kv.Value, kv => new Quaternion[n]);
            // A joint that moves (the waist's leaps): its move from rest, turned from USUM's parent rest frame into SV's and
            // grown by SV's rest offset over USUM's (the body's proportions).
            var moves = aimed.Where(kv => clip.Tracks.Any(t => t.Bone == kv.Key && t.Translation != null && t.Translation.Values.Any(v => Vector3.Distance(v, t.Translation.Values[0]) > 1e-4f
                    || Vector3.Distance(v, skel.Nodes[usIx[kv.Key]].Translation) > 1e-4f)))
                .ToDictionary(kv => kv.Value, kv => new Vector3[n]);
            var times = Enumerable.Range(0, n).Select(i => (float)i).ToArray();
            for (int f = 0; f < n; f++)
            {
                var pu = Pose(skel, clip, f);
                var wu = World(skel, pu);
                var pv = Pose(sv, o, f);
                foreach (var kv in aimed)
                {
                    int i = usIx[kv.Key], k = svIx[kv.Value];
                    var target = Quaternion.Normalize(wu[i].R * Quaternion.Inverse(restU[i].R) * restV[k].R);
                    int parent = sv.Nodes[k].Parent, uParent = skel.Nodes[i].Parent;
                    if (moves.TryGetValue(kv.Value, out var ts))
                    {
                        var restTu = skel.Nodes[i].Translation; var restTv = sv.Nodes[k].Translation;
                        float grow = restTu.Length() > 1e-4f && restTv.Length() > 1e-4f ? restTv.Length() / restTu.Length() : 1;
                        var inWorld = Vector3.Transform(pu[i].T - restTu, uParent >= 0 ? restU[uParent].R : Quaternion.Identity);
                        var inSv = Vector3.Transform(inWorld, Quaternion.Inverse(parent >= 0 ? restV[parent].R : Quaternion.Identity));
                        ts[f] = restTv + inSv * grow;
                        pv[k] = (ts[f], pv[k].R, pv[k].S);
                    }
                    var wv = World(sv, pv);
                    var parentR = parent >= 0 ? wv[parent].R : Quaternion.Identity;
                    var local = Quaternion.Normalize(Quaternion.Inverse(parentR) * target);
                    if (f > 0 && Quaternion.Dot(local, keys[kv.Value][f - 1]) < 0) local = Quaternion.Negate(local);
                    keys[kv.Value][f] = local;
                    pv[k] = (pv[k].T, local, pv[k].S);
                }
            }
            foreach (var kv in keys)
                o.Tracks.Add(new BoneTrackData
                {
                    Bone = kv.Key,
                    Rotation = new Keys<Quaternion> { Times = times, Values = kv.Value },
                    Translation = moves.TryGetValue(kv.Key, out var t) ? new Keys<Vector3> { Times = (float[])times.Clone(), Values = t } : null,
                });
            return o;
        }

        // The largest distance of a mapped joint from where Ultra Sun/Moon's model puts it, over the clip (mm).
        static (float Mm, string Bone) Distance(ModelData sv, ModelData skel, AnimationData clip, AnimationData moved, Dictionary<string, string> map, Dictionary<string, string> byName)
        {
            var svIx = Index(sv);
            float worst = 0; string who = null;
            for (int f = 0; f < clip.FrameCount; f += 2)
            {
                var uw = World(skel, Pose(skel, clip, f));
                var vw = World(sv, Pose(sv, moved, f));
                for (int i = 0; i < skel.Nodes.Count; i++)
                {
                    string name = skel.Nodes[i].Name;
                    if (!(map.TryGetValue(name, out var sn) || byName.TryGetValue(name, out sn)) || !svIx.TryGetValue(sn, out int k)) continue;
                    float d = Vector3.Distance(uw[i].P, vw[k].P) * 1000;
                    if (d > worst) { worst = d; who = sn; }
                }
            }
            return (worst, who);
        }

        static Dictionary<string, int> Index(ModelData m)
        {
            var d = new Dictionary<string, int>();
            for (int i = 0; i < m.Nodes.Count; i++) if (!d.ContainsKey(m.Nodes[i].Name)) d[m.Nodes[i].Name] = i;
            return d;
        }

        static (Vector3 T, Quaternion R, Vector3 S)[] Pose(ModelData skel, AnimationData clip, int f)
        {
            var byBone = new Dictionary<string, BoneTrackData>();
            if (clip != null) foreach (var t in clip.Tracks) if (!byBone.ContainsKey(t.Bone)) byBone[t.Bone] = t;
            var pose = new (Vector3, Quaternion, Vector3)[skel.Nodes.Count];
            for (int i = 0; i < skel.Nodes.Count; i++)
            {
                var n = skel.Nodes[i];
                if (byBone.TryGetValue(n.Name, out var t))
                    pose[i] = (At(t.Translation, f, n.Translation), Quaternion.Normalize(At(t.Rotation, f, n.Rotation)), At(t.Scale, f, n.Scale));
                else pose[i] = (n.Translation, n.Rotation, n.Scale);
            }
            return pose;
        }

        // (the tracks built here key every frame)
        static T At<T>(Keys<T> k, int f, T fallback) => k == null || k.Values.Length == 0 ? fallback : k.Values[Math.Min(Math.Max(0, f), k.Values.Length - 1)];

        static (Quaternion R, Vector3 P)[] World(ModelData skel, (Vector3 T, Quaternion R, Vector3 S)[] pose)
        {
            var w = new (Quaternion, Vector3)[skel.Nodes.Count];
            for (int i = 0; i < skel.Nodes.Count; i++)
            {
                int p = skel.Nodes[i].Parent;
                if (p < 0 || p >= i) { w[i] = (pose[i].R, pose[i].T); continue; }
                w[i] = (Quaternion.Normalize(w[p].Item1 * pose[i].R), w[p].Item2 + Vector3.Transform(pose[i].T, w[p].Item1));
            }
            return w;
        }

        // A 3DS bone name in Scarlet/Violet's spelling: L/R -> left_/right_, numbers -> _01, the limbs by role (Arm ->
        // arm_01, ForeArm -> arm_02, Thigh -> leg_01, Leg -> leg_02), CamelCase -> snake case. Null for skins and the root.
        public static string SnakeName(string n)
        {
            if (n.EndsWith("Skin", StringComparison.Ordinal) || n.StartsWith("pm", StringComparison.Ordinal)) return null;
            string side = "";
            if (n.Length > 1 && (n[0] == 'L' || n[0] == 'R') && char.IsUpper(n[1])) { side = n[0] == 'L' ? "left_" : "right_"; n = n.Substring(1); }
            var roles = new Dictionary<string, string> { ["Arm"] = "arm_01", ["ForeArm"] = "arm_02", ["Thigh"] = "leg_01", ["Leg"] = "leg_02", ["Origin"] = "origin" };
            if (roles.TryGetValue(n, out var r)) return side + r;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < n.Length; i++)
            {
                char c = n[i];
                if (char.IsDigit(c))
                {
                    int j = i; while (j < n.Length && char.IsDigit(n[j])) j++;
                    sb.Append('_').Append(int.Parse(n.Substring(i, j - i)).ToString("00"));
                    i = j - 1; continue;
                }
                if (char.IsUpper(c) && i > 0) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            return side + sb;
        }
    }
}
