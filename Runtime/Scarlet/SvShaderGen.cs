using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Scarlet
{
    // Unity shaders made from an emitter's own compiled particle shader: its vertex and fragment programs translated
    // to HLSL (NvToHlsl) and wrapped for PokeSim's particle pass (Assets/Resources/Shaders/SvParticle*.hlsl), which
    // feeds them the game's inputs (by the names the shader's reflection gives each vertex input) and uniform blocks.
    // PokeSim commits the output (owner's decision, 2026-10-18: Assets/Resources/SvShaders), like the MoveFx data.
    public static class SvShaderGen
    {
        // Where .shader files go; null = don't make them (and don't tag emitters).
        public static string OutDir;
        // false (--keys-only): translate and key every program as usual, but write no .shader files or legacy-keys.tsv
        // (a converter that only needs the keys the JSON names, e.g. a server without a shader compiler).
        public static bool WriteFiles = true;

        // Vertex inputs by reflection name -> the field of the pass's SvInputs that carries it.
        static readonly Dictionary<string, string> Inputs = new Dictionary<string, string>
        {
            ["sysPosAttr"] = "pos", ["sysTexCoordAttr"] = "texCoord", ["sysNormalAttr"] = "normal", ["sysVertexColor0Attr"] = "vertexColor",
            ["sysLocalPosAttr"] = "localPos", ["sysLocalVecAttr"] = "localVec", ["sysLocalDiffAttr"] = "localDiff", ["sysScaleAttr"] = "scale",
            ["sysRandomAttr"] = "random", ["sysInitRotateAttr"] = "initRotate", ["sysEmtMat0Attr"] = "emtMat0", ["sysEmtMat1Attr"] = "emtMat1",
            ["sysEmtMat2Attr"] = "emtMat2", ["sysColor0Attr"] = "color0", ["sysColor1Attr"] = "color1",
            // The stripe plugin's vertex buffer (one vertex per history point and side; FxSvParticles builds it): 0 = the
            // point (xyz) and its signed half width (w), 1 = the ribbon's direction there (xyz) and its distance along (w),
            // 2 = the point's index (w). Docs/swsh-vfx-research.md section 9.
            // (Such programs read nothing else per vertex; they get their own pass, SvStripe.hlsl / SvStripePass.hlsl.)
            ["sysEmitterPluginAttr0"] = "plugin0", ["sysEmitterPluginAttr1"] = "plugin1", ["sysEmitterPluginAttr2"] = "plugin2",
        };

        static readonly Dictionary<string, string> Made = new Dictionary<string, string>(); // key -> problem (null = fine)
        static readonly HashSet<string> Moving = new HashSet<string>();
        // Whether the shader made under this key moves its particle itself (its vertex program reads air resistance / gravity).
        public static bool Moves(string key) => key != null && Moving.Contains(key);
        static readonly HashSet<string> Premultiplying = new HashSet<string>();
        // Whether the shader made under this key outputs premultiplied colour: its fragment program's colour is the last
        // product with the very value it writes as its alpha (colour x a, a). Sword/Shield's custom shader 1 programs do
        // (261 of 280 Sword/Shield emitters with custom shader 1 and blend 1); its standard ones don't (they leave alpha to
        // the blend state). FxSvParticles blends those premultiplied.
        public static bool Premultiplies(string key) => key != null && Premultiplying.Contains(key);
        static readonly Dictionary<string, string> TextureRoles = new Dictionary<string, string>();
        // (2026-12-21, browser fallback) What the shader made under this key does with each texture it reads
        // (SvTextureRoles: "t0:colour+mask t2:colour+erode depth:soft"...): the browser's fallback draws by it. Null if none.
        public static string Roles(string key) => key != null && TextureRoles.TryGetValue(key, out var r) ? r : null;

        // The shader key for an emitter (MD5 of its two programs), writing the shader the first time; null when the
        // emitter has no readable programs or something in them isn't supported.
        // (z88) The key For gives an emitter's translated shader, without translating it (null: no programs in the file).
        public static string Key(VfxbFile file, VfxbEmitter e)
        {
            string vp = file.VertexProgram(e.ShaderIndex), fp = file.FragmentProgram(e.ShaderIndex);
            if (vp == null || fp == null) return null;
            using (var md5 = System.Security.Cryptography.MD5.Create())
                return BitConverter.ToString(md5.ComputeHash(Encoding.ASCII.GetBytes(vp + "\n" + fp + KeyRules(vp, fp)))).Replace("-", "").Substring(0, 16).ToLowerInvariant();
        }

        public static string For(VfxbFile file, VfxbEmitter e)
        {
            if (OutDir == null) return null;
            string vp = file.VertexProgram(e.ShaderIndex), fp = file.FragmentProgram(e.ShaderIndex);
            var refl = file.Reflection(e.ShaderIndex);
            if (vp == null || fp == null || refl == null) return null;
            string key;
            using (var md5 = System.Security.Cryptography.MD5.Create())
                key = BitConverter.ToString(md5.ComputeHash(Encoding.ASCII.GetBytes(vp + "\n" + fp + KeyRules(vp, fp)))).Replace("-", "").Substring(0, 16).ToLowerInvariant();
            if (Made.TryGetValue(key, out var problem)) return problem == null ? key : null;
            string legacy = KeyRules(vp, fp).Length == 0 ? key : null;
            if (legacy == null)
                using (var md5 = System.Security.Cryptography.MD5.Create())
                    legacy = BitConverter.ToString(md5.ComputeHash(Encoding.ASCII.GetBytes(vp + "\n" + fp))).Replace("-", "").Substring(0, 16).ToLowerInvariant();
            try
            {
                var v = NvToHlsl.Translate(vp, "Sv_V");
                var f = NvToHlsl.Translate(fp, "Sv_F");
                foreach (int slot in f.Textures.Concat(v.Textures))
                    if (slot != 0 && slot != 1 && slot != 2 && slot != 3 && slot != 4 && slot != 6 && slot != 28) throw new NotSupportedException("texture slot " + slot);
                var bind = new StringBuilder();
                foreach (var (name, slot) in refl.Vertex[0])
                {
                    if (slot < 0) continue; // gl_VertexID
                    if (!Inputs.TryGetValue(name, out var field)) throw new NotSupportedException("vertex input " + name);
                    bind.Append($"    vin[{slot}] = asuint(s.{field});\n");
                }
                // program.local (PARAM c[]) is the compiler's constant buffer: declared per function from the file's bytes
                string locals = Locals("Sv_V", v, file.CompilerConstants(e.ShaderIndex, 1)) + Locals("Sv_F", f, file.CompilerConstants(e.ShaderIndex, 5));
                string text = Shader(key, e.Name, v, f, bind.ToString(), MovesItself(v.Code), locals);
                if (WriteFiles)
                {
                    Directory.CreateDirectory(OutDir);
                    File.WriteAllText(Path.Combine(OutDir, key + ".shader"), text);
                }
                Made[key] = null;
                if (MovesItself(v.Code)) Moving.Add(key);
                if (OutputsPremultiplied(f.Code)) Premultiplying.Add(key);
                TextureRoles[key] = SvTextureRoles.Analyse(SvTextureRoles.FragmentFunction(f.Code) ?? f.Code).ToString();
                // the key the program had before any translation rule (FxSvParticles' list of mistranslated programs
                // names programs by it): legacy-keys.tsv beside the shaders, "<key before rules> TAB <key>"
                if (WriteFiles && legacy != key) File.AppendAllText(Path.Combine(OutDir, "legacy-keys.tsv"), legacy + "\t" + key + "\n");
                return key;
            }
            catch (NotSupportedException ex)
            {
                // (not remembered when only program.local held it back: a later file may translate it)
                if (ex.Message == LocalsOff) return null;
                Made[key] = ex.Message;
                Console.Error.WriteLine($"  {e.Name}: shader not translated ({ex.Message})");
                return null;
            }
        }

        // A translation rule that changes the generated code goes into the key, so a program translated both ways (a
        // Scarlet/Violet and a Sword/Shield emitter with the same two programs) gets two files and neither game's
        // shader is overwritten by the other's. Empty when no rule applies: the keys of everything else stay as before.
        static string KeyRules(string vp, string fp)
        {
            bool pow = System.Text.RegularExpressions.Regex.IsMatch(vp + "\n" + fp, @"(?m)^\s*POW\b");
            return NvToHlsl.AbsPow && pow ? "\n//abspow" : "";
        }

        // Bytes of the static uniform block the programs read: the record, with the flag word at 80 the game's runtime
        // packs from the emitter's settings (zero in every file). Bits, as the vertex programs test them:
        //   0-2    fluctuation wave (sine, sawtooth, square) = the fluctuation's wave byte >> 3 (8, 16, 32)
        //   4-7    texture 0's flipbook: fit to life, clamp, loop, random (pattern types 1-4); 8-11 / 12-15 textures 1 / 2
        //   16-18  random rotation direction per axis (X, Y, Z)
        //   19-24  random U / V flip of textures 0, 1, 2
        //   25-27  random loop start of textures 0, 1, 2
        //   30     offset towards the camera (offset type 1)
        public static string Record(VfxbEmitter e) => Convert.ToBase64String(Filled(e));

        // Sword/Shield's records are in centimetres (SwshMoveFx sets this to 0.01 while it writes): the lengths its
        // programs read are scaled to metres. So far the soft particles' fade distance (1520 + 4: Pyro Ball's halo 80,
        // Scarlet/Violet's 0.3).
        public static float RecordUnit = 1;

        public static byte[] Filled(VfxbEmitter e)
        {
            var r = (byte[])e.Record.Clone();
            uint flags = (uint)(r[e.FluctuationOffset + 3] >> 3) & 7;
            for (int i = 0; i < 3; i++)
            {
                var a = e.TextureAnims[i];
                if (a.PatternType >= 1 && a.PatternType <= 4) flags |= 16u << (a.PatternType - 1) << (4 * i);
                if (a.InvertRandomU) flags |= 1u << (19 + 2 * i);
                if (a.InvertRandomV) flags |= 1u << (20 + 2 * i);
                if (a.PatternLoopRandom) flags |= 1u << (25 + i);
            }
            for (int axis = 0; axis < 3; axis++)
                if (r[e.ParticleDataOffset + 8 + axis] != 0) flags |= 1u << (16 + axis);
            if (e.OffsetType == 1) flags |= 1u << 30;
            BitConverter.GetBytes(flags).CopyTo(r, 80);
            // Sword/Shield: a texture whose UV animation is off (scroll, rotate and scale all off) keeps the editor's old
            // values in its record (scroll random, scale random, rotation random), and its program applies them all the
            // same: Surging Strikes' dust (fxpt_2_dust701_o, scale random 1 x 1, rotation random 2 pi) drew each particle
            // as a grid of a dozen blobs, which the game doesn't show. The runtime must hand the program neutral values;
            // they're neutral here (scroll, scale add / random and rotation 0, the scale kept). Slot i's block is 80 bytes
            // at 704 (Vfxb.cs: scroll add, scroll, scroll random, scale add, scale, scale random, rotation add / value /
            // random / type, the repeat, the cell divisions).
            if (SvMoveFx.Swsh && r.Length >= 704 + 240)
                for (int i = 0; i < 3; i++)
                {
                    var a = e.TextureAnims[i];
                    if (a.Scroll || a.Rotate || a.Scale) continue;
                    int b = 704 + 80 * i;
                    for (int k = 0; k < 8; k++) BitConverter.GetBytes(0f).CopyTo(r, b + 4 * k);      // scroll add, scroll, scroll random, scale add
                    for (int k = 10; k < 15; k++) BitConverter.GetBytes(0f).CopyTo(r, b + 4 * k);     // scale random, rotation add / value / random
                }
            if (RecordUnit != 1 && r.Length >= 1528)
                BitConverter.GetBytes(BitConverter.ToSingle(r, 1524) * RecordUnit).CopyTo(r, 1524);
            // The camera offset (216: the view-space depth the vertex programs add before projecting, toward the eye) is a
            // length too: Surging Strikes' smoke ring (ring_smoke2, 20) and Pyro Ball's embers (tubu, 40) and heat discs
            // (dis_b, 100) are centimetres; read as metres they were pushed past the eye and clipped (2026-11-18).
            if (RecordUnit != 1 && r.Length >= 220)
                BitConverter.GetBytes(BitConverter.ToSingle(r, 216) * RecordUnit).CopyTo(r, 216);
            return r;
        }

        // Whether a vertex program moves its particle itself: the "GPU" programs read the air resistance (static block
        // 192) or gravity (176..188) and draw localPos + localVec.xyz x travel(age) x scale.w; the "CPU" ones read neither
        // and draw localPos as given (the runtime has moved it). PokeSim's pass hands the first kind a position with the
        // motion taken off, the second the particle's own (SV_MOVES_ITSELF, SvParticlePass.hlsl).
        static bool OutputsPremultiplied(string fragmentCode)
        {
            var a = System.Text.RegularExpressions.Regex.Match(fragmentCode, @"float vw = asfloat\((\w+\.\w)\); ocol\.w");
            var c = System.Text.RegularExpressions.Regex.Match(fragmentCode, @"float vx = \(asfloat\((\w+\.\w)\) \* asfloat\((\w+\.\w)\)\);[^\n]*ocol\.x");
            return a.Success && c.Success && (a.Groups[1].Value == c.Groups[1].Value || a.Groups[1].Value == c.Groups[2].Value);
        }

        static bool MovesItself(string vertexCode)
        {
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(vertexCode, @"SvLdc\(_SvB6, (\d+)\)"))
            {
                int off = int.Parse(m.Groups[1].Value);
                if (off >= 176 && off <= 192) return true;
            }
            return false;
        }

        // Programs that read program.local (Scarlet/Violet's screen-door dither on the Tera effects, 26 programs in the
        // emulator's dumps) translate with the compiler's constants; off until the owner has seen what changes (they draw
        // with the combiner today, as before the translator could read them).
        // (z54: on for Scarlet/Violet's emitters (not Sword/Shield's, SvMoveFx.Swsh): the lit rock / debris programs (Giga Impact's
        // and Hyper Beam's "rock", colour 0 / 1 black: the combiner drew them black) read their light through program.local)
        // Only for the moves' and the battle's own effects (battle_ew / es / ee / etb / eb): the Tera, raid, Mega, evolution and
        // picnic scenes (their 26 dumped dither programs are the case the note above holds for the owner) keep the combiner.
        public static bool ProgramLocalsHere = true; // (set per file by the movefx command)
        const string LocalsOff = "program.local (SvShaderGen.ProgramLocals off)";

        static string Locals(string function, NvToHlsl.Result r, byte[] constants)
        {
            if (!r.UsesLocal) return "";
            if (!ProgramLocalsHere || SvMoveFx.Swsh) throw new NotSupportedException(LocalsOff);
            int n = Math.Max(1, r.LocalCount);
            if (constants == null || constants.Length < 16 * n) throw new NotSupportedException("program.local without the compiler's constants");
            var b = new StringBuilder($"static const uint4 {function}LocalBits[{n}] = {{ ");
            for (int i = 0; i < n; i++)
                b.Append(i > 0 ? ", " : "").Append($"uint4(0x{BitConverter.ToUInt32(constants, 16 * i):X8}u, 0x{BitConverter.ToUInt32(constants, 16 * i + 4):X8}u, 0x{BitConverter.ToUInt32(constants, 16 * i + 8):X8}u, 0x{BitConverter.ToUInt32(constants, 16 * i + 12):X8}u)");
            b.Append(" };\n");
            return b.ToString();
        }

        // A stripe plugin's program (its vertex inputs are the plugin's: Sword/Shield's ribbons).
        static bool Stripe(string bind) => bind.Contains("s.plugin");
        static string StripeInclude(string bind) => Stripe(bind) ? "            #include \"Assets/Resources/Shaders/SvStripe.hlsl\"" + "\n" : "";
        static string BindType(string bind) => Stripe(bind) ? "SvStripeInputs" : "SvInputs";
        static string PassName(string bind) => Stripe(bind) ? "SvStripePass" : "SvParticlePass";

        static string Shader(string key, string emitter, NvToHlsl.Result v, NvToHlsl.Result f, string bind, bool movesItself, string locals) => $@"// Generated by pokemodelexporter (SvShaderGen) from the compiled particle shader of '{emitter}' (and every emitter
// sharing its two programs). Regenerate with `movefx --svshaders` rather than editing.
Shader ""Hidden/PokeSim/Sv/{key}""
{{
    SubShader
    {{
        Tags {{ ""RenderType"" = ""Transparent"" ""Queue"" = ""Transparent"" ""RenderPipeline"" = ""UniversalPipeline"" ""IgnoreProjector"" = ""True"" }}
        Pass
        {{
            Blend [_SrcBlend] [_DstBlend]
            BlendOp [_BlendOp]
            ZWrite [_ZWrite]
            ZTest [_ZTest]
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 4.5
            #pragma exclude_renderers gles gles3 webgpu
            #pragma vertex SvVert
            #pragma fragment SvFrag
            #include ""Assets/Resources/Shaders/SvParticle.hlsl""
{StripeInclude(bind)}
{locals}{v.Code}
{f.Code}
void SvBind({BindType(bind)} s, out uint4 vin[16])
{{
    [unroll] for (int i = 0; i < 16; i++) vin[i] = 0;
{bind}}}
#define SV_MOVES_ITSELF {(movesItself ? 1 : 0)}

            #include ""Assets/Resources/Shaders/{PassName(bind)}.hlsl""
            ENDHLSL
        }}
    }}
}}
";
    }
}
