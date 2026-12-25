using System;
using System.Collections.Generic;
using System.Numerics;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Scarlet
{
    // A move's scene objects (effect/battle_ew/ew<move>/ew<move>_0.trsot): which particle file each object a
    // timeline names ("hit", "beam"...) plays. No published schema; layout found by walking the FlatBuffer:
    //   root { name, _, _, _, entries: [Entry] }   Entry { type, payload: [ubyte] (nested FlatBuffer), children: [Entry] }
    //   trinity_SceneObject payload { name, transform... } ; trinity_ParticleComponent payload { ptcl path, _, _, name, "global" }
    // The root entry is the move's own object; its children are the named objects, whose children are components.
    public static class SvSceneObjects
    {
        // Object name -> particle files (in the order listed).
        public static Dictionary<string, List<string>> Read(byte[] data)
        {
            var result = new Dictionary<string, List<string>>();
            var entries = FbTable.Root(data).Vector(4);
            for (int i = 0; i < entries.Length; i++) Visit(entries.Table(i), result);
            return result;
        }

        static void Visit(FbTable entry, Dictionary<string, List<string>> result)
        {
            var children = entry.Vector(2);
            if (entry.String(0) == "trinity_SceneObject")
            {
                var payload = Payload(entry);
                string name = payload.IsNull ? null : payload.String(0);
                for (int i = 0; i < children.Length; i++)
                {
                    var child = children.Table(i);
                    // Scarlet/Violet's particle component; Legends Z-A calls it ManagedParticle (same payload: the .ptcl path first).
                    if (child.String(0) != "trinity_ParticleComponent" && child.String(0) != "ManagedParticle") continue;
                    var component = Payload(child);
                    string path = component.IsNull ? null : component.String(0);
                    if (name == null || path == null) continue;
                    if (!result.TryGetValue(name, out var list)) result[name] = list = new List<string>();
                    list.Add(path);
                }
            }
            for (int i = 0; i < children.Length; i++)
            {
                var child = children.Table(i);
                if (child.String(0) == "trinity_SceneObject") Visit(child, result);
            }
        }

        // Object name -> its 3D model (trinity_ModelComponent: an effect model such as Bind's rings, .trmdl path).
        public static Dictionary<string, string> Models(byte[] data)
        {
            var result = new Dictionary<string, string>();
            void Walk(FbTable entry)
            {
                var children = entry.Vector(2);
                if (entry.String(0) == "trinity_SceneObject")
                {
                    var payload = Payload(entry);
                    string name = payload.IsNull ? null : payload.String(0);
                    for (int i = 0; i < children.Length; i++)
                    {
                        var child = children.Table(i);
                        if (child.String(0) != "trinity_ModelComponent") continue;
                        var component = Payload(child);
                        string path = component.IsNull ? null : component.String(0);
                        if (name != null && path != null && !result.ContainsKey(name)) result[name] = path;
                    }
                }
                for (int i = 0; i < children.Length; i++)
                    if (children.Table(i).String(0) == "trinity_SceneObject") Walk(children.Table(i));
            }
            var entries = FbTable.Root(data).Vector(4);
            for (int i = 0; i < entries.Length; i++) Walk(entries.Table(i));
            return result;
        }

        // Object name -> its own scale (x, y, z): a trinity_SceneObject's payload field 1 is its transform, a table whose field 0
        // is the scale as an inline vec3 [found on Ogerpon's Tera mask: effect/battle_ej/ej_11_mask/ej_11_mask_0.trsot's
        // "crown11" holds (0.7, 0.7, 0.7), and Violet draws that model and its particles at 0.7 of the Pokemon's scale, GPU
        // capture 2026-12-21]. Only the objects that have one other than (1, 1, 1).
        public static Dictionary<string, (float X, float Y, float Z)> Scales(byte[] data)
        {
            var result = new Dictionary<string, (float, float, float)>();
            void Walk(FbTable entry)
            {
                var children = entry.Vector(2);
                if (entry.String(0) == "trinity_SceneObject")
                {
                    var payload = Payload(entry);
                    string name = payload.IsNull ? null : payload.String(0);
                    var transform = payload.IsNull ? default : payload.Table(1);
                    int at = transform.IsNull ? 0 : transform.InlineStruct(0);
                    if (name != null && at != 0 && at + 12 <= transform.Buffer.Length)
                    {
                        float x = BitConverter.ToSingle(transform.Buffer, at), y = BitConverter.ToSingle(transform.Buffer, at + 4), z = BitConverter.ToSingle(transform.Buffer, at + 8);
                        if ((x != 1 || y != 1 || z != 1) && x > 0 && y > 0 && z > 0 && !result.ContainsKey(name)) result[name] = (x, y, z);
                    }
                }
                for (int i = 0; i < children.Length; i++) Walk(children.Table(i));
            }
            var entries = FbTable.Root(data).Vector(4);
            for (int i = 0; i < entries.Length; i++) Walk(entries.Table(i));
            return result;
        }

        // An object inside another one (not the scene itself): on that one, or on its model's bone (payload field 4), with its own scale, turn
        // (radians) and place there [ej_transform_start_0.trsot: "Tball_core" in "Tball" on "jewelparts", 0.14 of its size, turned (0, 90, 90),
        // 1 cm down; Violet's Orb shines from inside, ours had that light in the middle of the field, seven times the size].
        public sealed class Nested
        {
            public string In, Node;
            public Vector3 Scale = Vector3.One, Turn, At;
        }

        public static Dictionary<string, Nested> NestedObjects(byte[] data)
        {
            var result = new Dictionary<string, Nested>();
            void Walk(FbTable entry, string inside, int depth)
            {
                string name = inside;
                if (entry.String(0) == "trinity_SceneObject" && Payload(entry) is FbTable payload && !payload.IsNull && payload.String(0) is string own)
                {
                    name = own;
                    if (depth > 1 && !result.ContainsKey(own))
                    {
                        var nested = new Nested { In = inside, Node = payload.String(4) };
                        var transform = payload.Table(1);
                        if (Place(transform, 0) is Vector3 scale) nested.Scale = scale;
                        if (Place(transform, 1) is Vector3 turn) nested.Turn = turn;
                        if (Place(transform, 2) is Vector3 at) nested.At = at;
                        result[own] = nested;
                    }
                }
                var children = entry.Vector(2);
                for (int i = 0; i < children.Length; i++) Walk(children.Table(i), name, depth + 1);
            }
            var entries = FbTable.Root(data).Vector(4);
            for (int i = 0; i < entries.Length; i++) Walk(entries.Table(i), null, 0);
            return result;
        }

        static Vector3? Place(FbTable transform, int field)
        {
            int at = transform.IsNull ? 0 : transform.InlineStruct(field);
            if (at == 0 || at + 12 > transform.Buffer.Length) return null;
            return new Vector3(BitConverter.ToSingle(transform.Buffer, at), BitConverter.ToSingle(transform.Buffer, at + 4), BitConverter.ToSingle(transform.Buffer, at + 8));
        }

        // Debug view: every entry as "type: strings in its payload", indented by depth.
        public static List<string> Describe(byte[] data)
        {
            var lines = new List<string>();
            void Walk(FbTable entry, int depth)
            {
                var payload = Payload(entry);
                var fields = new List<string>();
                if (!payload.IsNull)
                    for (int f = 0; f < 12; f++)
                    {
                        string v = null;
                        try { v = payload.String(f); } catch { }
                        if (!string.IsNullOrEmpty(v) && v.Length < 200 && IsText(v)) fields.Add($"{f}={v}");
                    }
                lines.Add(new string(' ', depth * 2) + entry.String(0) + "  " + string.Join("  ", fields));
                var children = entry.Vector(2);
                for (int i = 0; i < children.Length; i++) Walk(children.Table(i), depth + 1);
            }
            var entries = FbTable.Root(data).Vector(4);
            for (int i = 0; i < entries.Length; i++) Walk(entries.Table(i), 0);
            return lines;
        }

        static bool IsText(string s)
        {
            foreach (char c in s) if (c < 32 || c > 126) return false;
            return true;
        }

        static FbTable Payload(FbTable entry)
        {
            var bytes = entry.Vector(1);
            if (bytes.IsNull || bytes.Length < 8) return default;
            var segment = bytes.Bytes();
            var copy = new byte[segment.Count];
            System.Array.Copy(segment.Array, segment.Offset, copy, 0, segment.Count);
            return FbTable.Root(copy);
        }
    }
}
