using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;
using PokeModelExporter.Sword;

namespace PokeModelExporter.Scarlet
{
    // (stages4, 2026-12-13) Scarlet/Violet's battle rooms as PokeSim battle stages (its Docs/battle-stages-plan.md "Phase 4"): the
    // game's battle background scenes, world/scene/parts/field/room/battlebg_<name>_/battlebg_<name>_0.trscn (SvRoom reads them: each
    // places the room's own scene and the battle's extra parts), merged into one static GLB the engine draws like Sword/Shield's fields:
    //   - every part's model read as a field prop (SvExporter.ReadProp: what the game draws, rigid meshes on their joints), its meshes
    //     moved by the part's place and by -centre, so the battle's centre is the GLB's origin (game metres, the game's axes; the
    //     engine turns it by the stage's Turn);
    //   - the room's light (SvRoomLight: its lightmaps, the light sets the room stacks, their probes, every material's values and glow
    //     maps) as blobs in the root's extras: "svlight.json" (kind "svlight-json") and each file (kind "svlight-file"), plus
    //     "svstage.json" (kind "svstage-json": the sets to stack, the centre and the fits below), so the stage travels as one file.
    // What no file says, ours [fit / measured]: where the battle stands (Centre, Turn: the court's middle where the room has a court,
    // a_pl11's from Violet's footage) and the a_pl11 fill (SvRoomStage's z48 fit; the other rooms draw their probes as the code reads).
    // Areas: "sv_<scene>" (Sword/Shield's all start "a_", Let's Go's "btl_"): they ride the fields' path, so serving, cooking and the
    // cache packs are the fields'. Ids "sv:<scene>".
    public static class SvStage
    {
        public const int Version = 7;     // bump when the GLB changes (the stage's cache stamp; 7 (stages5h): the schoolyard on its -x court; 6 (stages5f): the materials' int parameters (CastShadow) in their extras; 5 (stages5e): svstage.json's "category" and the schoolyard's turn; 4 (stages5d): svstage.json's "sky", the water cavern without the lava cavern; 3 (stages5c): the sushi hall without its platter; 2 (stages5): svstage.json's "mainLight", Z-A's arenas)
        public const int ListVersion = 4; // bump when the list's content changes (4 (stages5h): the schoolyard's -x court; 3 (stages5c): the sushi hall re-measured; 2 (stages5): Z-A's arenas, the schoolyard's court)
        public const string Prefix = "sv_", ZaPrefix = "za_";
        public const string MasterSet = "env/master/master/master.trlgt";

        public sealed class Room
        {
            public string Scene;      // the battle background scene ("battlebg_a_pl11")
            public string Light;      // the field light set the room stacks on master (env/fel/<Light>/<Light>.trlgt)
            public Vector3 Centre;    // the battle's centre (game metres) [measured]
            public float Turn;        // degrees about +y from the room's +z to the battle's +z (the player's side) [fit]
            public string NameKey;    // its place's name in message/dat/English/common/place_name (PLACENAME_...)
            public string Why;        // where the centre and turn come from
            public string[] Skip;     // parts left out (the room's other states: Medali's restaurant tables where its battle court goes)
            // (stages5d, owner 2026-12-14: "A sky is a sky, we can either improve ours or keep it like that") an open room: the engine draws
            // PokeSim's own sky round it (svstage.json "sky"), tinted by the light sets' Sky group; the game's sky program isn't ported
            public bool Sky;
            public string Game = "sv"; // (stages5) "za": Legends Z-A's arena (its scene under world/ik_scene/field/area/boss/, its light under light/)
            public string ScenePath => Game == "za" ? $"world/ik_scene/field/area/boss/{Scene}_/{Scene}_0.trscn" : SvRoom.ScenePath(Scene);
            public string Area => (Game == "za" ? ZaPrefix : Prefix) + Scene;
        }

        // The battle rooms the list offers. The other four battlebg scenes (festival_c01, normal_c01, lastrival_c01: Mesagoza's plaza;
        // rival_backcourt: Cabo Poco) place open-world streaming scenes whose ground is the world's terrain, not read: left out.
        public static readonly Room[] Rooms =
        {
            // the Pokemon League's Elite Four room: Violet's footage (z46: the two Pokemon at z -41.695 / -48.795), the player's side +z;
            // fel_interior as Violet loads it there (z48's file log; no fel set is named after the room)
            new Room { Scene = "battlebg_a_pl11", Light = "fel_interior", Centre = new Vector3(0, 0, -45.245f), Turn = 0, NameKey = "PLACENAME_a_w03_01", Why = "Violet's footage (z46)" },
            // Medali Gym's battle court: its court lines' centre circle (a_t06_g10_line01: x 9.90..12.27, z -19.48..-17.11), the court
            // along z (end lines at z -30.7 / -5.9)
            new Room { Scene = "battlebg_a_t06_g10", Light = "fel_t06_g10_battle", Centre = new Vector3(11.085f, 0.04f, -18.295f), Turn = 0, NameKey = "PLACENAME_subarea_t06_01", Why = "court lines' centre circle",
                Skip = new[] { "a_t06_g10_normal", "a_t06_g10_eventwall" } }, // (the restaurant's tables, the black event wall: the scene holds both states)
            // the Academy's schoolyard (the Academy Ace Tournament): one of the two battle courts inside the running track
            new Room { Scene = "battlebg_sch_ground01", Light = "fel_a_sch_ground01", Centre = new Vector3(-15.75f, 0, 7.5f), Turn = 180, NameKey = "PLACENAME_subarea_c01school_02_A", Why = "the -x court's middle (objects_un_court01_01: x -23.08..-8.42, z -4.19..19.19, along z), turned 180 [stages5h, the owner's screenshot: the ring's grey half towards the player, the tower top left, the arched facade behind the foe]", Sky = true },
            // Blueberry Academy's entrance court: its centre circle (a_sch_2_entrance01_court01_floor02: x -1.11..1.11, z 41.11..43.34),
            // the court along x (23.4 x 14.7 m)
            new Room { Scene = "battlebg_sch_2_entrance01", Light = "fel_a_sch_2_entrance01", Centre = new Vector3(0, 0.02f, 42.225f), Turn = 90, NameKey = "PLACENAME_a_sch_2_entrance01_01", Why = "court's centre circle", Sky = true },
        };

        // (stages5, 2026-12-14) Legends Z-A's Mega Dimension arenas (owner 2026-12-14: "DLC arenas now"): the Mega boss arena scenes
        // whose ground has a sky of its own (world/ik_scene/field/area/boss/ba_battle_area_<dex>_01: t4_sp01-06), one per distinct arena
        // (the other sp01 scenes, 0359_z / 0485 / 0678 / 0807, place the same three models as 0398). Their light: Z-A's
        // light/master/master + the arena's own light/env/env_t4_spNN (the arena's area, t4_spNN, as its scene's sub-scenes name it).
        // Centre: the arena model's origin (the scenes have no battle point), its floor measured; turn 0 [choice: no file says].
        public static readonly Room[] ZaRooms =
        {
            new Room { Game = "za", Scene = "ba_battle_area_0398_01", Light = "env_t4_sp01", Centre = Vector3.Zero, Why = "the arena's origin (t4_sp01)", Sky = true },
            new Room { Game = "za", Scene = "ba_battle_area_0384_01", Light = "env_t4_sp02", Centre = Vector3.Zero, Why = "the arena's origin (t4_sp02)", Sky = true },
            new Room { Game = "za", Scene = "ba_battle_area_0491_01", Light = "env_t4_sp03", Centre = Vector3.Zero, Why = "the arena's origin (t4_sp03)", Sky = true },
            new Room { Game = "za", Scene = "ba_battle_area_0383_01", Light = "env_t4_sp04", Centre = Vector3.Zero, Why = "the arena's origin (t4_sp04, magma)" },
            new Room { Game = "za", Scene = "ba_battle_area_0382_01", Light = "env_t4_sp05", Centre = new Vector3(0, 160, 0), Why = "the arena's origin (t4_sp05, water: the scene places it 160 m up)" },
            // (stages5c, coordinator 2026-12-14: without its giant sushi platter, which a sushi_replace01 sub-scene swaps in for an event; at
            // the hall's middle it hid the foe)
            new Room { Game = "za", Scene = "ba_battle_area_0952_01", Light = "env_t4_sp06", Centre = Vector3.Zero, Why = "the arena's origin (t4_sp06)", Skip = new[] { "t4_sp06_sushi" } },
        };

        public static string IdOf(SwshStages.Stage s) =>
            s.Area != null && s.Area.StartsWith(ZaPrefix, StringComparison.Ordinal) ? "za:" + s.Area.Substring(ZaPrefix.Length)
            : "sv:" + (IsStage(s.Area) ? s.Area.Substring(Prefix.Length) : s.Area);
        public static bool IsStage(string area) => area != null && (area.StartsWith(Prefix, StringComparison.Ordinal) || area.StartsWith(ZaPrefix, StringComparison.Ordinal));
        public static bool IsZa(string area) => area != null && area.StartsWith(ZaPrefix, StringComparison.Ordinal);
        public static string AreaOf(string scene) => Prefix + scene;
        public static Room Find(string area) => IsStage(area) ? (IsZa(area) ? ZaRooms : Rooms).FirstOrDefault(r => r.Area == area) : null;
        public static string[] LightSets(Room room) => room.Game == "za"
            ? new[] { "light/master/master/master.trlgt", $"light/env/{room.Light}/{room.Light}.trlgt" }
            : new[] { MasterSet, $"env/fel/{room.Light}/{room.Light}.trlgt" };

        // The room's scene read without the story's event sub-scenes (SvRoom: the battle's parts only).
        static SvRoom.Scene Scene(Func<string, byte[]> read, Room room)
        {
            var scene = SvRoom.ReadPath(read, room.ScenePath, events: false);
            if (room.Skip != null) scene.Parts.RemoveAll(p => Array.IndexOf(room.Skip, Path.GetFileNameWithoutExtension(p.Model)) >= 0);
            return scene;
        }

        // One battle room as a static GLB (null when its scene or models aren't there). read: Scarlet/Violet's archive by path.
        public static byte[] Export(Func<string, byte[]> read, string area, Action<string> log = null)
        {
            var room = Find(area);
            if (room == null || read(room.ScenePath) == null) return null;
            var scene = Scene(read, room);
            if (scene.Parts.Count == 0) return null;
            var combined = new ModelData { Name = area };
            var textures = new Dictionary<string, byte[]>();
            var mappings = new Dictionary<string, MaterialMapping>();
            var none = new Dictionary<string, SwshModelReader.Material>();
            var shift = Matrix4x4.CreateTranslation(-room.Centre);
            var props = new Dictionary<string, (ModelData Model, SvMaterialBaker.Result Baked, Func<MaterialData, MaterialMapping> Map)?>();
            foreach (var part in scene.Parts)
            {
                if (!props.TryGetValue(part.Model, out var prop))
                {
                    try { props[part.Model] = prop = SvExporter.ReadProp(read, part.Model, jointRelative: true); }
                    catch (Exception e) { props[part.Model] = prop = null; log?.Invoke($"{area}: {part.Model}: {e.Message}"); }
                    if (prop == null) { log?.Invoke($"{area}: {part.Model}: not read"); continue; }
                    // (the Effect shader's cards, the schoolyard's sun flare: a move effect's material, drawn solid black by the props' path)
                    var effects = new HashSet<string>(prop.Value.Model.Materials.Where(m => Array.IndexOf(LeftOut, m.Shader) >= 0).Select(m => m.Name), StringComparer.Ordinal);
                    if (effects.Count > 0)
                    {
                        foreach (var mesh in prop.Value.Model.Meshes) mesh.SubMeshes.RemoveAll(sub => effects.Contains(sub.Material));
                        prop.Value.Model.Meshes.RemoveAll(mesh => mesh.SubMeshes.Count == 0);
                    }
                    // textures (a name met before with other bytes is kept apart) and materials (the first of a name wins: the rooms'
                    // shared materials are alike)
                    var renamed = new Dictionary<string, string>();
                    foreach (var kv in prop.Value.Baked.Textures)
                    {
                        string key = kv.Key;
                        if (textures.TryGetValue(key, out var had) && !had.AsSpan().SequenceEqual(kv.Value))
                            renamed[kv.Key] = key = Path.GetFileNameWithoutExtension(part.Model) + "_" + kv.Key;
                        textures[key] = kv.Value;
                    }
                    foreach (var m in prop.Value.Model.Materials)
                    {
                        if (mappings.ContainsKey(m.Name)) continue;
                        var map = prop.Value.Map(m);
                        if (renamed.Count > 0) Rename(map, renamed);
                        // (the room look's slots, as glTF texture indices in the material's extras: the cooked stage has no glTF
                        // material to read them from)
                        void Slot(string slot, string png) { if (png != null && textures.ContainsKey(png)) map.Maps[slot] = png; }
                        Slot("SvBase", map.BaseColorTexture); Slot("SvNormal", map.NormalTexture); Slot("SvMR", map.MetallicRoughnessTexture); Slot("SvAO", map.OcclusionTexture);
                        mappings[m.Name] = map;
                        combined.Materials.Add(m);
                    }
                }
                if (prop == null) continue;
                var at = part.World * shift;
                foreach (var mesh in prop.Value.Model.Meshes)
                {
                    if (mesh.Positions == null || mesh.SubMeshes.Count == 0) continue;
                    combined.Meshes.Add(SwshField.Split(mesh, at, none));
                }
            }
            if (combined.Meshes.Count == 0) return null;

            // the room's light, as SvRoomLight converts it for the previews' rooms
            var blobs = new Dictionary<string, byte[]>();
            var meta = new Dictionary<string, string>();
            var models = scene.Parts.Select(p => p.Model).Distinct().ToList();
            var light = SvRoomLight.Export(read, models, LightSets(room), m => log?.Invoke($"{area}: {m}"));
            blobs["svlight.json"] = Encoding.UTF8.GetBytes(light.Json);
            meta["svlight.json"] = "\"kind\":\"svlight-json\"";
            // (the probes the stack draws: the last set's with both; the others' (master's water probes...) left out; every float file as
            // half floats, "f16 ": a room's lightmaps and probes are half its GLB as floats)
            var probes = UsedProbes(read, LightSets(room));
            int lightmaps = 0;
            foreach (var kv in light.Files)
            {
                bool probe = kv.Key.StartsWith("env_", StringComparison.Ordinal) || kv.Key.StartsWith("light_", StringComparison.Ordinal);
                if (probe && !probes.Contains(kv.Key)) continue;
                // (a lightmap that holds nothing, every texel under 1/1000: Medali's battle court, lmg30 / lmg31, BC6H blocks of endpoint 1 /
                // 65536 [data]: not baked for the battle state; left out, so its materials take the probes as the ones without a lightmap do)
                if (!probe && kv.Key.EndsWith(".f32", StringComparison.Ordinal) && Empty(kv.Value)) { log?.Invoke($"{area}: lightmap {kv.Key} is empty: left out"); continue; }
                if (!probe && kv.Key.EndsWith(".f32", StringComparison.Ordinal)) lightmaps++;
                blobs[kv.Key] = kv.Key.EndsWith(".f32", StringComparison.Ordinal) ? Half(kv.Value) : kv.Value;
                meta[kv.Key] = "\"kind\":\"svlight-file\"";
            }
            var w = new JsonWriter(indent: false);
            w.BeginObject().Name("version").Value(Version).Name("scene").Value(room.Scene).Name("light").Value(room.Light);
            w.Name("sets").BeginArray(); w.Value("master"); w.Value(room.Light); w.EndArray();
            // (stages5: a room without a lightmap, the open arenas, takes the main light on its surfaces as the light set gives it;
            // the rooms with lightmaps keep z48's reading: the main light baked in, not added)
            w.Name("mainLight").Value(lightmaps == 0);
            w.Name("sky").Value(room.Sky);
            // (stages5e) the room's light category: the CategoryLabel most of its Standard materials name (trmtr int parameter [data]); the light
            // set's "dir_<category>" (Selectable) group is the sun those materials take (the schoolyard: dir_1, 6.5 x (1.05, 1, 0.95) at noon,
            // where DirectionalMain is 1); -1 none
            // (Scarlet/Violet's rooms only: Legends Z-A's arena sets give their categories 10-15 x lights, which washed 0384 out white; their
            // arenas keep DirectionalMain, as their verdicts were given)
            w.Name("category").Value(room.Game == "sv" ? Category(read, models) : -1);
            w.Name("centre").BeginArray().Value(room.Centre.X).Value(room.Centre.Y).Value(room.Centre.Z).EndArray().Name("turn").Value(room.Turn);
            w.EndObject();
            blobs["svstage.json"] = Encoding.UTF8.GetBytes(w.ToString());
            meta["svstage.json"] = "\"kind\":\"svstage-json\"";
            log?.Invoke($"{area}: {scene.Parts.Count} parts ({models.Count} models), {combined.Meshes.Count} meshes, {combined.Materials.Count} materials, {textures.Count} textures, light {light.Files.Count} files");
            return GlbWriter.Write(combined, textures, m => mappings.TryGetValue(m.Name, out var map) ? map : new MaterialMapping(), null, blobs, meta);
        }

        // The probe files (SvRoomLight.ProbeKey) the room look draws: the last set in the stack whose Probe group names both.
        static HashSet<string> UsedProbes(Func<string, byte[]> read, string[] sets)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in sets)
            {
                var bytes = read(path);
                if (bytes == null) continue;
                try
                {
                    var probe = SvLightSet.Read(bytes, path).Groups.Find(g => g.Type == "Probe");
                    if (probe != null && probe.Strings.TryGetValue("DiffuseProbe", out var d) && probe.Strings.TryGetValue("SpecularProbe", out var sp) && !string.IsNullOrEmpty(d) && !string.IsNullOrEmpty(sp))
                    {
                        used.Clear();
                        used.Add(SvRoomLight.ProbeKey(path, d));
                        used.Add(SvRoomLight.ProbeKey(path, sp));
                    }
                }
                catch (Exception) { }
            }
            return used;
        }

        static int Category(Func<string, byte[]> read, List<string> models)
        {
            var counts = new Dictionary<int, int>();
            foreach (var path in models)
            {
                try
                {
                    int slash = path.LastIndexOf('/');
                    string folder = path.Substring(0, slash + 1), file = path.Substring(slash + 1);
                    Func<string, byte[]> r = f => read(folder + f);
                    if (r(file) == null) continue;
                    var model = TrinityModelReader.Read(file, r);
                    TrinityModelReader.ReadIntParameters(file, r, model);
                    foreach (var m in model.Materials)
                        if (m.Shader == "Standard" && m.Ints.TryGetValue("CategoryLabel", out int c) && c >= 0)
                            counts[c] = counts.TryGetValue(c, out int n) ? n + 1 : 1;
                }
                catch (Exception) { }
            }
            return counts.Count == 0 ? -1 : counts.OrderByDescending(kv => kv.Value).First().Key;
        }

        static bool Empty(byte[] f32)
        {
            if (f32 == null || f32.Length < 20) return true;
            for (int at = 20; at + 4 <= f32.Length; at += 16) // (r, g, b of each texel; a is 1)
                for (int c = 0; c < 3 && at + c * 4 + 4 <= f32.Length; c++)
                    if (Math.Abs(BitConverter.ToSingle(f32, at + c * 4)) > 1e-3f) return false;
            return true;
        }

        // An "f32 " float file (SvRoomLight) as "f16 ": the same header, every value a half float.
        public static byte[] Half(byte[] f32)
        {
            if (f32 == null || f32.Length < 20 || BitConverter.ToInt32(f32, 0) != 0x20323366) return f32;
            int count = (f32.Length - 20) / 4;
            var o = new byte[20 + count * 2];
            Array.Copy(f32, o, 20);
            BitConverter.GetBytes(0x20363166).CopyTo(o, 0); // "f16 "
            for (int i = 0; i < count; i++)
            {
                ushort h = ToHalf(BitConverter.ToSingle(f32, 20 + i * 4));
                o[20 + i * 2] = (byte)h; o[21 + i * 2] = (byte)(h >> 8);
            }
            return o;
        }

        static ushort ToHalf(float value)
        {
            uint f = BitConverter.ToUInt32(BitConverter.GetBytes(value), 0);
            uint sign = (f >> 16) & 0x8000, exp = (f >> 23) & 0xFF, mant = f & 0x7FFFFF;
            if (exp == 0xFF) return (ushort)(sign | 0x7C00 | (mant != 0 ? 0x200u : 0)); // inf / nan
            int e = (int)exp - 127 + 15;
            if (e >= 0x1F) return (ushort)(sign | 0x7C00);                             // too big: inf
            if (e <= 0)
            {
                if (e < -10) return (ushort)sign;                                      // too small: zero
                mant |= 0x800000;
                int shift = 14 - e;
                uint half = mant >> shift;
                if (((mant >> (shift - 1)) & 1) != 0) half++;                          // round
                return (ushort)(sign | half);
            }
            uint r = sign | ((uint)e << 10) | (mant >> 13);
            if ((mant & 0x1000) != 0) r++;                                             // round (may carry into the exponent: fine)
            return (ushort)r;
        }

        static void Rename(MaterialMapping map, Dictionary<string, string> renamed)
        {
            string R(string s) => s != null && renamed.TryGetValue(s, out var r) ? r : s;
            map.BaseColorTexture = R(map.BaseColorTexture); map.NormalTexture = R(map.NormalTexture); map.EmissiveTexture = R(map.EmissiveTexture);
            map.MetallicRoughnessTexture = R(map.MetallicRoughnessTexture); map.OcclusionTexture = R(map.OcclusionTexture);
            foreach (var k in map.Maps.Keys.ToList()) map.Maps[k] = R(map.Maps[k]);
        }

        // ---- The stage list (SwshStages' format, game "sv") ----

        // The shaders PokeSim's room look draws (PokeSim/SvRoom for Standard / Transparent, glTFast's own for Unlit) and the ones
        // the props' conversion leaves out (Shadow, Decal): a room made of these is drawn.
        // (Tree, Water, BGTransparent and Legends Z-A's GroundVertexBlend3MT, BGLayer, AlphaClipHeight: glTFast's own materials as the props'
        // path bakes them, their programs not translated; Effect: left out, LeftOut. The verdicts say whether a room looks right.)
        public static readonly string[] DrawnShaders = { "Standard", "Transparent", "Unlit", "Shadow", "Decal", "Tree", "Water", "BGTransparent", "Effect", "GroundVertexBlend3MT", "BGLayer", "AlphaClipHeight" };
        public static readonly string[] LeftOut = { "Effect" };

        // names: message/dat/English/common/place_name's lines (label -> text), or null.
        // za: Legends Z-A's arenas (ZaRooms, read: Z-A's archive) instead of Scarlet/Violet's rooms.
        public static List<SwshStages.Stage> Build(Func<string, byte[]> read, SwshStage table, IReadOnlyDictionary<string, string> names, Action<string> log = null, bool za = false)
        {
            var stages = new List<SwshStages.Stage>();
            int id = 0;
            foreach (var room in za ? ZaRooms : Rooms)
            {
                var s = new SwshStages.Stage { Id = id++, Area = room.Area, PresetFrom = "light-set", Centre = room.Centre, Turn = room.Turn, CentreFrom = room.Why };
                stages.Add(s);
                try
                {
                    if (names != null && room.NameKey != null && names.TryGetValue(room.NameKey, out var name) && !string.IsNullOrEmpty(name)) s.Name = name;
                    if (read(room.ScenePath) == null) { s.Issues.Add(("models", null, 0)); continue; }
                    var scene = Scene(read, room);
                    var tris = new List<Vector3>();
                    var walls = new List<Vector3>();
                    var min = new Vector3(float.MaxValue);
                    var max = new Vector3(float.MinValue);
                    var turn = Matrix4x4.CreateRotationY(-s.Turn * (float)Math.PI / 180);
                    var shift = Matrix4x4.CreateTranslation(-room.Centre);
                    var read2 = new Dictionary<string, ModelData>();
                    foreach (var part in scene.Parts)
                    {
                        if (!read2.TryGetValue(part.Model, out var model))
                        {
                            int slash = part.Model.LastIndexOf('/');
                            string folder = part.Model.Substring(0, slash + 1), file = part.Model.Substring(slash + 1);
                            model = read(part.Model) != null ? TrinityModelReader.Read(file, f => read(folder + f)) : null;
                            read2[part.Model] = model;
                            if (model == null) continue;
                            foreach (var m in model.Materials) s.Shaders.Add(m.Shader ?? "?"); // (before the props' cut: what the room holds)
                            SvExporter.RestProp(model, jointRelative: true);
                            s.Models.Add(part.Model);
                        }
                        if (model == null) continue;
                        var at = part.World * shift * turn;
                        var floor = new HashSet<string>(model.Materials.Where(Floor).Select(m => m.Name), StringComparer.Ordinal);
                        var wall = new HashSet<string>(model.Materials.Where(m => Floor(m) && !AlphaTested(m)).Select(m => m.Name), StringComparer.Ordinal);
                        foreach (var mesh in model.Meshes)
                        {
                            if (mesh.Positions == null) continue;
                            var p = mesh.Positions.Select(v => Vector3.Transform(v, at)).ToArray();
                            foreach (var v in p) { min = Vector3.Min(min, v); max = Vector3.Max(max, v); }
                            foreach (var sub in mesh.SubMeshes)
                                if (sub.Material != null && floor.Contains(sub.Material))
                                    for (int i = 0; i + 2 < sub.Indices.Length; i += 3)
                                    {
                                        var a = p[sub.Indices[i]]; var b = p[sub.Indices[i + 1]]; var c = p[sub.Indices[i + 2]];
                                        tris.Add(a); tris.Add(b); tris.Add(c);
                                        if (wall.Contains(sub.Material)) { walls.Add(a); walls.Add(b); walls.Add(c); }
                                    }
                        }
                    }
                    s.Drawable = s.Models.Count > 0 && s.Shaders.All(x => Array.IndexOf(DrawnShaders, x) >= 0);
                    s.BoxMin = min;
                    s.BoxMax = max;
                    s.Triangles = tris.Count / 3;
                    SwshStages.MeasurePlaces(s, tris, walls, table);
                }
                catch (Exception x) { s.Issues.Add(("unreadable", null, 0)); log?.Invoke($"{room.Scene}: {x.Message}"); }
            }
            return stages;
        }

        // What a Pokemon could stand on: not a see-through layer, not a glow, not what the props leave out.
        static bool Floor(MaterialData m)
        {
            string type = m.AlphaType ?? "", n = (m.Name ?? "").ToLowerInvariant();
            if (m.Shader == "Shadow" || m.Shader == "Decal" || m.Shader == "Transparent" || m.Shader == "Unlit" || m.Shader == "Effect" || m.Shader == "BGTransparent") return false;
            if (type == "Blend" || type == "BlendPreMultiAlpha" || type == "Add" || type == "Mul") return false;
            return !(n.EndsWith("_collision") || n.Contains("collision_shape"));
        }

        static bool AlphaTested(MaterialData m) => m.ShaderOptions.TryGetValue("EnableAlphaTest", out var t) && t == "True";
    }
}
