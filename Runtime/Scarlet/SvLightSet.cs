using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Scarlet
{
    // A Scarlet/Violet light set (env/<kind>/<name>/<name>.trlgt: master, fel_* field sets, offset/* weather deltas, spl_*
    // special sets), read from the FlatBuffers without a schema (our own walk; layout found on fel_interior / master /
    // spl_07 / weather_inside_cloudy, 2026-11-23):
    //   root { 1: [Group] }
    //   Group { 0: name ("Global", "Sky", "Fog", "ProbeMain", "GILightCommon", "DirectionalMain", "Ambient", "ShadowTransform",
    //           "dir_0".."dir_7", "rim_0".."rim_7", "RefSpecular"), 1: type ("Global", "Directional", "Selectable", "Rim",
    //           "Probe"...), 2: Transform { 0: scale xyz, 1: rotation xyz (radians), 2: translation xyz } (inline structs),
    //           3: [Float], 4: [Color], 5: [String] }
    //   Float { 0: name, 1: value, 2: Curve { 0: [Key] } }           (a parameter left at 0 has no field 1)
    //   Color { 0: name, 1: rgba (inline), 2: { 0..3: Curve } }       (a curve per channel)
    //   Key   { 0: hour (0..24), 1: value, 2: tangent in, 3: tangent out, 4: interpolation (1, 2, 4 seen) }
    //   String { 0: name, 1: value } (the probes' textures, relative to the set's folder)
    // Curves run over the game's clock (hours); a parameter with a curve takes the curve's value at the hour, else its value.
    // Offset sets (env/offset/...) hold deltas added to the sets under them (weather_inside_cloudy: LightMapIntensity -0.25).
    public sealed class SvLightSet
    {
        public const int Version = 1;

        public sealed class Key { public float Hour, Value, In, Out; public int Mode; }
        public sealed class Param
        {
            public string Name;
            public float[] Value;   // 1 (float) or 4 (colour) channels
            public Key[][] Curves;  // per channel; null or empty = constant
        }
        public sealed class Group
        {
            public string Name, Type;
            public float[] Scale, Rotation, Translation; // null when the group has no transform
            public readonly List<Param> Floats = new List<Param>(), Colors = new List<Param>();
            public readonly Dictionary<string, string> Strings = new Dictionary<string, string>();
        }

        public string Path;
        public readonly List<Group> Groups = new List<Group>();

        public static SvLightSet Read(byte[] file, string path = null)
        {
            var set = new SvLightSet { Path = path };
            var root = FbTable.Root(file);
            var groups = root.Vector(1);
            for (int g = 0; g < groups.Length; g++)
            {
                var t = groups.Table(g);
                var group = new Group { Name = t.String(0), Type = t.String(1) };
                if (t.Has(2))
                {
                    var tr = t.Table(2);
                    group.Scale = Vec(tr, 0, 3); group.Rotation = Vec(tr, 1, 3); group.Translation = Vec(tr, 2, 3);
                }
                var floats = t.Vector(3);
                for (int i = 0; i < floats.Length; i++)
                {
                    var f = floats.Table(i);
                    var p = new Param { Name = f.String(0), Value = new[] { f.F32(1) } };
                    if (f.Has(2)) p.Curves = new[] { Keys(f.Table(2)) };
                    group.Floats.Add(p);
                }
                var colors = t.Vector(4);
                for (int i = 0; i < colors.Length; i++)
                {
                    var c = colors.Table(i);
                    var p = new Param { Name = c.String(0), Value = Vec(c, 1, 4) ?? new float[4] };
                    if (c.Has(2))
                    {
                        var ch = c.Table(2);
                        p.Curves = new Key[4][];
                        for (int k = 0; k < 4; k++) p.Curves[k] = ch.Has(k) ? Keys(ch.Table(k)) : new Key[0];
                    }
                    group.Colors.Add(p);
                }
                var strings = t.Vector(5);
                for (int i = 0; i < strings.Length; i++)
                {
                    var s = strings.Table(i);
                    string name = s.String(0);
                    if (name != null) group.Strings[name] = s.String(1);
                }
                set.Groups.Add(group);
            }
            return set;
        }

        static float[] Vec(FbTable t, int field, int n)
        {
            int p = t.InlineStruct(field);
            if (p == 0) return null;
            var v = new float[n];
            for (int i = 0; i < n; i++) v[i] = BitConverter.ToSingle(t.Buffer, p + 4 * i);
            return v;
        }

        static Key[] Keys(FbTable curve)
        {
            var keys = curve.Vector(0);
            var r = new Key[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                var k = keys.Table(i);
                r[i] = new Key { Hour = k.F32(0), Value = k.F32(1), In = k.F32(2), Out = k.F32(3), Mode = k.I32(4) };
            }
            return r;
        }

        public Group Find(string name) => Groups.Find(g => g.Name == name);

        // A curve's value at an hour: cubic Hermite between keys (tangents per hour), held flat outside them. Mode 1 is
        // read as a hold (step) when its tangents are 0 and linear-to-the-next otherwise is not assumed: the game's own
        // evaluation isn't read yet, so this is the plain Hermite (research: compare with a GPU capture's uniforms).
        public static float At(Key[] keys, float hour, float fallback)
        {
            if (keys == null || keys.Length == 0) return fallback;
            if (hour <= keys[0].Hour) return keys[0].Value;
            for (int i = 0; i + 1 < keys.Length; i++)
            {
                var a = keys[i]; var b = keys[i + 1];
                if (hour > b.Hour) continue;
                float d = b.Hour - a.Hour;
                if (d <= 0) return b.Value;
                float s = (hour - a.Hour) / d, s2 = s * s, s3 = s2 * s;
                return (2 * s3 - 3 * s2 + 1) * a.Value + (s3 - 2 * s2 + s) * a.Out * d + (-2 * s3 + 3 * s2) * b.Value + (s3 - s2) * b.In * d;
            }
            return keys[keys.Length - 1].Value;
        }

        public string ToJson()
        {
            var j = new StringBuilder();
            j.Append("{\"path\":").Append(Str(Path)).Append(",\"groups\":[");
            for (int g = 0; g < Groups.Count; g++)
            {
                var grp = Groups[g];
                if (g > 0) j.Append(',');
                j.Append("{\"name\":").Append(Str(grp.Name)).Append(",\"type\":").Append(Str(grp.Type));
                if (grp.Rotation != null) j.Append(",\"scale\":").Append(Arr(grp.Scale)).Append(",\"rotation\":").Append(Arr(grp.Rotation)).Append(",\"translation\":").Append(Arr(grp.Translation));
                j.Append(",\"floats\":{"); Params(j, grp.Floats); j.Append('}');
                j.Append(",\"colors\":{"); Params(j, grp.Colors); j.Append('}');
                j.Append(",\"strings\":{");
                bool first = true;
                foreach (var kv in grp.Strings) { if (!first) j.Append(','); first = false; j.Append(Str(kv.Key)).Append(':').Append(Str(kv.Value)); }
                j.Append("}}");
            }
            j.Append("]}");
            return j.ToString();
        }

        static void Params(StringBuilder j, List<Param> ps)
        {
            for (int i = 0; i < ps.Count; i++)
            {
                var p = ps[i];
                if (i > 0) j.Append(',');
                j.Append(Str(p.Name)).Append(":{\"value\":").Append(Arr(p.Value));
                if (p.Curves != null)
                {
                    j.Append(",\"curves\":[");
                    for (int c = 0; c < p.Curves.Length; c++)
                    {
                        if (c > 0) j.Append(',');
                        j.Append('[');
                        for (int k = 0; k < p.Curves[c].Length; k++)
                        {
                            var key = p.Curves[c][k];
                            if (k > 0) j.Append(',');
                            j.Append('[').Append(F(key.Hour)).Append(',').Append(F(key.Value)).Append(',').Append(F(key.In)).Append(',').Append(F(key.Out)).Append(',').Append(key.Mode).Append(']');
                        }
                        j.Append(']');
                    }
                    j.Append(']');
                }
                j.Append('}');
            }
        }

        static string Arr(float[] v)
        {
            if (v == null) return "null";
            var s = new string[v.Length];
            for (int i = 0; i < v.Length; i++) s[i] = F(v[i]);
            return "[" + string.Join(",", s) + "]";
        }
        static string F(float v) => float.IsNaN(v) || float.IsInfinity(v) ? "0" : v.ToString("R", CultureInfo.InvariantCulture);
        static string Str(string s) => s == null ? "null" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
