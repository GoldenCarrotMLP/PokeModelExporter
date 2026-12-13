using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Masters
{
    // Pokemon Masters EX's hair and cloth springs (mtr4 2026-12-13, owner: "Build it from the game's data";
    // Docs/masters-research.md "Format spec" > .deform): an outfit's Models/<actor>.deform (NaDynamicsDeformation, named by its
    // .figure) read into its spring chains and collision shapes, for PokeSim's solver (MastersSprings in the game). Our own
    // reading of the files: an SFF file is a FlexBuffer (FlexBuffer.Read) whose root is [tree, strings]; type names and bone
    // names are indexes into strings.
    //   tree = [2, true, [0, 1, [0], [deformer...], true]]
    //   a deformer = [null, id, type, 1 physical / 0 collider, [1, order (100; colliders -100: they run first), 2, [0, the
    //     collider shapes it collides with (indexes into the collider deformer's list)]], ...]
    //   Deformer_Collider: ..., [[shape, bone], ...]]; a shape = [null, id, "Capsule", 0, [0], [0, [0, end a, end b], radius]],
    //     the ends in the bone's space, metres (Erika's thighs: (0.2, 0, 0) to (-0.15, 0, 0), 0.07). Only 3 of 327 files have one.
    //   Deformer_Physical: ..., [0, [root bone...], true], [2, [particle...], [constraint's numbers...], gravity, damping, flag],
    //     [constraint...], flag]
    //     - the particles: each root bone and the bones below it, chain after chain (n / roots per chain), each
    //       [[[rate, rate / 30, false], 10], limit]: limit 0 on every root (pinned to the animated pose), 100 on most others; rate
    //       6 on the first free bone and 3 on the next on most hair (1.5-60 seen; rate x limit is 600 on most), the second
    //       number always the first over 30 (a per-frame value at 30 fps). The 10 is the same everywhere.
    //     - the constraints: [1, [i, j], 0.1, 1 or 2, four flags] with one entry of numbers each [[x, y, on]]: 1 + (true,
    //       true, true, false) + (0.1, 0.1, true) between a bone and the next on its chain (778 of 1,889), 1 + (false, true,
    //       true, true) + (0, 0, true) between neighbouring chains at the same depth (108), 2 + (false, false, true, false)
    //       between a bone and the one two below it, with (0.3-1.0, that / 30, false) (368), and i = j with (0, 0, false) (635:
    //       numbers zero everywhere).
    //     - gravity (0.7 on most hair; 0-2) and damping (0.1 on most; 0.01-1) per deformer [inferred from the values].
    //   145 Deformer_Physical have no roots (empty); 24 files have no deformer at all.
    // What each number means is inferred from its values and where it sits ([inferred] in the docs): MastersSprings plays them.
    // .animcol is something else: NaModelAnimationBoundingVolume, 12 boxes per animation (culling volumes), no collision.
    public sealed class MastersDynamics
    {
        public sealed class Shape
        {
            public string Bone, Kind;                         // "Capsule"
            public float[] A = new float[3], B = new float[3]; // its ends in the bone's space (metres)
            public float Radius;
        }

        public sealed class Particle
        {
            public string Bone;
            public int Chain, Depth;
            public float Rate, PerFrame, Ten, Limit; // the file's [[[rate, rate/30, flag], 10], limit]
            public bool Flag;
        }

        public sealed class Constraint
        {
            public int I, J, Kind;     // kind: the first number (1 everywhere)
            public float Value, Mode;  // 0.1 everywhere; 1 (along / across chains) or 2 (two apart, and i = j)
            public bool[] Flags = new bool[4];
            public float X, Y;         // its entry in the numbers list
            public bool On;
        }

        public sealed class Deformer
        {
            public int Order, Iterations;
            public readonly List<int> Colliders = new List<int>();
            public readonly List<string[]> Chains = new List<string[]>(); // bone names, root first
            public readonly List<Particle> Particles = new List<Particle>();
            public readonly List<Constraint> Constraints = new List<Constraint>();
            public float Gravity, Damping;
            public bool Flag, Flag2;
        }

        public readonly List<Shape> Shapes = new List<Shape>();
        public readonly List<Deformer> Deformers = new List<Deformer>();
        public readonly List<string> Notes = new List<string>();
        public string File;

        public bool Empty => Deformers.Count == 0;

        // The output's version (part of MastersPeople.Version's meaning; the JSON carries it for the game's reader).
        public const int Format = 1;

        // The actor's .deform (its .figure's, else Models/<actor>.deform) read and its chains found on the skeleton (bone name ->
        // parent name); null when it has none. Chains whose bones aren't on the skeleton are left out (noted).
        public static MastersDynamics Read(MastersGame game, string actor, IReadOnlyDictionary<string, string> parents)
        {
            string path = game.DeformOf(actor);
            var bytes = path != null ? game.Read(path) : null;
            if (bytes == null) return null;
            var result = Parse(bytes, parents);
            result.File = path;
            return result;
        }

        public static MastersDynamics Parse(byte[] bytes, IReadOnlyDictionary<string, string> parents)
        {
            var result = new MastersDynamics();
            var root = FlexBuffer.List(FlexBuffer.Read(bytes));
            var strings = FlexBuffer.List(FlexBuffer.At(root, 1))?.Select(s => s as string ?? "").ToList() ?? new List<string>();
            string Str(object v) { int i = FlexBuffer.Integer(v); return i >= 0 && i < strings.Count ? strings[i] : null; }
            var top = FlexBuffer.At(FlexBuffer.At(root, 0), 2);
            var deformers = FlexBuffer.List(FlexBuffer.At(top, 3));
            if (deformers == null) return result;

            // children by parent (for the chains)
            var children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            if (parents != null)
                foreach (var kv in parents)
                    if (kv.Value != null)
                    {
                        if (!children.TryGetValue(kv.Value, out var list)) children[kv.Value] = list = new List<string>();
                        list.Add(kv.Key);
                    }

            // the collider deformer's shapes first (a physical deformer names them by index)
            foreach (var o in deformers)
            {
                if (Str(FlexBuffer.At(o, 2)) != "Deformer_Collider") continue;
                foreach (var entry in FlexBuffer.List(FlexBuffer.At(o, 5)) ?? new List<object>())
                {
                    var shape = FlexBuffer.At(entry, 0);
                    var geometry = FlexBuffer.At(shape, 5);
                    var ends = FlexBuffer.At(geometry, 1);
                    var s = new Shape
                    {
                        Bone = Str(FlexBuffer.At(entry, 1)),
                        Kind = Str(FlexBuffer.At(shape, 2)),
                        A = Vec(FlexBuffer.At(ends, 1)),
                        B = Vec(FlexBuffer.At(ends, 2)),
                        Radius = (float)FlexBuffer.Number(FlexBuffer.At(geometry, 2)),
                    };
                    if (s.Kind != "Capsule") result.Notes.Add($"collision shape {s.Kind} on {s.Bone}: read as a capsule");
                    result.Shapes.Add(s);
                }
            }

            foreach (var o in deformers)
            {
                string type = Str(FlexBuffer.At(o, 2));
                if (type == "Deformer_Collider") continue;
                if (type != "Deformer_Physical") { result.Notes.Add($"deformer {type}: not read"); continue; }
                var head = FlexBuffer.At(o, 4);
                var d = new Deformer
                {
                    Order = FlexBuffer.Integer(FlexBuffer.At(head, 1)),
                    Iterations = FlexBuffer.Integer(FlexBuffer.At(head, 2)),
                    Flag2 = FlexBuffer.Flag(FlexBuffer.At(o, 8)),
                };
                foreach (var c in FlexBuffer.List(FlexBuffer.At(FlexBuffer.At(head, 3), 1)) ?? new List<object>()) d.Colliders.Add(FlexBuffer.Integer(c));
                var roots = (FlexBuffer.List(FlexBuffer.At(FlexBuffer.At(o, 5), 1)) ?? new List<object>()).Select(Str).ToList();
                var body = FlexBuffer.At(o, 6);
                var particles = FlexBuffer.List(FlexBuffer.At(body, 1)) ?? new List<object>();
                var numbers = FlexBuffer.List(FlexBuffer.At(body, 2)) ?? new List<object>();
                d.Gravity = (float)FlexBuffer.Number(FlexBuffer.At(body, 3));
                d.Damping = (float)FlexBuffer.Number(FlexBuffer.At(body, 4));
                d.Flag = FlexBuffer.Flag(FlexBuffer.At(body, 5));
                if (roots.Count == 0 || particles.Count == 0) continue; // (an empty deformer)
                if (particles.Count % roots.Count != 0) { result.Notes.Add($"deformer on {string.Join(", ", roots)}: {particles.Count} particles for {roots.Count} chains, left out"); continue; }
                int depth = particles.Count / roots.Count;
                bool whole = true;
                foreach (var r in roots)
                {
                    var chain = Chain(r, depth, children, parents);
                    if (chain == null) { result.Notes.Add($"chain {r}: not {depth} bones deep on the skeleton, its deformer left out"); whole = false; break; }
                    d.Chains.Add(chain);
                }
                if (!whole) continue;
                for (int i = 0; i < particles.Count; i++)
                {
                    var q = particles[i];
                    var spring = FlexBuffer.At(FlexBuffer.At(q, 0), 0);
                    d.Particles.Add(new Particle
                    {
                        Chain = i / depth,
                        Depth = i % depth,
                        Bone = d.Chains[i / depth][i % depth],
                        Rate = (float)FlexBuffer.Number(FlexBuffer.At(spring, 0)),
                        PerFrame = (float)FlexBuffer.Number(FlexBuffer.At(spring, 1)),
                        Flag = FlexBuffer.Flag(FlexBuffer.At(spring, 2)),
                        Ten = (float)FlexBuffer.Number(FlexBuffer.At(FlexBuffer.At(q, 0), 1)),
                        Limit = (float)FlexBuffer.Number(FlexBuffer.At(q, 1)),
                    });
                }
                var constraints = FlexBuffer.List(FlexBuffer.At(o, 7)) ?? new List<object>();
                if (numbers.Count != constraints.Count) result.Notes.Add($"deformer on {roots[0]}: {constraints.Count} constraints, {numbers.Count} numbers");
                for (int i = 0; i < constraints.Count; i++)
                {
                    var c = constraints[i];
                    var pair = FlexBuffer.At(c, 1);
                    var x = FlexBuffer.At(i < numbers.Count ? numbers[i] : null, 0);
                    var k = new Constraint
                    {
                        Kind = FlexBuffer.Integer(FlexBuffer.At(c, 0)),
                        I = FlexBuffer.Integer(FlexBuffer.At(pair, 0)),
                        J = FlexBuffer.Integer(FlexBuffer.At(pair, 1)),
                        Value = (float)FlexBuffer.Number(FlexBuffer.At(c, 2)),
                        Mode = (float)FlexBuffer.Number(FlexBuffer.At(c, 3)),
                        X = (float)FlexBuffer.Number(FlexBuffer.At(x, 0)),
                        Y = (float)FlexBuffer.Number(FlexBuffer.At(x, 1)),
                        On = FlexBuffer.Flag(FlexBuffer.At(x, 2)),
                    };
                    for (int f = 0; f < 4; f++) k.Flags[f] = FlexBuffer.Flag(FlexBuffer.At(c, 4 + f));
                    if (k.I < 0 || k.J < 0 || k.I >= d.Particles.Count || k.J >= d.Particles.Count) { result.Notes.Add($"constraint ({k.I}, {k.J}) out of {d.Particles.Count} particles: left out"); continue; }
                    d.Constraints.Add(k);
                }
                result.Deformers.Add(d);
            }
            return result;
        }

        static float[] Vec(object v)
        {
            var l = FlexBuffer.List(v);
            var f = new float[3];
            for (int i = 0; i < 3 && l != null && i < l.Count; i++) f[i] = (float)FlexBuffer.Number(l[i]);
            return f;
        }

        // A chain of depth bones from root down the skeleton: each next bone the child whose name is closest to the bone's
        // (the longest shared start: RhairB1 > RhairB2, hair2 > hair3); null when the skeleton runs out first.
        static string[] Chain(string root, int depth, Dictionary<string, List<string>> children, IReadOnlyDictionary<string, string> parents)
        {
            if (root == null || parents != null && !parents.ContainsKey(root)) return null;
            var chain = new string[depth];
            chain[0] = root;
            for (int i = 1; i < depth; i++)
            {
                if (!children.TryGetValue(chain[i - 1], out var kids) || kids.Count == 0) return null;
                string at = chain[i - 1];
                chain[i] = kids.OrderByDescending(k => Shared(k, at)).ThenBy(k => k, StringComparer.Ordinal).First();
            }
            return chain;
        }

        static int Shared(string a, string b)
        {
            int n = 0;
            while (n < a.Length && n < b.Length && a[n] == b[n]) n++;
            return n;
        }

        // The JSON PokeSim's solver reads (the body GLB's root extras "mastersDynamics"):
        // {"v":1,"shapes":[{"bone","kind","a":[x,y,z],"b":[..],"r"}],
        //  "deformers":[{"order","iterations","gravity","damping","flag","flag2","colliders":[..],"chains":[[bone..]..],
        //    "particles":[[rate,perFrame,ten,limit,flag]..],"constraints":[[i,j,kind,value,mode,f0,f1,f2,f3,x,y,on]..]}]}
        // (booleans as 0 / 1 in the arrays).
        public string ToJson()
        {
            var sb = new StringBuilder();
            sb.Append("{\"v\":").Append(Format).Append(",\"shapes\":[");
            for (int i = 0; i < Shapes.Count; i++)
            {
                var s = Shapes[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"bone\":").Append(Q(s.Bone)).Append(",\"kind\":").Append(Q(s.Kind))
                  .Append(",\"a\":[").Append(F(s.A[0])).Append(',').Append(F(s.A[1])).Append(',').Append(F(s.A[2]))
                  .Append("],\"b\":[").Append(F(s.B[0])).Append(',').Append(F(s.B[1])).Append(',').Append(F(s.B[2]))
                  .Append("],\"r\":").Append(F(s.Radius)).Append('}');
            }
            sb.Append("],\"deformers\":[");
            for (int i = 0; i < Deformers.Count; i++)
            {
                var d = Deformers[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"order\":").Append(d.Order).Append(",\"iterations\":").Append(d.Iterations)
                  .Append(",\"gravity\":").Append(F(d.Gravity)).Append(",\"damping\":").Append(F(d.Damping))
                  .Append(",\"flag\":").Append(d.Flag ? 1 : 0).Append(",\"flag2\":").Append(d.Flag2 ? 1 : 0)
                  .Append(",\"colliders\":[").Append(string.Join(",", d.Colliders)).Append("],\"chains\":[")
                  .Append(string.Join(",", d.Chains.Select(c => "[" + string.Join(",", c.Select(Q)) + "]"))).Append("],\"particles\":[")
                  .Append(string.Join(",", d.Particles.Select(p => $"[{F(p.Rate)},{F(p.PerFrame)},{F(p.Ten)},{F(p.Limit)},{(p.Flag ? 1 : 0)}]"))).Append("],\"constraints\":[")
                  .Append(string.Join(",", d.Constraints.Select(c => $"[{c.I},{c.J},{c.Kind},{F(c.Value)},{F(c.Mode)},{string.Join(",", c.Flags.Select(f => f ? "1" : "0"))},{F(c.X)},{F(c.Y)},{(c.On ? 1 : 0)}]")))
                  .Append("]}");
            }
            sb.Append("]}");
            return sb.ToString();
        }

        static string F(float v) => float.IsFinite(v) ? v.ToString("R", CultureInfo.InvariantCulture) : "0";

        static string Q(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        // A line for logs: "3 chains (7 bones) in 3 deformers, 0 shapes".
        public string Summary() =>
            $"{Deformers.Sum(d => d.Chains.Count)} chains ({Deformers.Sum(d => d.Particles.Count)} bones) in {Deformers.Count} deformers, {Shapes.Count} collision shapes";
    }
}
