using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Scarlet
{
    // What a trainer says right before their battle, read from the Trinity games' event scripts (Scarlet/Violet and Legends
    // Z-A keep their events as Lua 5.4 chunks: LuaChunk). An event function shows its lines by message label (a string
    // constant: gym_mushi_040_mushi_01, msg_Ev_sub_061_010_talk_05) and starts its battle at one point of its code (the
    // anchor: a call with the trainer's id, or Z-A's "VS ready" sound). The lines said before the battle on every way through
    // the event are the label loads that dominate the anchor in the function's control flow: a branch the player can take
    // instead (declining, the wrong team) doesn't dominate it, nor does anything after it. Of those, the boss's own lines:
    // the speaker code each scripted line ends with ([VAR 0114(nnnn)] = namelist line nnnn) names them; a "???" line just
    // before theirs is them before they've introduced themselves. Player choices (*select*) never count.
    //
    // Our own code from Lua 5.4's public bytecode format; PokeSim's Docs/battle-talk-plan.md "Event scripts" has the research.
    public static class EventScenes
    {
        public const string SvChunk = "script/lua/bin/release/{0}/{0}.blua";
        public const int MaxLines = 16; // the last lines kept per scene (PokeSim picks the boxes it shows)

        // One message line as the scenes see it: its text (with the game's tokens) and its speaker's name (null: none).
        public sealed class Text
        {
            public string File, Line, Speaker;
        }

        // A scene for one player: the boss's lines in order (raw text), and a female player's where a gendered line differs.
        public sealed class Scene
        {
            public readonly List<string> Lines = new List<string>(), LinesFemale = new List<string>();
            public readonly List<int> Pcs = new List<int>(); // where in the function each of Lines is shown (staging: which line a cut comes before)
            public string Where = "";  // for the log: chunk function and anchor
        }

        static readonly Regex SpeakerCode = new Regex(@"\[VAR 0114\(([0-9A-F]{4})\)\]");

        // The speaker of a line: the namelist name its last speaker code names (null: none).
        public static string SpeakerOf(string text, IList<string> namelist)
        {
            var m = SpeakerCode.Matches(text ?? "");
            if (m.Count == 0) return null;
            int n = Convert.ToInt32(m[m.Count - 1].Groups[1].Value, 16);
            return n >= 0 && n < namelist.Count ? namelist[n] : null;
        }

        // ---- the control flow of one function ----

        public sealed class Flow
        {
            public readonly LuaChunk.Function F;
            int[] _idom, _order;

            public Flow(LuaChunk.Function f) { F = f; }

            public IEnumerable<int> Successors(int pc)
            {
                uint i = F.Code[pc];
                int n = F.Code.Length;
                IEnumerable<int> next;
                switch (LuaChunk.OpOf(i))
                {
                    case LuaChunk.Op.JMP: next = new[] { pc + 1 + LuaChunk.SJ(i) }; break;
                    case LuaChunk.Op.EQ: case LuaChunk.Op.LT: case LuaChunk.Op.LE: case LuaChunk.Op.EQK: case LuaChunk.Op.EQI:
                    case LuaChunk.Op.LTI: case LuaChunk.Op.LEI: case LuaChunk.Op.GTI: case LuaChunk.Op.GEI: case LuaChunk.Op.TEST:
                    case LuaChunk.Op.TESTSET: next = new[] { pc + 1, pc + 2 }; break;
                    case LuaChunk.Op.LFALSESKIP: next = new[] { pc + 2 }; break;
                    case LuaChunk.Op.FORPREP: next = new[] { pc + 1, pc + LuaChunk.Bx(i) + 2 }; break;
                    case LuaChunk.Op.FORLOOP: case LuaChunk.Op.TFORLOOP: next = new[] { pc + 1, pc + 1 - LuaChunk.Bx(i) }; break;
                    case LuaChunk.Op.TFORPREP: next = new[] { pc + LuaChunk.Bx(i) + 1 }; break;
                    case LuaChunk.Op.RETURN: case LuaChunk.Op.RETURN0: case LuaChunk.Op.RETURN1: case LuaChunk.Op.TAILCALL: next = Array.Empty<int>(); break;
                    default: next = new[] { pc + 1 }; break;
                }
                return next.Where(x => x >= 0 && x < n);
            }

            // Immediate dominators (Cooper, Harvey and Kennedy's iterative algorithm over the reverse postorder); -1 = unreachable.
            void Dominators()
            {
                if (_idom != null) return;
                int n = F.Code.Length;
                var post = new List<int>(n);
                var seen = new bool[n];
                var stack = new Stack<(int pc, IEnumerator<int> next)>();
                if (n > 0) { seen[0] = true; stack.Push((0, Successors(0).GetEnumerator())); }
                while (stack.Count > 0)
                {
                    var (v, it) = stack.Peek();
                    if (it.MoveNext())
                    {
                        int w = it.Current;
                        if (!seen[w]) { seen[w] = true; stack.Push((w, Successors(w).GetEnumerator())); }
                    }
                    else { post.Add(v); stack.Pop(); }
                }
                post.Reverse();
                _order = new int[n];
                for (int i = 0; i < n; i++) _order[i] = -1;
                for (int i = 0; i < post.Count; i++) _order[post[i]] = i;
                var preds = new List<int>[n];
                foreach (int v in post) foreach (int w in Successors(v)) (preds[w] ??= new List<int>()).Add(v);
                _idom = new int[n];
                for (int i = 0; i < n; i++) _idom[i] = -1;
                if (n == 0) return;
                _idom[0] = 0;
                bool changed = true;
                while (changed)
                {
                    changed = false;
                    for (int k = 1; k < post.Count; k++)
                    {
                        int v = post[k], best = -1;
                        foreach (int p in preds[v] ?? new List<int>())
                        {
                            if (_idom[p] < 0) continue;
                            best = best < 0 ? p : Meet(p, best);
                        }
                        if (best >= 0 && _idom[v] != best) { _idom[v] = best; changed = true; }
                    }
                }
            }

            int Meet(int a, int b)
            {
                while (a != b)
                {
                    while (_order[a] > _order[b]) a = _idom[a];
                    while (_order[b] > _order[a]) b = _idom[b];
                }
                return a;
            }

            public bool Reachable(int pc) { Dominators(); return pc >= 0 && pc < _idom.Length && _idom[pc] >= 0; }

            // a dominates b: every way from the start to b passes a.
            public bool Dominates(int a, int b)
            {
                Dominators();
                if (!Reachable(a) || !Reachable(b)) return false;
                while (true)
                {
                    if (a == b) return true;
                    if (b == 0) return false;
                    b = _idom[b];
                }
            }

            // The nearest point both a and b are dominated by.
            public int Common(int a, int b) { Dominators(); return Reachable(a) && Reachable(b) ? Meet(a, b) : -1; }

            // The string constants an instruction uses (LOADK, a field / method key, a constant operand).
            public IEnumerable<string> Strings(int pc)
            {
                uint i = F.Code[pc];
                var k = F.Constants;
                string S(int x) => x >= 0 && x < k.Length ? k[x] as string : null;
                switch (LuaChunk.OpOf(i))
                {
                    case LuaChunk.Op.LOADK: return One(S(LuaChunk.Bx(i)));
                    case LuaChunk.Op.GETFIELD: case LuaChunk.Op.GETTABUP: return One(S(LuaChunk.C(i)));
                    case LuaChunk.Op.SETFIELD: case LuaChunk.Op.SETTABUP: return LuaChunk.K(i) ? Two(S(LuaChunk.B(i)), S(LuaChunk.C(i))) : One(S(LuaChunk.B(i)));
                    case LuaChunk.Op.SETTABLE: case LuaChunk.Op.SETI: return LuaChunk.K(i) ? One(S(LuaChunk.C(i))) : Array.Empty<string>();
                    case LuaChunk.Op.SELF: return LuaChunk.K(i) ? One(S(LuaChunk.C(i))) : Array.Empty<string>();
                    case LuaChunk.Op.EQK: return One(S(LuaChunk.B(i)));
                    default: return Array.Empty<string>();
                }
            }
            static string[] One(string s) => s == null ? Array.Empty<string>() : new[] { s };
            static string[] Two(string a, string b) => new[] { a, b }.Where(s => s != null).ToArray();

            public bool Uses(int pc, string s) => Strings(pc).Contains(s);

            // The calls of a function whose callee is a named field (obj.name(...) / obj:name(...)): the callee load's place,
            // the name and the constant arguments loaded straight into the argument registers (a simple forward scan, enough
            // for the compiler's own call sequences).
            public IEnumerable<(int start, string name, List<string> args)> Calls()
            {
                var callee = new Dictionary<int, (int pc, string name)>();
                var loaded = new Dictionary<int, string>();
                for (int pc = 0; pc < F.Code.Length; pc++)
                {
                    uint i = F.Code[pc];
                    var op = LuaChunk.OpOf(i);
                    int a = LuaChunk.A(i);
                    switch (op)
                    {
                        case LuaChunk.Op.GETFIELD:
                            if (F.Constants.ElementAtOrDefault(LuaChunk.C(i)) is string field) callee[a] = (pc, field); else callee.Remove(a);
                            loaded.Remove(a);
                            break;
                        case LuaChunk.Op.SELF:
                            if (LuaChunk.K(i) && F.Constants.ElementAtOrDefault(LuaChunk.C(i)) is string method) callee[a] = (pc, method); else callee.Remove(a);
                            loaded.Remove(a); loaded.Remove(a + 1);
                            break;
                        case LuaChunk.Op.LOADK:
                            if (F.Constants.ElementAtOrDefault(LuaChunk.Bx(i)) is string s) loaded[a] = s; else loaded.Remove(a);
                            callee.Remove(a);
                            break;
                        case LuaChunk.Op.CALL: case LuaChunk.Op.TAILCALL:
                        {
                            int args = LuaChunk.B(i) == 0 ? 8 : LuaChunk.B(i) - 1;
                            if (callee.TryGetValue(a, out var c))
                            {
                                var list = new List<string>();
                                for (int r = a + 1; r <= a + args; r++) if (loaded.TryGetValue(r, out var s2)) list.Add(s2);
                                yield return (c.pc, c.name, list);
                            }
                            foreach (int r in callee.Keys.Where(r => r >= a).ToList()) callee.Remove(r);
                            foreach (int r in loaded.Keys.Where(r => r >= a).ToList()) loaded.Remove(r);
                            break;
                        }
                        case LuaChunk.Op.JMP: case LuaChunk.Op.EQ: case LuaChunk.Op.LT: case LuaChunk.Op.LE: case LuaChunk.Op.EQK:
                        case LuaChunk.Op.EQI: case LuaChunk.Op.LTI: case LuaChunk.Op.LEI: case LuaChunk.Op.GTI: case LuaChunk.Op.GEI:
                        case LuaChunk.Op.TEST: case LuaChunk.Op.SETFIELD: case LuaChunk.Op.SETTABLE: case LuaChunk.Op.SETI:
                        case LuaChunk.Op.SETTABUP: case LuaChunk.Op.SETUPVAL: case LuaChunk.Op.SETLIST: case LuaChunk.Op.RETURN:
                        case LuaChunk.Op.RETURN0: case LuaChunk.Op.RETURN1: case LuaChunk.Op.EXTRAARG: case LuaChunk.Op.MMBIN:
                        case LuaChunk.Op.MMBINI: case LuaChunk.Op.MMBINK: case LuaChunk.Op.CLOSE: case LuaChunk.Op.TBC:
                            break; // (no register written)
                        default:
                            loaded.Remove(a); callee.Remove(a);
                            break;
                    }
                }
            }

            // The named calls with their constant arguments as the compiler loads them straight before the call: strings,
            // numbers (LOADI / LOADF / LOADK, a negated one through UNM), booleans and tables of those (NEWTABLE + SETLIST:
            // a position {x, y, z}); null where an argument isn't a constant. Enough to read an event's staging calls (an
            // NPC's place, a camera cut); a simple forward scan, as Calls.
            public IEnumerable<(int start, int pc, string name, List<object> args)> CallsWithArgs()
            {
                var reg = new Dictionary<int, object>();
                var callee = new Dictionary<int, (int pc, string name)>();
                for (int pc = 0; pc < F.Code.Length; pc++)
                {
                    uint i = F.Code[pc];
                    int a = LuaChunk.A(i);
                    switch (LuaChunk.OpOf(i))
                    {
                        case LuaChunk.Op.GETFIELD:
                            reg.Remove(a);
                            if (F.Constants.ElementAtOrDefault(LuaChunk.C(i)) is string field) callee[a] = (pc, field); else callee.Remove(a);
                            break;
                        case LuaChunk.Op.LOADK: reg[a] = F.Constants.ElementAtOrDefault(LuaChunk.Bx(i)) is long l ? (object)(double)l : F.Constants.ElementAtOrDefault(LuaChunk.Bx(i)); callee.Remove(a); break;
                        case LuaChunk.Op.LOADI: case LuaChunk.Op.LOADF: reg[a] = (double)(LuaChunk.Bx(i) - 0xFFFF); callee.Remove(a); break;
                        case LuaChunk.Op.LOADFALSE: reg[a] = false; callee.Remove(a); break;
                        case LuaChunk.Op.LOADTRUE: reg[a] = true; callee.Remove(a); break;
                        case LuaChunk.Op.LOADNIL: for (int r = a; r <= a + LuaChunk.B(i); r++) { reg.Remove(r); callee.Remove(r); } break;
                        case LuaChunk.Op.NEWTABLE: reg[a] = new List<object>(); callee.Remove(a); break;
                        case LuaChunk.Op.SETLIST:
                        {
                            var list = new List<object>();
                            for (int r = a + 1; r <= a + LuaChunk.B(i); r++) list.Add(reg.TryGetValue(r, out var v) ? v : null);
                            reg[a] = list;
                            break;
                        }
                        case LuaChunk.Op.UNM: reg[a] = reg.TryGetValue(LuaChunk.B(i), out var n) && n is double d ? -d : null; callee.Remove(a); break;
                        case LuaChunk.Op.MOVE: if (reg.TryGetValue(LuaChunk.B(i), out var m)) reg[a] = m; else reg.Remove(a); callee.Remove(a); break;
                        case LuaChunk.Op.CALL: case LuaChunk.Op.TAILCALL:
                        {
                            int count = LuaChunk.B(i) == 0 ? 12 : LuaChunk.B(i) - 1;
                            if (callee.TryGetValue(a, out var c))
                            {
                                var args = new List<object>();
                                for (int r = a + 1; r <= a + count; r++) args.Add(reg.TryGetValue(r, out var v) ? v : null);
                                yield return (c.pc, pc, c.name, args);
                            }
                            foreach (int r in reg.Keys.Where(r => r >= a).ToList()) reg.Remove(r);
                            foreach (int r in callee.Keys.Where(r => r >= a).ToList()) callee.Remove(r);
                            break;
                        }
                        case LuaChunk.Op.JMP: case LuaChunk.Op.EQ: case LuaChunk.Op.LT: case LuaChunk.Op.LE: case LuaChunk.Op.EQK:
                        case LuaChunk.Op.EQI: case LuaChunk.Op.LTI: case LuaChunk.Op.LEI: case LuaChunk.Op.GTI: case LuaChunk.Op.GEI:
                        case LuaChunk.Op.TEST: case LuaChunk.Op.SETFIELD: case LuaChunk.Op.SETTABLE: case LuaChunk.Op.SETI:
                        case LuaChunk.Op.SETTABUP: case LuaChunk.Op.SETUPVAL: case LuaChunk.Op.RETURN: case LuaChunk.Op.RETURN0:
                        case LuaChunk.Op.RETURN1: case LuaChunk.Op.EXTRAARG: case LuaChunk.Op.MMBIN: case LuaChunk.Op.MMBINI:
                        case LuaChunk.Op.MMBINK: case LuaChunk.Op.CLOSE: case LuaChunk.Op.TBC:
                            break;
                        default: reg.Remove(a); callee.Remove(a); break;
                    }
                }
            }
        }

        // ---- the scene before one anchor ----

        // A gendered pair of labels (Z-A's _m / _f, Scarlet/Violet's ...01a / ...01b): the other label, and whether this one
        // is the male player's (the default). null: not a pair.
        static readonly Regex AbPair = new Regex(@"\d[ab]$");
        public static (string other, bool male)? Partner(string label)
        {
            if (label.EndsWith("_m", StringComparison.Ordinal)) return (label.Substring(0, label.Length - 1) + "f", true);
            if (label.EndsWith("_f", StringComparison.Ordinal)) return (label.Substring(0, label.Length - 1) + "m", false);
            if (AbPair.IsMatch(label)) return (label.Substring(0, label.Length - 1) + (label.EndsWith("a") ? "b" : "a"), label.EndsWith("a"));
            return null;
        }

        // The boss's lines said before `anchor` on every way through the function. isLine: a message label of the event's
        // (null: not one) with its text and speaker; me: the boss's names (a female player's rival included). sameFile: keep
        // only the lines of the message file most of the boss's lines are in (Scarlet/Violet's events borrow common lines).
        // skip: labels the reader leaves out (lines under the boss's speaker code that aren't theirs to the player: Skip
        // tables of the readers, ids only). A line showing a button or icon ([VAR BD0A(..)]: a control prompt, Z-A's
        // tutorials) is never a battle line.
        public static Scene Before(Flow flow, int anchor, Func<string, Text> isLine, ICollection<string> me, bool sameFile, ICollection<string> skip = null)
        {
            // (Z-A's scripts may name a line without its gender: msg_Ev_m02_0030_talk_01 shows _m or _f by the player)
            var sites = new List<(int pc, string label, Text text, string female)>();
            for (int pc = 0; pc < anchor; pc++)
                foreach (var s in flow.Strings(pc))
                {
                    if (s.IndexOf("select", StringComparison.Ordinal) >= 0 || skip != null && skip.Contains(s)) continue;
                    var t = isLine(s);
                    string female = null;
                    if (t == null && (t = isLine(s + "_m")) != null) female = isLine(s + "_f")?.Line;
                    if (t != null && t.Line.IndexOf("[VAR BD0A(", StringComparison.Ordinal) < 0) sites.Add((pc, s, t, female));
                }
            var byLabel = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var s in sites) if (!byLabel.ContainsKey(s.label)) byLabel[s.label] = s.pc;
            var said = new List<(int pc, string label, Text text, string female)>();
            foreach (var s in sites)
            {
                if (flow.Dominates(s.pc, anchor)) { said.Add((s.pc, s.label, s.text, s.female)); continue; }
                // (one of a gendered pair: the branch on the player's gender sits on the way to the battle)
                if (!(Partner(s.label) is (string other, bool male)) || !male || !byLabel.TryGetValue(other, out int otherPc)) continue;
                int common = flow.Common(s.pc, otherPc);
                if (common >= 0 && flow.Dominates(common, anchor))
                    said.Add((s.pc, s.label, s.text, isLine(other)?.Line));
            }
            // (both of a gendered pair on the way, the game picking one as it shows it: Poppy's ..._01a / _01b) one line, the
            // male player's with the female player's beside it
            var labels = new HashSet<string>(said.Select(s => s.label), StringComparer.Ordinal);
            said = said.Where(s => !(Partner(s.label) is (string o, bool m)) || m || !labels.Contains(o))
                .Select(s => Partner(s.label) is (string o2, bool m2) && m2 && s.female == null && labels.Contains(o2) ? (s.pc, s.label, s.text, isLine(o2)?.Line) : s)
                .ToList();
            bool Mine(Text t) => t.Speaker != null && me.Contains(t.Speaker);
            if (sameFile)
            {
                var file = said.Where(s => Mine(s.text)).GroupBy(s => s.text.File).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
                said = said.Where(s => s.text.File == file).ToList();
            }
            var scene = new Scene();
            var pending = new List<(Text text, string female, int pc)>();
            bool gendered = false, spoke = false;
            foreach (var s in said)
            {
                // ("???" is the boss only before they've spoken as themselves: after that it's someone else unnamed,
                // Carmine's classmate)
                if (s.text.Speaker == "???") { if (!spoke) pending.Add((s.text, s.female, s.pc)); continue; }
                if (Mine(s.text))
                {
                    foreach (var p in pending.Append((s.text, s.female, s.pc)))
                    {
                        scene.Lines.Add(p.text.Line);
                        scene.Pcs.Add(p.pc);
                        scene.LinesFemale.Add(p.female ?? p.text.Line);
                        gendered |= p.female != null && p.female != p.text.Line;
                    }
                    spoke = true;
                }
                if (s.text.Speaker != null) pending.Clear();
            }
            if (scene.Lines.Count > MaxLines) { scene.Lines.RemoveRange(0, scene.Lines.Count - MaxLines); scene.LinesFemale.RemoveRange(0, scene.LinesFemale.Count - MaxLines); scene.Pcs.RemoveRange(0, scene.Pcs.Count - MaxLines); }
            if (!gendered) scene.LinesFemale.Clear();
            return scene;
        }

        // The message text of every script file a chunk's constants name (Scarlet/Violet: the event's own file shares its
        // name prefix with its labels), by label: file, text, speaker.
        public static Dictionary<string, Text> ScriptText(Func<string, byte[]> read, string root, IEnumerable<string> files, IList<string> namelist)
        {
            var result = new Dictionary<string, Text>(StringComparer.Ordinal);
            foreach (var file in files.Distinct())
            {
                var dat = read(root + file + ".dat");
                if (dat == null) continue;
                foreach (var line in GameText.Read(dat, read(root + file + ".tbl")))
                    if (!string.IsNullOrEmpty(line.Label) && !string.IsNullOrEmpty(line.Text) && !result.ContainsKey(line.Label))
                        result[line.Label] = new Text { File = file, Line = line.Text, Speaker = SpeakerOf(line.Text, namelist) };
            }
            return result;
        }

        // A scene's lines into a trainer's "lines" object: startScene (and startSceneFemale when a gendered line differs).
        public static void Put(Dictionary<string, object> lines, Scene scene)
        {
            if (scene == null || scene.Lines.Count == 0) return;
            lines["startScene"] = scene.Lines.Cast<object>().ToList();
            if (scene.LinesFemale.Count > 0) lines["startSceneFemale"] = scene.LinesFemale.Cast<object>().ToList();
        }
    }
}
