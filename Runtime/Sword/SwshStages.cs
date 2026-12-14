using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Sword
{
    // (stages1a, 2026-12-13) Sword/Shield's battle areas as a stage list (PokeSim's stage choice, its Docs/battle-stages-plan.md):
    // every area of battle/data_table/background.prmb with what the player's own files say about it, made per machine. Our own
    // reader over the layouts the files have:
    //   battle/data_table/background.prmb   a parameter table (SwshDynamax.Motions' prmb layout): the root's last field holds the
    //                                       areas, each a typed node of 15 fields in order: 0 its id, 1 the area, 2 a hash, 3-9
    //                                       ints (5 = the move Nature Power turns into there: 161 Tri Attack in buildings, 412
    //                                       Energy Ball on grass, 408 Power Gem in caves, 414 Earth Power, 403 Air Slash, 58 Ice
    //                                       Beam, 56 Hydro Pump [data: Gen 8's Nature Power moves]; 7 = 1 on the stadium and
    //                                       versus pitches), 10 48 floats, 11 a hash, 12 the ground kind ("linoleum", "soil",
    //                                       "grass", "wagrass", "field", "rock", "sand", "snow", "water", "concrete", "marble",
    //                                       "iron"), 13 / 14 ints. The first entry is "none".
    //   archive/field/resident/placement.gfpak/<area>.bin   its light preset (SwshLightPreset.Placement)
    //   field/model/<area>/...              its models (SwshField.ModelFiles): their shaders (the engine draws FieldDefaultShader
    //                                       only today) and the battle's centre (SwshField.Centre)
    //   message/English/common/place_name_indirect.dat (+ .tbl)   its place's name ("at Turffield Stadium"), by the zone in
    //                                       the area's name (NameKeys)
    //   battle/default_placement/...        where the sides stand round the centre (SwshStage), to measure the floor there
    // Nothing read says where a battle stands in an area or which way it faces: the centre is SwshField's, the turn 0 (the area's
    // +z towards the player's side, as the default placement has it) unless Turns lists a fitted one, and the floor under every
    // place a battle uses is measured on the models (Measure).
    public static class SwshStages
    {
        public const int Version = 7; // bump when the list's content changes (its cache stamp; 7 (stage review 2026-12-14): the sand-pad seas turned 270 (Turns) and the trainers' reach on land where an area has water (WaterShader); 6 (stage review 2026-12-14): the areas' _90 / _91 parts measured too (SwshField 14: the Isle of Armor towers' floor reaches the court rule's 11 m); 5 (stages3): every stage on its own placement preset; 4 (stages2): the sky, water, local-light and grass-billboard shaders drawn (SwshField.DrawnShaders); 3 (stages1c round 6): the Tower's preset its own fel_178; 2 (stages1b): "trainerReach" / "trainerDistance")
        public const string Background = "battle/data_table/background.prmb";
        public const string PlaceNames = "message/English/common/place_name_indirect";

        // Fitted turns (degrees about +y, from the area's +z to the battle's +z) [fit, by look (stages1a's renders): every Gym pitch,
        // Wyndon's and the two versus pitches have their halfway line along the area's z and their Gym's emblem at both x ends, so
        // the sides stand along x and the camera behind the player looks at an emblem; Spikemuth's street court runs along x with
        // Piers' stage at its +x end (270: the stage behind the foe)]. Nothing read says which end is the player's.
        public static readonly Dictionary<string, float> Turns = new Dictionary<string, float>
        {
            ["a_t0301_g0110"] = 90, ["a_t0401_g0110"] = 90, ["a_t0501_g0110"] = 90, ["a_t0501_g0210"] = 90, ["a_t0601_g0110"] = 90,
            ["a_t0701_g0110"] = 90, ["a_t0701_g0210"] = 90, ["a_c0101_g0210"] = 90, ["a_c0201_g0210"] = 90,
            ["a_pl0110"] = 90, ["a_pl0120"] = 90, ["a_btl35_vs01"] = 90, ["a_btl36_vs02"] = 90,
            ["a_btl23_t0802"] = 270,
            // (stage review 2026-12-14, owner: "the pokemon are supposed to be on the piece of land rather than in the middle of the water
            // body") Route 9's bay and the two seas built from it (the Isle of Armor sea, the Crown Tundra ice floes) carry the battle's
            // two sand pads at the centre [files: "sand_B" / "sand_b" (rock02 / sand01 / sandsnow01) over area x 189.2 .. 210, z 194.7 ..
            // 205.2, their foam rings "wabe_b3" (x 189.2 .. 200) and "wabe_b4" (x 200.4 .. 209.4)]: side by side along the area's x, so
            // the court runs along x (the default placement's Pokemon at 2-2.5 m and trainers at 5.8 m stand on them). No placement,
            // offset or turn in the files says which end is the player's; 270 stands the player on the larger pad [fit].
            ["a_btl21_r0902"] = 270, ["a_btl77_wr02"] = 270, ["a_btl76_wr03"] = 270,
        };

        public sealed class Stage
        {
            public int Id;                  // background.prmb's
            public string Area, Ground, Name, NameLabel;
            public int NaturePower;
            public int[] Params;            // background.prmb's fields 3, 4, 6, 7, 8, 9, 13, 14 as read (research)
            public int Preset = -1, GamePreset = -1, Twin = -1;
            public string PresetFrom;       // "placement" (the area's own), "chosen" (SwshLightPreset.AreaPresets), "ground" (its ground kind's usual)
            public readonly List<string> Models = new List<string>();
            public readonly SortedSet<string> Shaders = new SortedSet<string>(StringComparer.Ordinal);
            public bool Drawable;           // models found and every material one the engine translates (SwshField.DrawnShaders; FieldDefaultShader only until stages2)
            public Vector3 Centre;          // the battle's centre in the area's frame (metres): SwshField moves it to the GLB's origin
            public string CentreFrom;       // "logo", "tile", "none"
            public float Turn;              // degrees about +y from the area's +z to the battle's +z (the player's side)
            public Vector3 BoxMin, BoxMax;  // the models' box round the centre
            public int Triangles;
            public readonly List<(string Place, float? Floor)> Floors = new List<(string, float?)>(); // the floor under each place, from the centre's
            // What's wrong where: Kind "no-floor" (nothing to stand on), "step" (the floor's height off the centre's by Metres), "over"
            // (a wall Metres over the floor), "blocked" (the waiting camera's view of the place), "eye" (the camera's eye under the floor,
            // Metres its floor's height), "models" (none found), "unreadable"; Place one of Measure's (null for the stage as a whole).
            public readonly List<(string Kind, string Place, float Metres)> Issues = new List<(string, string, float)>();
            // (stages1b) How far out along the court line (1 m to each trainer's own left, as the court rule stands them) the floor goes
            // on both sides without a gap or a step (TrainerReach, metres; 11 or more: to the court spot), and the distance proposed for
            // our trainers on this stage (TrainerDistance: the court rule's 11 m where the floor reaches it, else the reach less a
            // metre to keep them off the edge, rounded down to half metres, never nearer than Sword/Shield's own spot 5.8 m).
            public float TrainerReach = -1, TrainerDistance = -1;
        }

        // The list (null without background.prmb). log: notes per area.
        public static List<Stage> Build(Func<string, byte[]> read, Action<string> log = null)
        {
            var bg = read(Background);
            if (bg == null) return null;
            var stages = ReadBackground(bg);
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var dat = read(PlaceNames + ".dat");
                if (dat != null) foreach (var l in GameText.Read(dat, read(PlaceNames + ".tbl"))) if (l.Label != null && !string.IsNullOrEmpty(l.Text)) names[l.Label] = l.Text;
            }
            catch (Exception e) { log?.Invoke("place names: " + e.Message); }
            var table = SwshStage.TryRead(read);
            foreach (var s in stages)
            {
                try { Fill(s, read, names, table); }
                catch (Exception e) { s.Issues.Add(("unreadable", null, 0)); log?.Invoke($"{s.Area}: {e.Message}"); }
            }
            // An area without a placement takes the preset most areas of its ground kind take (none so far: all 71 have one).
            var usual = GroundPresets(stages);
            foreach (var s in stages)
                if (s.Preset < 0 && s.Ground != null && usual.TryGetValue(s.Ground, out int p)) { s.Preset = p; s.PresetFrom = "ground"; }
            return stages;
        }

        // The preset most areas of each ground kind have as their own.
        public static Dictionary<string, int> GroundPresets(List<Stage> stages) =>
            stages.Where(s => s.GamePreset >= 0 && s.Ground != null).GroupBy(s => s.Ground)
                .ToDictionary(g => g.Key, g => g.GroupBy(s => s.GamePreset).OrderByDescending(x => x.Count()).ThenBy(x => x.Key).First().Key, StringComparer.Ordinal);

        static List<Stage> ReadBackground(byte[] d)
        {
            var root = FbTable.Root(d);
            var nodes = root.Vector(0);
            var values = root.Vector(1);
            int[] Children(int node)
            {
                var c = nodes.Table(node).Vector(1);
                if (c.IsNull) return new int[0];
                var r = new int[c.Length];
                for (int i = 0; i < r.Length; i++) r[i] = (int)c.U32(i);
                return r;
            }
            int Type(int node) => nodes.Table(node).I32(3, -1);
            object Value(int node)
            {
                int v = nodes.Table(node).I32(2, -1);
                if (v < 0 || v >= values.Length) return null;
                var t = values.Table(v);
                var u = t.Table(1);
                switch (t.U8(0))
                {
                    case 1: return u.IsNull ? 0 : u.I32(0);
                    case 2: return u.IsNull ? 0f : u.F32(0);
                    case 3: return u.IsNull ? "" : u.String(0) ?? "";
                    case 4: return u.IsNull ? 0UL : u.U64(0);
                    default: return null;
                }
            }
            int Int(int node) => Value(node) is int i ? i : 0;
            var stages = new List<Stage>();
            foreach (int list in Children(0))
            {
                var entries = Children(list);
                if (entries.Length == 0 || Type(entries[0]) < 0) continue;
                foreach (int e in entries)
                {
                    var f = Children(e);
                    if (f.Length < 13 || !(Value(f[1]) is string area) || !area.StartsWith("a_", StringComparison.Ordinal)) continue;
                    stages.Add(new Stage
                    {
                        Id = Int(f[0]), Area = area, NaturePower = Int(f[5]), Ground = Value(f[12]) as string,
                        Params = new[] { 3, 4, 6, 7, 8, 9, 13, 14 }.Where(k => k < f.Length).Select(k => Int(f[k])).ToArray(),
                    });
                }
            }
            return stages;
        }

        static void Fill(Stage s, Func<string, byte[]> read, Dictionary<string, string> names, SwshStage table)
        {
            // ---- Light ----
            var placement = SwshLightPreset.Placement(read, s.Area);
            if (placement != null) { s.GamePreset = placement.Value.Own; s.Twin = placement.Value.Twin; }
            // (v5, stages3) the battle stage takes the area's own placement preset everywhere (owner 2026-12-13: the island meadow on its
            // fel_308); a fitted one (SwshLightPreset.AreaPresets) stays the signature-move field's, carried beside it (SwshField 13)
            if (placement != null) { s.Preset = placement.Value.Own; s.PresetFrom = "placement"; }
            else if (SwshLightPreset.AreaPresets.TryGetValue(s.Area, out int chosen)) { s.Preset = chosen; s.PresetFrom = "chosen"; }

            // ---- Name ----
            foreach (var key in NameKeys(s.Area))
                if (names.TryGetValue(key, out var text) && Bare(text) is string bare && bare.Length > 0) { s.Name = bare; s.NameLabel = key; break; }

            // ---- Models ----
            var parts = new List<SwshModelReader.Result>();
            foreach (var (name, data) in SwshField.ModelFiles(read, s.Area))
            {
                s.Models.Add(name);
                parts.Add(SwshModelReader.Read(data, name));
            }
            if (parts.Count == 0) { s.Issues.Add(("models", null, 0)); return; }
            foreach (var r in parts) foreach (var m in r.Materials) s.Shaders.Add(m.Shader ?? "?");
            s.Drawable = s.Shaders.All(x => Array.IndexOf(SwshField.DrawnShaders, x) >= 0); // (stages2: SwshField v12's translations)
            s.Centre = SwshField.Centre(parts, out s.CentreFrom);
            s.Turn = Turns.TryGetValue(s.Area, out float turn) ? turn : 0;
            Measure(s, parts, table);
        }

        // The place-name labels that may name an area, best first: its zone ("PLACENAME_Z_<zone>_01": a_btl02_r0101 -> R0101,
        // a_t0301_g0110 -> T0301_G0110), then the place it belongs to (a pitch g0110 / g0210 -> its stadium g0101, a room i0210 ->
        // i0201, bt0110 -> bt0101), the Isle of Armor's towers named without their zone (i0201 -> WR0201_I0201) and a whole region
        // (wr01 -> WR0101's second line, "in a Wild Area").
        public static IEnumerable<string> NameKeys(string area)
        {
            string zone = (area.StartsWith("a_btl", StringComparison.Ordinal) && area.IndexOf('_', 2) > 0 ? area.Substring(area.IndexOf('_', 2) + 1) : area.Substring(2)).ToUpperInvariant();
            yield return $"PLACENAME_Z_{zone}_01";
            var m = Regex.Match(zone, @"^(.*?)([A-Z]+)(\d\d)(\d\d)$");
            if (m.Success)
            {
                string head = m.Groups[1].Value + m.Groups[2].Value;
                if (m.Groups[4].Value != "01") yield return $"PLACENAME_Z_{head}{m.Groups[3].Value}01_01"; // (i0210 -> i0201)
                if (m.Groups[3].Value != "01" && m.Groups[1].Value.Length > 0) yield return $"PLACENAME_Z_{head}0101_01"; // (a building's g0210 -> g0101)
            }
            if (Regex.IsMatch(zone, @"^I\d{4}$")) yield return $"PLACENAME_Z_WR0201_{zone}_01";
            if (Regex.IsMatch(zone, @"^WR\d\d$")) yield return $"PLACENAME_Z_{zone}01_02";
        }

        // "at Turffield Stadium" -> "Turffield Stadium" (the English lines' leading words; another language's line stays whole).
        static readonly string[] Leads = { "in the town of ", "in the city of ", "at the ", "on the ", "in the ", "near the ", "around the ", "in a ", "at ", "on ", "in " };
        public static string Bare(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            text = text.Trim();
            foreach (var lead in Leads) if (text.StartsWith(lead, StringComparison.Ordinal)) { text = text.Substring(lead.Length); break; }
            return text.Length > 0 ? char.ToUpperInvariant(text[0]) + text.Substring(1) : null;
        }

        // ---- The floor under the battle's places ----
        // The models' floors and walls (Floor, Wall) in the battle's frame; at each place the default placement uses (single: the two
        // Pokemon by the medium size column, the two trainers; doubles: the four Pokemon; the Dynamax giants' column, 16.6 m out) the
        // floor's height (the highest floor up to 2 m over the centre's level) and any wall within 2 m over it; the waiting camera's
        // eye over the floor and its view of each Pokemon clear of walls.
        internal static void Measure(Stage s, List<SwshModelReader.Result> parts, SwshStage table)
        {
            var turn = Matrix4x4.CreateRotationY(-s.Turn * (float)Math.PI / 180);
            var tris = new List<Vector3>();  // floors
            var walls = new List<Vector3>(); // the floors that hide what's behind them
            var land = new List<Vector3>();  // (stage review 2026-12-14) the floors that aren't water (WaterShader)
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var r in parts)
            {
                var world = GlbWriter.WorldMatrices(r.Model);
                var floor = new HashSet<string>(r.Materials.Where(Floor).Select(m => m.Name), StringComparer.Ordinal);
                var wall = new HashSet<string>(r.Materials.Where(Wall).Select(m => m.Name), StringComparer.Ordinal);
                var water = new HashSet<string>(r.Materials.Where(m => m.Shader == "WaterShader").Select(m => m.Name), StringComparer.Ordinal);
                foreach (var mesh in r.Model.Meshes)
                {
                    int at = r.Model.Nodes.FindIndex(x => x.Name == mesh.Name);
                    var bind = (at >= 0 ? world[at] : Matrix4x4.Identity) * Matrix4x4.CreateTranslation(-s.Centre) * turn;
                    var p = mesh.Positions.Select(v => Vector3.Transform(v, bind)).ToArray();
                    foreach (var v in p) { min = Vector3.Min(min, v); max = Vector3.Max(max, v); }
                    foreach (var sub in mesh.SubMeshes)
                        if (sub.Material != null && floor.Contains(sub.Material))
                            for (int i = 0; i + 2 < sub.Indices.Length; i += 3)
                            {
                                var a = p[sub.Indices[i]]; var b = p[sub.Indices[i + 1]]; var c = p[sub.Indices[i + 2]];
                                tris.Add(a); tris.Add(b); tris.Add(c);
                                if (wall.Contains(sub.Material)) { walls.Add(a); walls.Add(b); walls.Add(c); }
                                if (!water.Contains(sub.Material)) { land.Add(a); land.Add(b); land.Add(c); }
                            }
                }
            }
            s.BoxMin = min;
            s.BoxMax = max;
            s.Triangles = tris.Count / 3;
            MeasurePlaces(s, tris, walls, table, land.Count < tris.Count ? land : null);
        }

        // (stages4) The battle's places measured on the floor triangles (tris) and the solid ones (walls), in the battle's frame (the
        // centre at the origin, its +z towards the player's side): Measure's for Sword/Shield's and Let's Go's models, SvStage's for
        // Scarlet/Violet's rooms.
        internal static void MeasurePlaces(Stage s, List<Vector3> tris, List<Vector3> walls, SwshStage table, List<Vector3> land = null)
        {
            if (table == null) return;
            var places = new List<(string Name, Vector3 At)>();
            var mine = table.Pokemon(0, 0, 1);
            var foe = table.Pokemon(0, 1, 1);
            places.Add(("centre", Vector3.Zero));
            places.Add(("mine", new Vector3(mine.X, 0, mine.Z)));
            places.Add(("foe", new Vector3(foe.X, 0, foe.Z)));
            for (int t = 0; t < 2; t++) { var tr = table.Trainer(0, t); places.Add((t == 0 ? "mineTrainer" : "foeTrainer", new Vector3(tr.X, 0, tr.Z))); }
            // (PokeSim's battles stand their trainers where Scarlet/Violet's courts do: 11 m from the middle, 1 m to their own left)
            places.Add(("mineCourt", new Vector3(-1, 0, 11)));
            places.Add(("foeCourt", new Vector3(1, 0, -11)));
            try
            {
                for (int slot = 0; slot < Math.Min(4, table.Slots(1)); slot++) { var d = table.Pokemon(1, slot, 1); places.Add(($"doubles{slot}", new Vector3(d.X, 0, d.Z))); }
            }
            catch (Exception) { }
            var giantMine = table.Pokemon(0, 0, 4);
            var giantFoe = table.Pokemon(0, 1, 4);
            places.Add(("giantMine", new Vector3(giantMine.X, 0, giantMine.Z)));
            places.Add(("giantFoe", new Vector3(giantFoe.X, 0, giantFoe.Z)));
            var floors = new Dictionary<string, float?>();
            foreach (var (name, at) in places)
            {
                var hits = Vertical(tris, at.X, at.Z);
                float? floor = null;
                foreach (var y in hits) if (y <= 2f && (floor == null || y > floor)) floor = y;
                floors[name] = floor;
                s.Floors.Add((name, floor));
                if (floor == null) { s.Issues.Add(("no-floor", name, 0)); continue; }
                if (Math.Abs(floor.Value) > 0.3f) s.Issues.Add(("step", name, floor.Value));
                float over = Vertical(walls, at.X, at.Z).Where(y => y > floor.Value + 0.05f).DefaultIfEmpty(float.MaxValue).Min();
                if (over < floor.Value + 2f) s.Issues.Add(("over", name, over - floor.Value));
            }
            // (stages1b) the trainers' reach along the court line, both sides
            float Reach(float x, float sign)
            {
                float reached = 0;
                for (float d = 0; d <= Court + 0.001f; d += 0.25f)
                {
                    var f = Vertical(tris, x, sign * d).Where(y => y <= 2f).DefaultIfEmpty(float.NaN).Max();
                    if (float.IsNaN(f) || Math.Abs(f) > 0.3f) break;
                    reached = d;
                }
                return reached;
            }
            s.TrainerReach = Math.Min(Reach(-1, 1), Reach(1, -1));
            // (stage review 2026-12-14) where the area has water, the trainers stand on land: the land's reach from the Pokemon's own
            // spot outwards, when it holds at least Sword/Shield's trainer spot (the sand-pad seas: 8-10 m); else as before (the Wild
            // Area's shallows: water all round)
            if (land != null)
            {
                float LandReach(float x, float sign)
                {
                    float reached = 0;
                    for (float d = 2.5f; d <= Court + 0.001f; d += 0.25f)
                    {
                        var f = Vertical(land, x, sign * d).Where(y => y <= 2f).DefaultIfEmpty(float.NaN).Max();
                        if (float.IsNaN(f) || Math.Abs(f) > 0.3f) break;
                        reached = d;
                    }
                    return reached;
                }
                float onLand = Math.Min(LandReach(-1, 1), LandReach(1, -1));
                if (onLand >= GameTrainer + 1) s.TrainerReach = onLand;
            }
            s.TrainerDistance = s.TrainerReach >= Court ? Court : Math.Max(GameTrainer, (float)Math.Floor((s.TrainerReach - 1) * 2) / 2);
            // the waiting camera (the medium columns' eye) over its floor and its view of the two Pokemon
            var cam = table.WaitCamera(0, 1, 1);
            var eye = new Vector3(cam.Eye[0], cam.Eye[1], cam.Eye[2]);
            var eyeFloor = Vertical(tris, eye.X, eye.Z).Where(y => y <= eye.Y + 2f).DefaultIfEmpty(float.MinValue).Max();
            if (eyeFloor > eye.Y - 0.05f) s.Issues.Add(("eye", null, eyeFloor));
            foreach (var who in new[] { "mine", "foe" })
                if (floors.TryGetValue(who, out var f) && f != null)
                {
                    var target = places.First(p => p.Name == who).At + new Vector3(0, f.Value + 0.6f, 0);
                    if (Blocked(walls, eye, target)) s.Issues.Add(("blocked", who, 0));
                }
        }

        // The court rule's trainer distance (Scarlet/Violet's courts, PokeSim's battles) and Sword/Shield's own (the default placement's
        // trainer spot, 5.8 m) [data].
        public const float Court = 11, GameTrainer = 5.8f;

        // What a Pokemon could stand on: not sky, not see-through (glass, fog, painted lines: "_tp", blend 5), not a light effect's
        // card; blended, emissive ("stagefloor" on the tower summit) and alpha-tested floors (Ballonlea's grass) count. Walls (what
        // the camera can't see through and nothing stands in) leave the alpha-tested ones out too (leaves, grass cards).
        static bool Floor(SwshModelReader.Material m)
        {
            string n = (m.Name ?? "").ToLowerInvariant();
            if (m.Shader != null && m.Shader.IndexOf("Sky", StringComparison.Ordinal) >= 0) return false;
            if (n.Contains("_tp") || m.Blend == 5) return false;
            return !(n.Contains("lighteffect") || n.EndsWith("_eo") || n.Contains("_eo_") || n.Contains("_eo1"));
        }

        static bool Wall(SwshModelReader.Material m) => Floor(m) && m.StaticValue("TextureAlphaTestEnable", 0) <= 0;

        // Every solid surface's height on the vertical line through (x, z).
        static List<float> Vertical(List<Vector3> tris, float x, float z)
        {
            var ys = new List<float>();
            for (int i = 0; i + 2 < tris.Count; i += 3)
            {
                var a = tris[i]; var b = tris[i + 1]; var c = tris[i + 2];
                if (x < Math.Min(a.X, Math.Min(b.X, c.X)) || x > Math.Max(a.X, Math.Max(b.X, c.X)) || z < Math.Min(a.Z, Math.Min(b.Z, c.Z)) || z > Math.Max(a.Z, Math.Max(b.Z, c.Z))) continue;
                float d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
                if (Math.Abs(d) < 1e-9f) continue;
                float u = ((b.Z - c.Z) * (x - c.X) + (c.X - b.X) * (z - c.Z)) / d;
                float v = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / d;
                float w = 1 - u - v;
                if (u < -1e-5f || v < -1e-5f || w < -1e-5f) continue;
                ys.Add(u * a.Y + v * b.Y + w * c.Y);
            }
            return ys;
        }

        // Whether a solid triangle crosses the segment from -> to (its last 5 % aside: the place's own floor).
        static bool Blocked(List<Vector3> tris, Vector3 from, Vector3 to)
        {
            var dir = to - from;
            for (int i = 0; i + 2 < tris.Count; i += 3)
            {
                var e1 = tris[i + 1] - tris[i];
                var e2 = tris[i + 2] - tris[i];
                var p = Vector3.Cross(dir, e2);
                float det = Vector3.Dot(e1, p);
                if (Math.Abs(det) < 1e-9f) continue;
                float inv = 1 / det;
                var t0 = from - tris[i];
                float u = Vector3.Dot(t0, p) * inv;
                if (u < 0 || u > 1) continue;
                var q = Vector3.Cross(t0, e1);
                float v = Vector3.Dot(dir, q) * inv;
                if (v < 0 || u + v > 1) continue;
                float t = Vector3.Dot(e2, q) * inv;
                if (t > 0.001f && t < 0.95f) return true;
            }
            return false;
        }

        // The list as JSON (PokeSim's BattleStages reads it): {"version", "game": "swsh", "stamp", "groundPresets": {ground: preset},
        // "stages": [{"id": "swsh:<area>", "area", "bg", "ground", "naturePower", "params", "name", "nameLabel", "preset", "presetFrom",
        // "gamePreset", "twin", "models", "shaders", "drawable", "centre": [x, y, z], "centreFrom", "turn", "box": [min, max],
        // "triangles", "trainerReach", "trainerDistance" (stages1b), "floor": {place: height or null}, "issues": [{"kind", "place", "m"}]}]};
        // metres and degrees in the game's axes.
        // (stages3) game: "lgpe" for Let's Go's backgrounds (LgpeStages: ids "lgpe:<archive>", version LgpeStages.Version)
        // (stages4) id: a stage's id when it isn't "<game>:<area>" (Scarlet/Violet's "sv:<scene>" for the area "sv_<scene>").
        public static string ToJson(List<Stage> stages, string stamp, string game = "swsh", int version = Version, Func<Stage, string> id = null)
        {
            var w = new JsonWriter(indent: false);
            w.BeginObject().Name("version").Value(version).Name("game").Value(game).Name("stamp").Value(stamp);
            w.Name("groundPresets").BeginObject();
            foreach (var kv in GroundPresets(stages).OrderBy(x => x.Key, StringComparer.Ordinal)) w.Name(kv.Key).Value(kv.Value);
            w.EndObject();
            w.Name("stages").BeginArray();
            foreach (var s in stages)
            {
                w.BeginObject().Name("id").Value(id?.Invoke(s) ?? game + ":" + s.Area).Name("area").Value(s.Area).Name("bg").Value(s.Id).Name("ground").Value(s.Ground)
                    .Name("naturePower").Value(s.NaturePower);
                w.Name("params").BeginArray(); foreach (var p in s.Params ?? new int[0]) w.Value(p); w.EndArray();
                w.Name("name").Value(s.Name).Name("nameLabel").Value(s.NameLabel)
                    .Name("preset").Value(s.Preset).Name("presetFrom").Value(s.PresetFrom).Name("gamePreset").Value(s.GamePreset).Name("twin").Value(s.Twin);
                w.Name("models").BeginArray(); foreach (var m in s.Models) w.Value(m); w.EndArray();
                w.Name("shaders").BeginArray(); foreach (var m in s.Shaders) w.Value(m); w.EndArray();
                w.Name("drawable").Value(s.Drawable);
                w.Name("centre"); V(w, s.Centre);
                w.Name("centreFrom").Value(s.CentreFrom).Name("turn").Value(Math.Round(s.Turn, 2));
                w.Name("box").BeginArray(); V(w, s.BoxMin); V(w, s.BoxMax); w.EndArray();
                w.Name("triangles").Value(s.Triangles);
                if (s.TrainerReach >= 0) w.Name("trainerReach").Value(Math.Round(s.TrainerReach, 2)).Name("trainerDistance").Value(Math.Round(s.TrainerDistance, 2));
                w.Name("floor").BeginObject();
                foreach (var (place, floor) in s.Floors) { w.Name(place); if (floor == null) w.Null(); else w.Value(Math.Round(floor.Value, 3)); }
                w.EndObject();
                w.Name("issues").BeginArray();
                foreach (var (kind, place, metres) in s.Issues)
                {
                    w.BeginObject().Name("kind").Value(kind);
                    if (place != null) w.Name("place").Value(place);
                    if (kind == "step" || kind == "over" || kind == "eye") w.Name("m").Value(Math.Round(metres, 3));
                    w.EndObject();
                }
                w.EndArray();
                w.EndObject();
            }
            w.EndArray().EndObject();
            return w.ToString();
        }

        static void V(JsonWriter w, Vector3 v)
        {
            bool ok = v.X != float.MaxValue && v.X != float.MinValue;
            w.BeginArray().Value(ok ? Math.Round(v.X, 3) : 0).Value(ok ? Math.Round(v.Y, 3) : 0).Value(ok ? Math.Round(v.Z, 3) : 0).EndArray();
        }
    }
}
