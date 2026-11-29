using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using PokeModelExporter.Model;

namespace PokeModelExporter.Ctr
{
    // The 3DS texture combiner (PICA200 TEV) evaluated on the CPU, to bake a GF material's colour into one texture for an
    // engine's own lit shader (CtrPokemon: Ultra Sun/Moon's Pokemon drawn with the same shader as Scarlet/Violet's).
    // Six stages; each takes three sources (vertex colour, the fragment lighting's primary and secondary colours, textures
    // 0-3, the constant, the previous stage, the combiner buffer), an operand per source (its colour, alpha or one channel,
    // or one minus it), a combine (replace, modulate, add, add signed, interpolate, subtract, dot3, multiply-add,
    // add-multiply) and a scale (1, 2, 4), clamped to 0..1 after each stage; the buffer keeps a stage's output for later
    // ones (register 0xE0: bits 8-11 colour, 12-15 alpha, stages 0-3; 0xFD its starting colour). Register layouts from the
    // PICA200 documentation (3dbrew "GPU/Internal Registers"); the material's stage strings are GfModelConvert's
    // "source,operand,combine,scale" (hex).
    public sealed class CtrTev
    {
        struct Stage { public int[] SrcC, SrcA, OpC, OpA; public int CombC, CombA; public float ScaleC, ScaleA; }
        readonly Stage[] _stages;
        readonly Vector4[] _constants = new Vector4[6];
        readonly int _bufC, _bufA;
        readonly Vector4 _bufStart;
        public bool Valid => _stages.Length > 0;

        // The fragment lighting the bake assumes (sources 1 and 2): a surface lit straight on, no highlight. Its result is
        // then lit again by the engine.
        public Vector4 Primary = DefaultPrimary, Secondary = DefaultSecondary;
        public static Vector4 DefaultPrimary = Vector4.One, DefaultSecondary = new Vector4(0, 0, 0, 1); // (research: CLI ctr-pokemon --light p,s)

        public CtrTev(MaterialData m)
        {
            var list = new List<Stage>();
            if (m.ShaderOptions.TryGetValue("pica.tev", out var tev) && !string.IsNullOrEmpty(tev))
                foreach (var s in tev.Split(';'))
                {
                    var p = s.Split(',');
                    if (p.Length < 4) continue;
                    uint src = Hex(p[0]), op = Hex(p[1]), comb = Hex(p[2]), sc = Hex(p[3]);
                    list.Add(new Stage
                    {
                        SrcC = new[] { (int)(src & 15), (int)(src >> 4 & 15), (int)(src >> 8 & 15) },
                        SrcA = new[] { (int)(src >> 16 & 15), (int)(src >> 20 & 15), (int)(src >> 24 & 15) },
                        OpC = new[] { (int)(op & 15), (int)(op >> 4 & 15), (int)(op >> 8 & 15) },
                        OpA = new[] { (int)(op >> 12 & 7), (int)(op >> 16 & 7), (int)(op >> 20 & 7) },
                        CombC = (int)(comb & 15), CombA = (int)(comb >> 16 & 15),
                        ScaleC = 1 << (int)Math.Min(2, sc & 3), ScaleA = 1 << (int)Math.Min(2, sc >> 16 & 3),
                    });
                }
            _stages = list.ToArray();
            for (int i = 0; i < 6; i++) _constants[i] = m.Colors.TryGetValue("Constant" + i, out var c) ? c : Vector4.One;
            if (m.ShaderOptions.TryGetValue("pica.tevBuffer", out var buf))
            {
                var p = buf.Split(',');
                uint e0 = p.Length > 0 ? Hex(p[0]) : 0, fd = p.Length > 1 ? Hex(p[1]) : 0;
                _bufC = (int)(e0 >> 8 & 15); _bufA = (int)(e0 >> 12 & 15);
                _bufStart = new Vector4(fd & 255, fd >> 8 & 255, fd >> 16 & 255, fd >> 24 & 255) / 255f;
            }
        }

        static uint Hex(string s) => uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : 0;

        // vertex: the vertex colour; tex: textures 0-3 as sampled (rgba 0..1).
        public Vector4 Eval(Vector4 vertex, Vector4[] tex)
        {
            // (stage 0 reads an empty buffer, stage 1 the starting colour, later stages what earlier ones wrote: the buffer
            // a stage reads is the one before the previous stage's update)
            Vector4 prev = Vector4.Zero, buffer = Vector4.Zero, next = _bufStart;
            for (int s = 0; s < _stages.Length; s++)
            {
                var st = _stages[s];
                Vector4 Src(int src) => src switch
                {
                    0 => vertex,
                    1 => Primary,
                    2 => Secondary,
                    3 => tex[0], 4 => tex[1], 5 => tex[2], 6 => tex[3],
                    13 => buffer,
                    14 => _constants[s],
                    15 => prev,
                    _ => Vector4.Zero,
                };
                var c = new Vector3[3];
                var a = new float[3];
                for (int i = 0; i < 3; i++)
                {
                    var v = Src(st.SrcC[i]);
                    c[i] = st.OpC[i] switch
                    {
                        0 => new Vector3(v.X, v.Y, v.Z),
                        1 => Vector3.One - new Vector3(v.X, v.Y, v.Z),
                        2 => new Vector3(v.W),
                        3 => new Vector3(1 - v.W),
                        4 => new Vector3(v.X), 5 => new Vector3(1 - v.X),
                        8 => new Vector3(v.Y), 9 => new Vector3(1 - v.Y),
                        12 => new Vector3(v.Z), 13 => new Vector3(1 - v.Z),
                        _ => new Vector3(v.X, v.Y, v.Z),
                    };
                    var w = Src(st.SrcA[i]);
                    a[i] = st.OpA[i] switch
                    {
                        0 => w.W, 1 => 1 - w.W, 2 => w.X, 3 => 1 - w.X, 4 => w.Y, 5 => 1 - w.Y, 6 => w.Z, 7 => 1 - w.Z, _ => w.W,
                    };
                }
                Vector3 rc;
                switch (st.CombC)
                {
                    case 0: rc = c[0]; break;
                    case 1: rc = c[0] * c[1]; break;
                    case 2: rc = c[0] + c[1]; break;
                    case 3: rc = c[0] + c[1] - new Vector3(0.5f); break;
                    case 4: rc = c[0] * c[2] + c[1] * (Vector3.One - c[2]); break;
                    case 5: rc = c[0] - c[1]; break;
                    case 6: case 7: rc = new Vector3(4 * Vector3.Dot(c[0] - new Vector3(0.5f), c[1] - new Vector3(0.5f))); break;
                    case 8: rc = c[0] * c[1] + c[2]; break;
                    case 9: rc = Vector3.Min(c[0] + c[1], Vector3.One) * c[2]; break;
                    default: rc = c[0]; break;
                }
                float ra;
                switch (st.CombA)
                {
                    case 0: ra = a[0]; break;
                    case 1: ra = a[0] * a[1]; break;
                    case 2: ra = a[0] + a[1]; break;
                    case 3: ra = a[0] + a[1] - 0.5f; break;
                    case 4: ra = a[0] * a[2] + a[1] * (1 - a[2]); break;
                    case 5: ra = a[0] - a[1]; break;
                    case 8: ra = a[0] * a[1] + a[2]; break;
                    case 9: ra = Math.Min(a[0] + a[1], 1) * a[2]; break;
                    default: ra = a[0]; break;
                }
                rc = Vector3.Clamp(rc * st.ScaleC, Vector3.Zero, Vector3.One);
                if (st.CombC == 7) ra = rc.X; else ra = Math.Clamp(ra * st.ScaleA, 0, 1);
                // The buffer a later stage reads: the value it held before this stage (the hardware updates it after).
                buffer = next;
                prev = new Vector4(rc, ra);
                if (s < 4)
                {
                    if ((_bufC >> s & 1) != 0) next = new Vector4(rc, next.W);
                    if ((_bufA >> s & 1) != 0) next = new Vector4(next.X, next.Y, next.Z, ra);
                }
            }
            return prev;
        }
    }
}
