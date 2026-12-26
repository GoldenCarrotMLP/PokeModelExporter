using System;
using System.Collections.Generic;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Sword
{
    // Which camera clips film a Sword/Shield trainer in battle: battle/data_table/trainer_data.prmb, 254 rows, one or more for every trainer
    // the game has. Its scenes ask for a trainer's clip by kind, not by name (sequence command 61: its first word 1 = the entrance, 2 = the
    // throw; the file named beside it is a stand-in): ee330 Leon's entrance, ee341 Rose's, ee331-351 the rivals' and Gym Leaders', ee311
    // everybody else's; ee400 / ee401 the throw. A row names the entrance's clip (battle/waza/camera/advent/<who>_ba_advent01_cam), the throw's
    // (ballthrow/<who>_ba_ballthrow01_cam), the defeat's (lose/), the Dynamax throw's, and the ball's own motions
    // (ob0204_00_<person>_battle01), which say whose row it is. 29 people have entrances of their own; the others share nine by their build (au_kid,
    // bu_jur, cf_yng, cm_yng, df_adl, dm_adl, ef_fat, em_fat, fu_msl). The clips stand on the trainer's Origin, 60 frames a second, the
    // throw's beginning where the entrance's ends. SwshCameraClip reads them.
    public static class SwshTrainerCameras
    {
        public const string Table = "battle/data_table/trainer_data.prmb";

        public sealed class Row
        {
            public string Person;                  // "tr0001_00"
            public string Entrance, Throw, Defeat; // .gfbcam files, by their path under bin/ (null: none named)
        }

        // By person, its first row. Null without the table.
        public static Dictionary<string, Row> Read(Func<string, byte[]> read)
        {
            var data = read?.Invoke(Table);
            if (data == null) return null;
            // (.prmb: field 0 the nodes (1 its children, 2 its value), field 1 the values (0 the kind, 3 a text; 1 a table whose field 0 it is):
            // SwshDynamax.Motions reads its sister the same way)
            var root = FbTable.Root(data);
            var nodes = root.Vector(0);
            var values = root.Vector(1);
            var rows = new Dictionary<string, Row>(StringComparer.Ordinal);
            for (int n = 0; n < nodes.Length; n++)
            {
                var children = nodes.Table(n).Vector(1);
                if (children.IsNull || children.Length < 6) continue;
                var row = new Row();
                for (int c = 0; c < children.Length; c++)
                {
                    int v = nodes.Table((int)children.U32(c)).I32(2, -1);
                    if (v < 0 || v >= values.Length || values.Table(v).U8(0) != 3) continue;
                    var box = values.Table(v).Table(1);
                    string text = box.IsNull ? null : box.String(0);
                    if (string.IsNullOrEmpty(text)) continue;
                    const string Ball = "ob0204_00_", Battle = "_battle";
                    int at = text.LastIndexOf(Ball, StringComparison.Ordinal);
                    if (at >= 0 && text.IndexOf(Battle, at, StringComparison.Ordinal) is int end && end > 0) row.Person ??= text.Substring(at + Ball.Length, end - at - Ball.Length);
                    else if (!text.EndsWith(".gfbcam", StringComparison.Ordinal)) continue;
                    else if (text.Contains("/camera/advent/")) row.Entrance ??= UnderBin(text);
                    else if (text.Contains("/camera/ballthrow/")) row.Throw ??= UnderBin(text);
                    else if (text.Contains("/camera/lose/")) row.Defeat ??= UnderBin(text);
                }
                if (row.Person != null && !rows.ContainsKey(row.Person)) rows[row.Person] = row;
            }
            return rows;
        }

        // "data:/bin/battle/..." -> "battle/..." (SwshGame.Read's paths)
        static string UnderBin(string path)
        {
            int bin = path.IndexOf("bin/", StringComparison.Ordinal);
            return bin >= 0 ? path.Substring(bin + 4) : path;
        }
    }
}
