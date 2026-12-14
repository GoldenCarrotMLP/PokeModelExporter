using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Scarlet
{
    // A field room as its scene places it (world/scene/parts/field/room/<room>_/<room>_0.trscn, e.g. a_pl11: the
    // Pokemon League's Elite Four room): every model a scene object draws, with its transform, and the scene's named
    // points (event positions, map-change points, NPC spots), following the scene's sub-scenes. Read with our own walk
    // of the FlatBuffers (no published schema; the same layout as SvSceneObjects' .trsot):
    //   scene    { name, layer, _, _, entries: [Entry], ... }        Entry { type, payload: [ubyte] (nested), children: [Entry] }
    //   trinity_SceneObject    { name, srt { scale: vec3, rotation: vec3 (radians), translation: vec3 } }
    //   trinity_ObjectTemplate { name, template, .trsot path, _, kind ("trinity_SceneObject" | "trinity_ScenePoint"),
    //                            instance: [ubyte] (the kind's payload: its name and transform / position) }
    //                            children = the template's own entries (its model / animation / script components)
    //   trinity_ScenePoint     { name, position: vec3 }          trinity_ModelComponent { .trmdl path, ... }
    //   SubScene               { path relative to the scene's folder, "<name>.trscn" = the file "<name>_0.trscn" }
    // Transforms compose parent x child (scale, then rotation as yaw (y) / pitch (x) / roll (z), then translation; only
    // y rotations are seen in a_pl11, so the axis order isn't proven). Coordinates are the game's (metres, +y up,
    // right-handed; glTF's: a GLB of the model drops in at the same numbers).
    public static class SvRoom
    {
        public const int Version = 1; // bump when the JSON changes

        public sealed class Part
        {
            public string Name, Model; // the scene object's name, the model's archive path
            public Matrix4x4 World;    // row-vector convention (System.Numerics): v * World
        }

        public sealed class Point
        {
            public string Name, Template, Scene; // the point's name, its template (event_pos_event_base...), the scene file it is in
            public Vector3 Position;
            public float Yaw;                    // radians round +y (scene objects; 0 for bare points)
        }

        public sealed class Scene
        {
            public string Room;
            public readonly List<Part> Parts = new List<Part>();
            public readonly List<Point> Points = new List<Point>();
            public readonly List<string> Files = new List<string>();   // the scene files read
            public readonly List<string> Missing = new List<string>(); // sub-scenes that aren't in the archive
        }

        public static string ScenePath(string room) => $"world/scene/parts/field/room/{room}_/{room}_0.trscn";

        // events: also the room's scenario sub-scenes (the story's event scenes: champ_0240's battle start point, the
        // Elite Four's spots), which the room scene lists but the game loads by story progress.
        public static Scene Read(Func<string, byte[]> readArchive, string room, bool events = true)
        {
            var scene = new Scene { Room = room };
            Visit(readArchive, ScenePath(room), Matrix4x4.Identity, scene, events, 0);
            return scene;
        }

        // (stages5) Any scene by its archive path (Legends Z-A's world/ik_scene/... battle areas: the same scene layout).
        public static Scene ReadPath(Func<string, byte[]> readArchive, string path, bool events = true)
        {
            var scene = new Scene { Room = path.Substring(path.LastIndexOf('/') + 1) };
            Visit(readArchive, path, Matrix4x4.Identity, scene, events, 0);
            return scene;
        }

        static void Visit(Func<string, byte[]> read, string path, Matrix4x4 parent, Scene scene, bool events, int depth)
        {
            if (depth > 12 || scene.Files.Contains(path)) return;
            var data = read(path);
            if (data == null) { scene.Missing.Add(path); return; }
            scene.Files.Add(path);
            string folder = path.Substring(0, path.LastIndexOf('/') + 1);
            var entries = FbTable.Root(data).Vector(4);
            for (int i = 0; i < entries.Length; i++) Entry(read, entries.Table(i), parent, scene, folder, path, events, depth);
        }

        static void Entry(Func<string, byte[]> read, FbTable entry, Matrix4x4 parent, Scene scene, string folder, string file, bool events, int depth)
        {
            string type = entry.String(0);
            var payload = Payload(entry.Vector(1));
            var world = parent;
            switch (type)
            {
                case "SubScene":
                {
                    string rel = payload.IsNull ? null : payload.String(0);
                    if (rel == null) return;
                    if (!events && rel.Contains("/event_scenario/")) return;
                    string sub = Resolve(folder, rel);
                    // "<name>.trscn" / "<name>.trsog" names the scene; its file is "<name>_0.<ext>" (two layers, _0 / _1, alike in a_pl11)
                    int dot = sub.LastIndexOf('.');
                    if (dot > 0 && read(sub) == null) sub = sub.Substring(0, dot) + "_0" + sub.Substring(dot);
                    Visit(read, sub, parent, scene, events, depth + 1);
                    return;
                }
                case "trinity_SceneObject":
                {
                    if (payload.IsNull) break;
                    world = Srt(payload.Table(1)) * parent;
                    break;
                }
                case "trinity_ObjectTemplate":
                {
                    if (payload.IsNull) break;
                    string kind = payload.String(4);
                    var instance = Payload(payload.Vector(5));
                    if (kind == "trinity_SceneObject" && !instance.IsNull) world = Srt(instance.Table(1)) * parent;
                    else if (kind == "trinity_ScenePoint" && !instance.IsNull && instance.InlineStruct(1) is int at && at != 0)
                        world = Matrix4x4.CreateTranslation(Vec3(instance.Buffer, at)) * parent;
                    string name = payload.String(0);
                    // Event templates (positions, map-change points, NPCs) are the room's named points.
                    string template = payload.String(1);
                    if (name != null && (kind == "trinity_ScenePoint" || name.StartsWith("pos_", StringComparison.Ordinal) || name.StartsWith("event_npc", StringComparison.Ordinal)
                        || name.StartsWith("stopper", StringComparison.Ordinal)))
                        scene.Points.Add(new Point { Name = name, Template = template, Scene = file, Position = world.Translation, Yaw = Yaw(world) });
                    break;
                }
                case "trinity_ScenePoint":
                {
                    // Bare points inside templates ("event_start_safety_point", "lookat"...) are the template's own: not listed.
                    if (payload.IsNull) return;
                    int at = payload.InlineStruct(1);
                    if (at != 0) world = Matrix4x4.CreateTranslation(Vec3(payload.Buffer, at)) * parent;
                    break;
                }
                case "trinity_ModelComponent":
                {
                    string model = payload.IsNull ? null : payload.String(0);
                    if (model != null && model.EndsWith(".trmdl", StringComparison.OrdinalIgnoreCase))
                        scene.Parts.Add(new Part { Name = model.Substring(model.LastIndexOf('/') + 1), Model = model, World = parent });
                    return;
                }
            }
            var children = entry.Vector(2);
            for (int i = 0; i < children.Length; i++) Entry(read, children.Table(i), world, scene, folder, file, events, depth);
        }

        static Matrix4x4 Srt(FbTable srt)
        {
            if (srt.IsNull) return Matrix4x4.Identity;
            var buf = srt.Buffer;
            int s = srt.InlineStruct(0), r = srt.InlineStruct(1), t = srt.InlineStruct(2);
            var scale = s != 0 ? Vec3(buf, s) : Vector3.One;
            var rot = r != 0 ? Vec3(buf, r) : Vector3.Zero;
            var pos = t != 0 ? Vec3(buf, t) : Vector3.Zero;
            return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromYawPitchRoll(rot.Y, rot.X, rot.Z) * Matrix4x4.CreateTranslation(pos);
        }

        static float Yaw(Matrix4x4 m) => MathF.Atan2(m.M31, m.M33); // the +z axis's heading (row 3 = where local +z points)

        static Vector3 Vec3(byte[] b, int at) => new Vector3(BitConverter.ToSingle(b, at), BitConverter.ToSingle(b, at + 4), BitConverter.ToSingle(b, at + 8));

        static FbTable Payload(FbVector bytes)
        {
            if (bytes.IsNull || bytes.Length < 8) return default;
            var segment = bytes.Bytes();
            var copy = new byte[segment.Count];
            Array.Copy(segment.Array, segment.Offset, copy, 0, segment.Count);
            return FbTable.Root(copy);
        }

        static string Resolve(string folder, string rel)
        {
            var parts = new List<string>(folder.TrimEnd('/').Split('/'));
            foreach (var p in rel.Split('/'))
            {
                if (p == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                else if (p != "." && p.Length > 0) parts.Add(p);
            }
            return string.Join("/", parts);
        }

        // The room as PokeSim's room JSON: {"room", "version", "parts": [{"name", "model", "glb", "matrix": 16 floats,
        // row-vector convention, game coordinates}], "points": [{"name", "template", "scene", "position", "yaw"}],
        // "courts": [{"material", "min", "max"}] (battle courts: the room model's materials named "court", with their bounds),
        // "files", "missing"}. glb(model path) names each part's converted file.
        public static string ToJson(Scene scene, Func<string, string> glb, List<(string material, Vector3 min, Vector3 max, int triangles)> modelParts)
        {
            var inv = CultureInfo.InvariantCulture;
            string F(float v) => v.ToString("0.#####", inv);
            string V(Vector3 v) => $"[{F(v.X)}, {F(v.Y)}, {F(v.Z)}]";
            string S(string s) => s == null ? "null" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            var sb = new StringBuilder();
            sb.Append("{\n \"room\": ").Append(S(scene.Room)).Append(",\n \"version\": ").Append(Version).Append(",\n \"parts\": [");
            for (int i = 0; i < scene.Parts.Count; i++)
            {
                var p = scene.Parts[i];
                var m = p.World;
                sb.Append(i == 0 ? "\n" : ",\n").Append("  {\"name\": ").Append(S(p.Name)).Append(", \"model\": ").Append(S(p.Model)).Append(", \"glb\": ").Append(S(glb(p.Model)))
                  .Append(", \"matrix\": [")
                  .Append(string.Join(", ", new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }.Select(F)))
                  .Append("]}");
            }
            sb.Append("\n ],\n \"points\": [");
            for (int i = 0; i < scene.Points.Count; i++)
            {
                var p = scene.Points[i];
                sb.Append(i == 0 ? "\n" : ",\n").Append("  {\"name\": ").Append(S(p.Name)).Append(", \"template\": ").Append(S(p.Template)).Append(", \"scene\": ").Append(S(p.Scene))
                  .Append(", \"position\": ").Append(V(p.Position)).Append(", \"yaw\": ").Append(F(p.Yaw)).Append('}');
            }
            sb.Append("\n ],\n \"courts\": [");
            int c = 0;
            if (modelParts != null)
            {
                // One box per court material (all its lumps), the court's middle = the box's middle.
                var boxes = new Dictionary<string, (Vector3 lo, Vector3 hi)>();
                foreach (var (material, lo, hi, _) in modelParts)
                {
                    if (material.IndexOf("court", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    boxes[material] = boxes.TryGetValue(material, out var b) ? (Vector3.Min(b.lo, lo), Vector3.Max(b.hi, hi)) : (lo, hi);
                }
                foreach (var kv in boxes)
                    sb.Append(c++ == 0 ? "\n" : ",\n").Append("  {\"material\": ").Append(S(kv.Key)).Append(", \"min\": ").Append(V(kv.Value.lo)).Append(", \"max\": ").Append(V(kv.Value.hi)).Append('}');
            }
            sb.Append("\n ],\n \"files\": [").Append(string.Join(", ", scene.Files.Select(S))).Append("],\n \"missing\": [").Append(string.Join(", ", scene.Missing.Select(S))).Append("]\n}\n");
            return sb.ToString();
        }
    }
}
