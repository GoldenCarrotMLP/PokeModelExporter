using System;
using System.Collections.Generic;
using System.Numerics;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Scarlet
{
    // A model's material table (.trmmt, the catalog entry's MaterialTablePath; schema pkZukan/PokeDocs
    // SV/Flatbuffers/model/trmmt.fbs, read here by structure). Forms that share one model and one material file (Arceus's
    // 18 types, Squawkabilly's plumages, Minior's cores) get their colours from it: a SWITCH is a small material animation
    // whose frame picks the form.
    //   root      { _, _, sets: [Set] }
    //   Set       { name ("normal", "rare" = shiny), trmtr files: [string] (rare: ["<model>_rare.trmtr"], normal: none),
    //               meshes: [{ mesh shape name, u8 }], switches: [Switch] }
    //   Switch    { name ("color"), targets: [{ mesh shape, material, parameter }], u32 (Arceus 17: the last frame),
    //               { bytes: [ubyte] = a nested .tracm (TrinityCurveReader: tracks per mesh -> materials -> parameters ->
    //               R/G/B/A keys) }, u32, u32 }
    // The form's colours = each track sampled at time = the form's place among the forms sharing the model and table (Frame:
    // Arceus 0-17 in the game's type order; Squawkabilly 0-3; Minior's cores, forms 7-13, at 0-6). Channels without keys
    // keep the material's value.
    // Anything unexpected leaves the materials as the .trmtr made them (a note says why), never an exception.
    public static class SvMaterialSwitch
    {
        public sealed class Switch
        {
            public string Name;
            public List<(string Mesh, string Material, string Parameter)> Targets = new List<(string, string, string)>();
            public uint Field3, Field5, Field6; // Arceus: 17, 12, 4 (field 3 = the last frame; the others unknown)
            public List<MaterialTrackData> Tracks = new List<MaterialTrackData>();
        }

        public sealed class Set
        {
            public string Name;
            public List<string> MaterialFiles = new List<string>();
            public List<string> Meshes = new List<string>();
            public List<Switch> Switches = new List<Switch>();
        }

        // The table's sets; empty when there are none (or the file can't be read: then error says why).
        public static List<Set> Read(byte[] data, out string error)
        {
            var sets = new List<Set>();
            error = null;
            if (data == null || data.Length < 8) return sets;
            try
            {
                var root = FbTable.Root(data);
                var setVector = root.Vector(2);
                for (int s = 0; s < setVector.Length; s++)
                {
                    var st = setVector.Table(s);
                    var set = new Set { Name = st.String(0) };
                    var files = st.Vector(1);
                    for (int i = 0; i < files.Length; i++) set.MaterialFiles.Add(files.String(i));
                    var meshes = st.Vector(2);
                    for (int i = 0; i < meshes.Length; i++) set.Meshes.Add(meshes.Table(i).String(0));
                    var switches = st.Vector(3);
                    for (int w = 0; w < switches.Length; w++)
                    {
                        var sw = switches.Table(w);
                        var swd = new Switch { Name = sw.String(0), Field3 = sw.U32(3), Field5 = sw.U32(5), Field6 = sw.U32(6) };
                        var targets = sw.Vector(1);
                        for (int i = 0; i < targets.Length; i++)
                        {
                            var t = targets.Table(i);
                            swd.Targets.Add((t.String(0), t.String(1), t.String(2)));
                        }
                        var holder = sw.Table(4);
                        var bytes = holder.IsNull ? default : holder.Vector(0);
                        if (!bytes.IsNull && bytes.Length >= 8)
                        {
                            var seg = bytes.Bytes();
                            var nested = new byte[seg.Count];
                            Array.Copy(seg.Array, seg.Offset, nested, 0, seg.Count);
                            var anim = new AnimationData();
                            TrinityCurveReader.Read(nested, anim);
                            swd.Tracks = anim.MaterialTracks;
                        }
                        set.Switches.Add(swd);
                    }
                    sets.Add(set);
                }
            }
            catch (Exception e)
            {
                error = "unreadable material table (" + e.GetType().Name + ")";
                sets.Clear();
            }
            return sets;
        }

        // The set a conversion uses: the first named "rare..." for a shiny (when the table has one), else the first named
        // "normal..." (else the first). Alcremie's tables have a set per sweet (normal_strawberry ... rare_ribbon).
        public static Set Pick(List<Set> sets, bool shiny)
        {
            Set normal = null, rare = null;
            foreach (var s in sets)
            {
                string n = s.Name ?? "";
                if (rare == null && n.StartsWith("rare", StringComparison.Ordinal)) rare = s;
                else if (normal == null && n.StartsWith("normal", StringComparison.Ordinal)) normal = s;
            }
            return shiny && rare != null ? rare : normal ?? (sets.Count > 0 ? sets[0] : null);
        }

        // The switch frame of a catalog entry: its form's place among the forms that share its model AND its material table
        // (Arceus 0-17 = forms 0-17; Minior's cores, forms 7-13 on pm0824_12_00, = frames 0-6: red ... violet; Squawkabilly
        // 0-3). Null when no other form shares them: a table of its own keeps the .trmtr's colours (Alcremie's per-sweet
        // sets). Except Ogerpon's: a table per mask, each with the four masks' paints of its cloak at frames 0-3 (Teal green,
        // Wellspring blue, Hearthflame red, Cornerstone grey), the .trmtr of all four being Teal's: its form's own frame [Violet's
        // GPU capture 2026-12-21: a Wellspring Ogerpon drawn with frame 1's paints, before and after Terastallizing].
        public static int? Frame(SvCatalog catalog, SvCatalog.Entry entry)
        {
            if (catalog == null || entry == null || string.IsNullOrEmpty(entry.MaterialTablePath)) return null;
            var forms = new SortedSet<int>();
            foreach (var e in catalog.Entries)
                if (e.ModelPath == entry.ModelPath && e.MaterialTablePath == entry.MaterialTablePath) forms.Add(e.Form);
            if (forms.Count < 2) return entry.ModelPath.StartsWith("pm1120/", StringComparison.Ordinal) ? entry.Form : (int?)null;
            int i = 0;
            foreach (int f in forms) { if (f == entry.Form) return i; i++; }
            return null;
        }

        // What a conversion of this entry applies ("color@16"), or null when nothing (no table, no shared forms, no switch
        // with targets and tracks in the set it picks). Cheap: reads the .trmmt only. read: an archive path -> bytes or null.
        public static string Describe(SvCatalog catalog, SvCatalog.Entry entry, Func<string, byte[]> read, bool shiny)
        {
            if (!(Frame(catalog, entry) is int frame)) return null;
            byte[] table;
            try { table = read(entry.DataRoot + entry.MaterialTablePath); } catch (Exception) { return null; }
            var set = Pick(Read(table, out string error), shiny);
            if (error != null || set == null) return null;
            var names = new List<string>();
            foreach (var sw in set.Switches) if (Usable(sw)) names.Add(sw.Name + "@" + frame);
            return names.Count == 0 ? null : string.Join(",", names);
        }

        // A switch with something to apply (Legends Z-A's "eye_red" switches have another layout: no targets, no tracks).
        static bool Usable(Switch sw) => sw.Targets.Count > 0 && sw.Tracks.Count > 0;

        // A channel's value at a frame: the keys' own interpolation (held, or linear to the next key); before the first key
        // its value, after the last the last. Null when the channel has no keys.
        public static float? Sample(Keys<float> keys, float frame)
        {
            if (keys == null || keys.Times == null || keys.Times.Length == 0) return null;
            int n = keys.Times.Length;
            if (frame <= keys.Times[0]) return keys.Values[0];
            for (int i = 0; i < n - 1; i++)
            {
                float t0 = keys.Times[i], t1 = keys.Times[i + 1];
                if (frame < t0 || frame >= t1) continue;
                if (frame == t0 || keys.Linear == null || !keys.Linear[i] || t1 <= t0) return keys.Values[i];
                float u = (frame - t0) / (t1 - t0);
                return keys.Values[i] + (keys.Values[i + 1] - keys.Values[i]) * u;
            }
            return keys.Values[n - 1];
        }

        // Applies the table's switches at a frame (see Frame) to the model's materials (read from the .trmtr already, shiny
        // included). Returns notes (what changed, or why nothing did). A material shared by meshes that the switch gives
        // different values is split per mesh (submeshes point at "<material>@<mesh>"), which no table here needs so far.
        public static List<string> Apply(ModelData model, byte[] table, bool shiny, int frame)
        {
            var notes = new List<string>();
            if (table == null) return notes;
            var sets = Read(table, out string error);
            if (error != null) { notes.Add(error + ": default materials"); return notes; }
            var set = Pick(sets, shiny);
            if (set == null || set.Switches.Count == 0) return notes;
            try
            {
                // (material, parameter) -> per mesh the sampled colour
                var values = new Dictionary<(string Material, string Parameter), Dictionary<string, Vector4>>();
                int changed = 0;
                foreach (var sw in set.Switches)
                {
                    if (!Usable(sw)) continue;
                    foreach (var track in sw.Tracks)
                    {
                        var mat = model.Materials.Find(m => m.Name == track.Material);
                        if (mat == null) continue;
                        // Only colour parameters (all the tables have); a float parameter keyed here takes the R channel.
                        bool isColor = mat.Colors.TryGetValue(track.Parameter, out var current) || !mat.Floats.ContainsKey(track.Parameter);
                        if (!isColor)
                        {
                            if (Sample(track.R, frame) is float f && f != mat.Floats[track.Parameter]) { mat.Floats[track.Parameter] = f; changed++; }
                            continue;
                        }
                        var v = new Vector4(
                            Sample(track.R, frame) ?? current.X, Sample(track.G, frame) ?? current.Y,
                            Sample(track.B, frame) ?? current.Z, Sample(track.A, frame) ?? current.W);
                        var key = (track.Material, track.Parameter);
                        if (!values.TryGetValue(key, out var perMesh)) values[key] = perMesh = new Dictionary<string, Vector4>();
                        perMesh[track.Mesh ?? ""] = v;
                    }
                }
                foreach (var kv in values)
                {
                    var mat = model.Materials.Find(m => m.Name == kv.Key.Material);
                    var distinct = new HashSet<Vector4>(kv.Value.Values);
                    if (distinct.Count == 1)
                    {
                        var v = kv.Value.Values.GetEnumerator(); v.MoveNext();
                        // (an unchanged value stays as read: -0 and 0 compare equal, and the GLB keeps its bytes)
                        if (mat.Colors.TryGetValue(kv.Key.Parameter, out var old) && old == v.Current) continue;
                        mat.Colors[kv.Key.Parameter] = v.Current;
                        changed++;
                        continue;
                    }
                    foreach (var pm in kv.Value)
                    {
                        var own = SplitFor(model, mat, pm.Key);
                        if (own == null) continue;
                        own.Colors[kv.Key.Parameter] = pm.Value;
                        changed++;
                    }
                    notes.Add($"material {mat.Name}: {kv.Key.Parameter} differs between its meshes, split per mesh");
                }
                notes.Add($"material switch '{set.Name}' frame {frame}: {changed} parameter(s) changed");
            }
            catch (Exception e)
            {
                notes.Add("material switch not applied (" + e.GetType().Name + ")");
            }
            return notes;
        }

        // The clips' own keys of the parameters the table's switches set, taken out: the form's paint stands over them. Ogerpon's clips
        // (four masks, one set of clips) key its cloak at Teal's green all along, which painted the other masks' cloaks green again.
        public static int DropClipTracks(ModelData model, byte[] table, bool shiny)
        {
            var set = Pick(Read(table, out string error), shiny);
            if (error != null || set == null) return 0;
            var switched = new HashSet<(string, string)>();
            foreach (var sw in set.Switches) if (Usable(sw)) foreach (var t in sw.Tracks) switched.Add((t.Material, t.Parameter));
            int dropped = 0;
            foreach (var clip in model.Animations) dropped += clip.MaterialTracks.RemoveAll(t => switched.Contains((t.Material, t.Parameter)));
            return dropped;
        }

        // The mesh's own copy of a shared material (made on first use and pointed at by that mesh's submeshes).
        static MaterialData SplitFor(ModelData model, MaterialData mat, string mesh)
        {
            var m = model.Meshes.Find(x => x.Name == mesh);
            if (m == null) return null;
            string name = mat.Name + "@" + mesh;
            var own = model.Materials.Find(x => x.Name == name);
            if (own == null)
            {
                own = new MaterialData
                {
                    Name = name, Shader = mat.Shader, AlphaType = mat.AlphaType,
                    Textures = new Dictionary<string, string>(mat.Textures), Floats = new Dictionary<string, float>(mat.Floats),
                    Colors = new Dictionary<string, Vector4>(mat.Colors), ShaderOptions = new Dictionary<string, string>(mat.ShaderOptions),
                    Wraps = new Dictionary<string, (uint U, uint V)>(mat.Wraps), Ints = new Dictionary<string, int>(mat.Ints),
                };
                model.Materials.Add(own);
            }
            foreach (var sub in m.SubMeshes) if (sub.Material == mat.Name) sub.Material = name;
            return own;
        }
    }
}
