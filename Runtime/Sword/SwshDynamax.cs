using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Sword
{
    // Dynamax and Gigantamax as Sword/Shield's battle has them (Docs/swsh-vfx-research.md "Dynamax: size, place, camera"),
    // read from the player's files into one table PokeSim's stage reads (swsh_dynamax.json beside the move data):
    //   archive/gpokemon/<model>.gfpak holds <model>.gfbgpokecfg for every species and form (and every G-Max model):
    //     field 4  the Dynamax scale: the giant is the Pokemon's own battle size times this (Charizard 20.2, Pikachu 25.5,
    //              G-Max Charizard 1.12 of its G-Max model's battle size). Read from the code: 0x98ad470 copies it to +0x70
    //              of the holder, 0x8ed58c0 takes model height x (battle / model) x it as the giant's height for the
    //              camera's scale (0.72 .. 1 .. 1.333 over 16.2 / 24.5 / 30.3 m).
    //     field 5  the Dynamaxed size column (3-5) of the placement and waiting-camera tables (not the size class + 3:
    //              Pikachu, class 0, takes 5).
    //     field 8  the giant's lift (cm, negative: G-Max Corviknight -800, Charizard -250): the Dynamax setup 0x8ed4330 stores
    //              (0, field 8, 0) at the battle Pokemon's +0x3f0 (from the holder's +0x80, which 0x98ad470 copies it to), a
    //              term of its world position (0x8ec9abc: +0x3d0 + 0x3e0 + 0x3f0 + 0x430 + 0x440): the giant stands that much
    //              lower (its clip's hover is scaled with it). (wave 7, gmax)
    //     field 9  a table (locator name, offset, three numbers) and 10 / 11 / 19-22: the red cloud and the storm's particles'
    //              place and sizes (0x98aa220), not used here; 13-18 floats at +0xf0..+0x104 (not used).
    //   <model>.gfbpokecfg fields 11-16: the model's box (min x y z, max x y z, cm), what anchors 31-34 stand on (0x8ecf970).
    //   <model>.gfbpokecfg (in the model's own pack): field 7 the size class, 8 the model's height, 9 the battle's (cm).
    //   battle/default_placement/battle_default_placement_data.bin: places, trainers' places, waiting cameras (SwshStage).
    public static class SwshDynamax
    {
        public const int TableVersion = 1;
        public const string CloudLocator = "EffGcloud01";

        public sealed class Entry
        {
            public int Species, Form;
            public bool Gmax;
            public string Model;
            public int SizeClass;
            public float ModelHeight, BattleHeight; // metres
            public float Scale;                     // field 4
            public int Column;                      // field 5
            public float Lift;                      // field 8 (metres; 0 = none): the giant's +0x3f0 y (see Config)
            public float[] Box;                     // gfbpokecfg fields 11-16 (min x y z, max x y z; model metres), null = none
            public float[] Cloud;                   // (wave 7, storm) EffGcloud01's bind-pose place, model metres; null = none
            public string CloudParent;              // (wave 7, storm) its parent bone
            // (wave 9, gmaxfb3) gfbgpokecfg field 9 [code: loader 0x98ad470 -> +0x88..+0xc8; user 0x98aa220]: the locator the red
            // cloud rides (FNV-1a hashed name), its height above it (field 9's offset y, metres; the code adds (0, y, 0)) and its scale.
            public string CloudLocatorName;
            public float CloudRise, CloudScale;
        }

        // field 4 and 5 of a model's gfbgpokecfg, null when it has none.
        public static (float Scale, int Column)? Config(SwshGame game, string model) =>
            ConfigFull(game, model) is var c && c != null ? (c.Value.Scale, c.Value.Column) : ((float, int)?)null;

        // fields 4, 5 and 8 (metres) of a model's gfbgpokecfg, null when it has none.
        public static (float Scale, int Column, float Lift)? ConfigFull(SwshGame game, string model)
        {
            var path = game.FindFile($"archive/gpokemon/{model}.gfpak");
            if (path == null || !File.Exists(path)) return null;
            var pak = new Gfpak(File.ReadAllBytes(path), game.Oodle);
            var e = pak.Find(model + ".gfbgpokecfg");
            if (e == null) return null;
            var t = FbTable.Root(pak.Read(e));
            if (!t.Has(4)) return null;
            return (t.F32(4), t.Has(5) ? t.I32(5) : 4, t.F32(8) * 0.01f);
        }

        // A model's box (gfbpokecfg fields 11-16: min x y z, max x y z) in its own metres, the G-Max model's when gmax; null
        // when unknown (wave 7, gmax: anchors 31-34).
        public static float[] ModelBox(SwshGame game, int species, int form, bool gmax)
        {
            var m = gmax ? game.FindGmax(species, form, 0) : game.Find(species, form, 0) ?? game.Find(species, form, 1);
            var pack = m != null ? game.OpenPack(m) : null;
            var d = pack?.ReadNamed(pack.Model + ".gfbpokecfg");
            if (d == null) return null;
            var t = FbTable.Root(d);
            if (!t.Has(14) && !t.Has(15) && !t.Has(16)) return null;
            return new[] { t.F32(11) * 0.01f, t.F32(12) * 0.01f, t.F32(13) * 0.01f, t.F32(14) * 0.01f, t.F32(15) * 0.01f, t.F32(16) * 0.01f };
        }

        // The Dynamax storm's red cloud rides the model's EffGcloud01 locator (wave 7, storm: the code special-cases that name for
        // Aegislash's Blade form, 0x8ecb0c0, which takes Origin + 270 cm up [code]): its bind-pose place in model metres.
        static void Cloud(Entry e, SwshPack pack)
        {
            int at = pack?.Bones?.FindIndex(b => b.Name == CloudLocator) ?? -1;
            if (at < 0) return;
            var world = GlbWriter.WorldMatrices(SwshReaders.Skeleton(pack.Model, pack.Bones));
            var p = world[at].Translation * 0.01f;
            e.Cloud = new[] { p.X, p.Y, p.Z };
            int parent = pack.Bones[at].Parent;
            e.CloudParent = parent >= 0 && parent < pack.Bones.Count ? pack.Bones[parent].Name : null;
        }

        // (wave 9, gmaxfb3) gfbgpokecfg field 9 (table: 0 locator name, 1 offset vec3 (cm), 2 scale, 3 bool, 4 float) of a model.
        static void CloudConfig(Entry e, SwshGame game, string model)
        {
            if (Environment.GetEnvironmentVariable("SWSH_CLOUDCFG") == "0") return;
            var path = game.FindFile($"archive/gpokemon/{model}.gfpak");
            if (path == null || !File.Exists(path)) return;
            var pak = new Gfpak(File.ReadAllBytes(path), game.Oodle);
            var f = pak.Find(model + ".gfbgpokecfg");
            if (f == null) return;
            var c = FbTable.Root(pak.Read(f)).Table(9);
            if (c.IsNull) return;
            e.CloudLocatorName = c.String(0);
            var o = c.Table(1);
            e.CloudRise = o.IsNull ? 0 : o.F32(1) * 0.01f;
            e.CloudScale = c.F32(2);
        }

        public static List<Entry> Read(SwshGame game, Action<string> warn = null)
        {
            var list = new List<Entry>();
            void Add(SwshGame.Model m, bool gmax)
            {
                try
                {
                    var g = ConfigFull(game, m.Name);
                    if (g == null) return;
                    var pack = game.OpenPack(m);
                    var d = pack?.ReadNamed(pack.Model + ".gfbpokecfg");
                    if (d == null) return;
                    var t = FbTable.Root(d);
                    list.Add(new Entry
                    {
                        Species = m.Species, Form = m.Form, Gmax = gmax, Model = m.Name, SizeClass = t.U8(7),
                        ModelHeight = t.F32(8) * 0.01f, BattleHeight = t.F32(9) * 0.01f, Scale = g.Value.Scale, Column = g.Value.Column,
                        Lift = g.Value.Lift,
                        Box = t.Has(14) || t.Has(15) || t.Has(16) ? new[] { t.F32(11) * 0.01f, t.F32(12) * 0.01f, t.F32(13) * 0.01f, t.F32(14) * 0.01f, t.F32(15) * 0.01f, t.F32(16) * 0.01f } : null,
                    });
                    Cloud(list[list.Count - 1], pack);
                    CloudConfig(list[list.Count - 1], game, m.Name);
                }
                catch (Exception ex) { warn?.Invoke($"[swsh-dynamax] {m.Name}: {ex.Message}"); }
            }
            // One per species and form (the first gender, not shiny), then the G-Max models.
            var seen = new HashSet<(int, int)>();
            foreach (var m in game.Models.Where(x => !x.Shiny).OrderBy(x => x.Gender))
                if (seen.Add((m.Species, m.Form))) Add(m, false);
            var seenG = new HashSet<(int, int)>();
            foreach (var m in game.GmaxModels.Where(x => !x.Shiny).OrderBy(x => x.Gender))
                if (seenG.Add((m.Species, m.Form))) Add(m, true);
            return list;
        }

        // One Pokemon's rows of battle/data_table/poke_data.prmb (wave 7, gmaxmotion; Docs/swsh-vfx-research.md "Wave 7
        // (gmaxmotion)"): keyed by monsno, formno, sex and gType (0 its own model, 2 its G-Max model / Eternamax), the
        // waza_table row (motTypeArray: 13 motion slots for command 23's ids 30-42, spWazaNo / spMotType: one move's own slot)
        // and the timing_table row (timingArr: per slot 0-7, buturi01-04 / tokusyu01-04, the game frame its motion hits on).
        // Command 23's preload (0x8f1c7b0) reads both through the battle Pokemon's +0x540 / +0x530 (filled by 0x8e79d10 /
        // 0x8e79760 from the "waza_table" / "timing_table" resources). Null arrays: the row is missing from that table.
        public sealed class MotionRow
        {
            public int Species, Form, Sex, GType;
            public int[] Types, Timing;
            public int SpMove, SpType;
        }

        // The .prmb parameter table is FlatBuffers: root field 0 the nodes (each: 0 parent, 1 children (node indices), 2 its
        // value (index into field 1, -1 none), 3 its type (index into field 2, -1 none)), field 1 the values (0 the kind,
        // 1 a table whose field 0 is the number; absent = 0), field 2 the types (0 the type's name hash, 1 its fields: 0 the
        // field's name hash (FNV-1a 64), 1 the field type's hash). A typed node's children are its fields in that order.
        public static List<MotionRow> Motions(SwshGame game)
        {
            var d = game.Read("battle/data_table/poke_data.prmb");
            if (d == null) return null;
            var root = FbTable.Root(d);
            var nodes = root.Vector(0);
            var values = root.Vector(1);
            var types = root.Vector(2);
            ulong Fnv(string s) { ulong h = 0xcbf29ce484222645; foreach (char c in s) { h ^= c; h *= 0x100000001b3; } return h; }
            // a type's field positions by name (null when it has none of them)
            int TypeWith(string field, out Dictionary<ulong, int> at)
            {
                at = null;
                for (int i = 0; i < types.Length; i++)
                {
                    var fields = types.Table(i).Vector(1);
                    var map = new Dictionary<ulong, int>();
                    for (int f = 0; f < fields.Length; f++) map[fields.Table(f).U64(0)] = f;
                    if (map.ContainsKey(Fnv(field))) { at = map; return i; }
                }
                return -1;
            }
            int Value(int node)
            {
                int v = nodes.Table(node).I32(2, -1);
                if (v < 0 || v >= values.Length) return 0;
                var u = values.Table(v).Table(1);
                return u.IsNull ? 0 : u.I32(0);
            }
            int[] Children(int node)
            {
                var c = nodes.Table(node).Vector(1);
                if (c.IsNull) return new int[0];
                var r = new int[c.Length];
                for (int i = 0; i < c.Length; i++) r[i] = (int)c.U32(i);
                return r;
            }
            int wazaType = TypeWith("motTypeArray", out var waza), timingType = TypeWith("timingArr", out var timing);
            var rows = new Dictionary<(int, int, int, int), MotionRow>();
            var order = new List<MotionRow>();
            for (int n = 0; n < nodes.Length; n++)
            {
                int type = nodes.Table(n).I32(3, -1);
                if (type < 0 || (type != wazaType && type != timingType)) continue;
                var at = type == wazaType ? waza : timing;
                var ch = Children(n);
                int Field(string name) => at.TryGetValue(Fnv(name), out int i) && i < ch.Length ? Value(ch[i]) : 0;
                int[] Array(string name) => at.TryGetValue(Fnv(name), out int i) && i < ch.Length ? Children(ch[i]).Select(Value).ToArray() : null;
                var key = (Field("monsno"), Field("formno"), Field("sex"), Field("gType"));
                if (!rows.TryGetValue(key, out var row))
                {
                    rows[key] = row = new MotionRow { Species = key.Item1, Form = key.Item2, Sex = key.Item3, GType = key.Item4 };
                    order.Add(row);
                }
                if (type == wazaType) { row.Types = Array("motTypeArray"); row.SpMove = Field("spWazaNo"); row.SpType = Field("spMotType"); }
                else row.Timing = Array("timingArr");
            }
            return order;
        }

        // The table as JSON: pokemon [{species, form, gmax, model, sizeClass, modelHeight, battleHeight, scale, column}],
        // layouts [single, double] each {pokemon: [slot][column] [x, y, z], facing: [slot], trainers: [slot] [x, y, z],
        // trainerFacing: [slot], cameras: [player column][foe column] {eye, look, fov}}; metres and degrees in the
        // field's frame (+z towards the player's side, right-handed: PokeSim negates x).
        public static string ToJson(SwshGame game, List<Entry> entries)
        {
            var stage = SwshStage.TryRead(game) ?? throw new InvalidDataException("no battle_default_placement_data.bin");
            var w = new JsonWriter(indent: false);
            w.BeginObject().Name("version").Value(TableVersion).Name("stamp").Value(game.Stamp);
            w.Name("pokemon").BeginArray();
            foreach (var e in entries)
            {
                w.BeginObject().Name("species").Value(e.Species).Name("form").Value(e.Form).Name("gmax").Value(e.Gmax).Name("model").Value(e.Model)
                    .Name("sizeClass").Value(e.SizeClass).Name("modelHeight").Value(Math.Round(e.ModelHeight, 4)).Name("battleHeight").Value(Math.Round(e.BattleHeight, 4))
                    .Name("scale").Value(Math.Round(e.Scale, 4)).Name("column").Value(e.Column);
                // (wave 7, gmax; additive: older readers ignore them)
                if (e.Lift != 0) w.Name("lift").Value(Math.Round(e.Lift, 4));
                if (e.Box != null) { w.Name("box").BeginArray(); foreach (var v in e.Box) w.Value(Math.Round(v, 4)); w.EndArray(); }
                // (wave 7, storm; additive)
                if (e.Cloud != null) { w.Name("cloud").BeginArray(); foreach (var v in e.Cloud) w.Value(Math.Round(v, 4)); w.EndArray(); }
                if (e.CloudParent != null) w.Name("cloudParent").Value(e.CloudParent);
                // (wave 9, gmaxfb3; additive) gfbgpokecfg field 9: the cloud's locator, its rise (metres) and scale
                if (!string.IsNullOrEmpty(e.CloudLocatorName)) w.Name("cloudLocator").Value(e.CloudLocatorName).Name("cloudRise").Value(Math.Round(e.CloudRise, 4)).Name("cloudScale").Value(Math.Round(e.CloudScale, 4));
                w.EndObject();
            }
            w.EndArray();
            // (wave 7, gmaxmotion; additive: older readers ignore them) battle/data_table/poke_data.prmb's two motion tables:
            // which attack motion command 23 picks and when it hits (Motions). SWSH_MOTIONS=0 leaves them out.
            if (Environment.GetEnvironmentVariable("SWSH_MOTIONS") != "0")
            {
                List<MotionRow> rows = null;
                try { rows = Motions(game); } catch (Exception) { rows = null; }
                if (rows != null && rows.Count > 0)
                {
                    w.Name("motions").BeginArray();
                    foreach (var r in rows)
                    {
                        w.BeginObject().Name("species").Value(r.Species).Name("form").Value(r.Form).Name("sex").Value(r.Sex).Name("gType").Value(r.GType);
                        if (r.Types != null) { w.Name("types").BeginArray(); foreach (var v in r.Types) w.Value(v); w.EndArray(); w.Name("spMove").Value(r.SpMove).Name("spType").Value(r.SpType); }
                        if (r.Timing != null) { w.Name("timing").BeginArray(); foreach (var v in r.Timing) w.Value(v); w.EndArray(); }
                        w.EndObject();
                    }
                    w.EndArray();
                }
            }
            void Vec(float x, float y, float z) => w.BeginArray().Value(Math.Round(x, 4)).Value(Math.Round(y, 4)).Value(Math.Round(z, 4)).EndArray();
            w.Name("layouts").BeginArray();
            for (int layout = 0; layout < 2; layout++)
            {
                int slots = stage.Slots(layout);
                w.BeginObject().Name("pokemon").BeginArray();
                for (int s = 0; s < slots; s++)
                {
                    w.BeginArray();
                    for (int c = 0; c < 6; c++) { var p = stage.Pokemon(layout, s, c); Vec(p.X, p.Y, p.Z); }
                    w.EndArray();
                }
                w.EndArray().Name("facing").BeginArray();
                for (int s = 0; s < slots; s++) w.Value(stage.Pokemon(layout, s, 0).Facing);
                w.EndArray().Name("trainers").BeginArray();
                for (int s = 0; s < slots; s++) { var p = stage.Trainer(layout, s); Vec(p.X, p.Y, p.Z); }
                w.EndArray().Name("trainerFacing").BeginArray();
                for (int s = 0; s < slots; s++) w.Value(stage.Trainer(layout, s).Facing);
                w.EndArray().Name("cameras").BeginArray();
                for (int a = 0; a < 6; a++)
                {
                    w.BeginArray();
                    for (int b = 0; b < 6; b++)
                    {
                        var cam = stage.WaitCamera(layout, a, b);
                        w.BeginObject().Name("eye"); Vec(cam.Eye[0], cam.Eye[1], cam.Eye[2]);
                        w.Name("look"); Vec(cam.Look[0], cam.Look[1], cam.Look[2]);
                        w.Name("fov").Value(Math.Round(cam.Fov, 3)).EndObject();
                    }
                    w.EndArray();
                }
                w.EndArray().EndObject();
            }
            w.EndArray().EndObject();
            return w.ToString();
        }
    }
}
