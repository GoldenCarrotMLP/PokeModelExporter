using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace PokeModelExporter.Formats
{
    // What a translated fragment program (NvToHlsl's output) does with each texture it samples, read from its data flow:
    // each register lane carries the set of things its value came from (the textures' reads, the interpolated inputs, the
    // uniform blocks), and a few marks on the textures' parts (added to or compared with something else). From that:
    //   distort K   this texture's UVs are the inputs bent by texture K's value (a flow / noise map)
    //   ramp K      this texture is looked up at texture K's value (a colour strip by brightness)
    //   erode       its value is offset by a varying or a uniform (a threshold) on the way to the alpha or a discard: the
    //               mask eats the shape away (dissolve)
    //   mask        it reaches the alpha (or a discard) by products only
    //   colour      it reaches the colour
    //   unused      read, but nothing it gives reaches the output
    // The browser's fallback (PokeSim's MoveFx.shader) draws the plain cases; the roles say which emitters it can't yet.
    // A report: no output depends on it unless a caller writes the roles out.
    public static class SvTextureRoles
    {
        [Flags]
        enum Mark { None = 0, Offset = 1, Compared = 2, Cut = 4 }

        sealed class Taint
        {
            public readonly Dictionary<string, Mark> Of = new Dictionary<string, Mark>();
            public static Taint Union(IEnumerable<Taint> parts)
            {
                var t = new Taint();
                foreach (var p in parts)
                    if (p != null)
                        foreach (var kv in p.Of) t.Of[kv.Key] = t.Of.TryGetValue(kv.Key, out var m) ? m | kv.Value : kv.Value;
                return t;
            }
            public bool Has(Func<string, bool> f) => Of.Keys.Any(f);
        }

        public sealed class Roles
        {
            public SortedDictionary<int, SortedSet<string>> BySlot = new SortedDictionary<int, SortedSet<string>>();
            // slots 0-2 are the emitter's textures, 3 the scene behind (refraction), 4 the depth buffer (soft edges), the rest the system's
            public static string SlotName(int slot) => slot == 3 ? "scene" : slot == 4 ? "depth" : "t" + slot;
            public override string ToString() => string.Join(" ", BySlot.Select(kv => $"{SlotName(kv.Key)}:{(kv.Value.Count == 0 ? "unused" : string.Join("+", kv.Value))}"));
            void Add(int slot, string role) { if (!BySlot.TryGetValue(slot, out var s)) BySlot[slot] = s = new SortedSet<string>(); if (role != null) s.Add(role); }
            internal void Sampled(int slot) => Add(slot, null);
            internal void Role(int slot, string role) => Add(slot, role);
        }

        static readonly Regex LaneRe = new Regex(@"\b(R\d+|ocol|cc|HC|RC|T|oposb)\.([xyzw])\b");
        static readonly Regex InputRe = new Regex(@"\bfin\[\d+\]|\bfpos\b|\bfacing\b");
        static readonly Regex UniformRe = new Regex(@"\bSvLdc\b|LocalBits\[");
        static readonly Regex VarRe = new Regex(@"\b(?:float|int|uint)\s+v([xyzw])\s*=\s*(.*?);(?=\s*(?:float |int |uint |[A-Za-z_][\w\[\]]*\.[xyzw]\s*=|if |cc\.|\}|$))");
        static readonly Regex SampleRe = new Regex(@"float4 s = Sv(Sample|SampleLod|Fetch|Lod)(\d+)\(()");
        static readonly Regex StoreRe = new Regex(@"\b(R\d+|ocol|cc|HC|RC|T|oposb)\.([xyzw])\s*=\s*([^;]*);");
        static readonly Regex CondLaneRe = new Regex(@"^if\s*\((.*)\)\s*$");

        // The fragment function of a translated shader (.shader text or NvToHlsl's code): "float4 <name>(uint4 fin[16]...".
        public static string FragmentFunction(string text)
        {
            int at = text.IndexOf("(uint4 fin[16]", StringComparison.Ordinal);
            if (at < 0) return null;
            int start = text.LastIndexOf('\n', at) + 1;
            int end = text.IndexOf("return asfloat(ocol);", at, StringComparison.Ordinal);
            return end < 0 ? null : text.Substring(start, end - start);
        }

        public static Roles Analyse(string fragment, System.IO.TextWriter trace = null)
        {
            var roles = new Roles();
            var lanes = new Dictionary<string, Taint>();
            var conditions = new Stack<Taint>();
            Taint pendingCondition = null;
            var kills = new List<Taint>();
            Taint Lane(string name) => lanes.TryGetValue(name, out var t) ? t : null;

            Taint Expr(string e, Dictionary<string, Taint> vars, Taint sample)
            {
                var parts = new List<Taint>();
                foreach (Match m in LaneRe.Matches(e)) parts.Add(Lane(m.Groups[1].Value + "." + m.Groups[2].Value));
                if (InputRe.IsMatch(e)) { var t = new Taint(); t.Of["in"] = Mark.None; parts.Add(t); }
                if (UniformRe.IsMatch(e)) { var t = new Taint(); t.Of["k"] = Mark.None; parts.Add(t); }
                if (sample != null && Regex.IsMatch(e, @"\bs\.[xyzw]\b")) parts.Add(sample);
                if (vars != null) foreach (Match m in Regex.Matches(e, @"\bv([xyzw])\b")) if (vars.TryGetValue(m.Groups[1].Value, out var vt)) parts.Add(vt);
                var r = Taint.Union(parts);
                bool tex = r.Has(k => k[0] == 't'), other = r.Has(k => k == "in" || k == "k");
                bool additive = Regex.IsMatch(e, @"\+|\bmad\(|\(-|[^e]-");
                bool compared = Regex.IsMatch(e, @"[<>]=?|==|!=") && e.Contains("?");
                bool cut = e.Contains("floor(");
                if (tex && (additive && other || compared || cut))
                    foreach (var k in r.Of.Keys.Where(k => k[0] == 't').ToList())
                        r.Of[k] |= (additive && other ? Mark.Offset : 0) | (compared ? Mark.Compared : 0) | (cut && (r.Of[k] & Mark.Offset) != 0 ? Mark.Cut : 0);
                return r;
            }

            foreach (var raw in fragment.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line == "{") { conditions.Push(pendingCondition); pendingCondition = null; continue; }
                if (line == "}") { if (conditions.Count > 0) conditions.Pop(); continue; }
                if (line == "else") continue;
                var cm = CondLaneRe.Match(line);
                if (cm.Success) { pendingCondition = Expr(cm.Groups[1].Value, null, null); continue; }
                if (line.StartsWith("[loop]", StringComparison.Ordinal)) { pendingCondition = null; continue; }
                if (line.Contains("discard"))
                {
                    var t = Taint.Union(conditions.Concat(new[] { pendingCondition }));
                    var m = Regex.Match(line, @"if\s*\((.*?)\)\s*discard");
                    if (m.Success) t = Taint.Union(new[] { t, Expr(m.Groups[1].Value, null, null) });
                    kills.Add(t);
                    continue;
                }
                if (!line.StartsWith("{", StringComparison.Ordinal)) continue;

                Taint sample = null;
                var sm = SampleRe.Match(line);
                if (sm.Success)
                {
                    int slot = int.Parse(sm.Groups[2].Value);
                    roles.Sampled(slot);
                    // the call's arguments: up to its closing parenthesis
                    int open = sm.Groups[3].Index, depth = 1, end = open;
                    for (; end < line.Length && depth > 0; end++) { if (line[end] == '(') depth++; else if (line[end] == ')') depth--; }
                    var coord = Expr(line.Substring(open, end - 1 - open), null, null);
                    foreach (var k in coord.Of.Keys.Where(k => k[0] == 't'))
                    {
                        int from = int.Parse(k.Substring(1));
                        if (from == slot) continue;
                        bool bends = coord.Of.ContainsKey("in");
                        roles.Role(slot, (bends ? "distort-" : "ramp-") + Roles.SlotName(from));
                        roles.Role(from, (bends ? "bends-" : "indexes-") + Roles.SlotName(slot));
                    }
                    sample = new Taint();
                    sample.Of["t" + slot] = Mark.None;
                }
                var vars = new Dictionary<string, Taint>();
                foreach (Match vm in VarRe.Matches(line)) vars[vm.Groups[1].Value] = Expr(vm.Groups[2].Value, vars, sample);
                // the block's stores (an "if (cond) { store }" keeps what the lane held as well)
                var outer = Taint.Union(conditions);
                foreach (Match st in StoreRe.Matches(line))
                {
                    string lane = st.Groups[1].Value + "." + st.Groups[2].Value;
                    var value = Expr(st.Groups[3].Value, vars, sample);
                    bool conditional = Regex.IsMatch(line.Substring(0, st.Index), @"if \([^)]*\)\s*\{\s*$");
                    // control dependence: inside an if, the value carries the condition's sources (how erosion with a
                    // branch shows up); a conditional store keeps the old value too
                    var parts = new List<Taint> { value };
                    if (outer.Of.Count > 0) parts.Add(outer);
                    if (conditional || conditions.Any(c => c != null)) parts.Add(Lane(lane));
                    lanes[lane] = Taint.Union(parts);
                    trace?.WriteLine($"{lane} <- {string.Join(",", lanes[lane].Of.Select(kv => kv.Key + (kv.Value != 0 ? "(" + kv.Value + ")" : "")))}");
                }
            }

            var alpha = Taint.Union(new[] { Lane("ocol.w") }.Concat(kills));
            var colour = Taint.Union(new[] { Lane("ocol.x"), Lane("ocol.y"), Lane("ocol.z") });
            foreach (var slot in roles.BySlot.Keys.ToList())
            {
                string k = "t" + slot;
                if (alpha.Of.TryGetValue(k, out var a))
                    roles.Role(slot, slot == 4 ? "soft" : (a & Mark.Cut) != 0 ? "cut" : (a & Mark.Offset) != 0 ? "erode" : "mask");
                if (colour.Of.ContainsKey(k)) roles.Role(slot, "colour");
            }
            return roles;
        }
    }
}
