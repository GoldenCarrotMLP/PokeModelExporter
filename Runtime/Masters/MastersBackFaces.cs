using System;
using System.Collections.Generic;
using System.Numerics;

namespace PokeModelExporter.Masters
{
    // Whether a mesh may be drawn from behind, found out by looking. The game draws front faces alone; MastersPeople adds the back
    // faces of meshes without another side, so that one-layer cloth shows no holes. Some backs were never meant to be seen, though:
    //   - the outline shell round a nose (N, Steven, Lance, Professor Sycamore...): a hood over the face, inside out, painted with a
    //     dark line's colour, so that only its far side shows, as the nose's contour. With its back drawn it is a black nose.
    //   - a coat lying over its own lining a few millimetres off: its back fought with the lining for the same pixels.
    // So the body is drawn from all round in its rest pose into a small depth picture, the game's front faces and the backs we would
    // add: a back that stands less than a centimetre before something the game shows there hides it, one before nothing, or before
    // something farther, fills a hole. A mesh whose backs hide more than they fill keeps its front alone.
    // (Measured over the owner's 563 different bodies, 2026-12-24: hardly a mesh does both. A fifth of a second a body.)
    public static class MastersBackFaces
    {
        // How the game (Front, Both: a material it doesn't cull) or we (Added) draw a mesh.
        public enum Side { Front, Both, Added }

        public struct Seen
        {
            public float Hides, Fills; // square metres, over the thirty views
            public bool FrontOnly => Hides > Fills && Hides >= Least;
        }

        public const float Near = 0.01f;    // metres: what a back hides rather than stands before
        public const float Level = 0.0001f; // metres: two surfaces closer than this fight for the same pixels (a browser's depth picture is that coarse)
        public const float Least = 0.0015f; // under half a square centimetre a view nothing shows: left as it is
        const int Pixels = 512;             // the picture's side: the body's longest one
        static readonly float[] Heights = { -15, 10, 35 }, Turns = { 0, 30, 60, 90, 135, 180, 225, 270, 300, 330 }; // degrees

        public static Seen[] Look(Lmd lmd, IReadOnlyList<Lmd.Mesh> meshes, IReadOnlyList<Side> sides)
        {
            var seen = new Seen[meshes.Count];
            var places = new Vector3[meshes.Count][];
            Vector3 low = new Vector3(float.MaxValue), high = new Vector3(float.MinValue);
            var world = lmd?.BindWorld();
            int most = 0;
            for (int m = 0; m < meshes.Count; m++)
            {
                places[m] = AtRest(meshes[m], world);
                most = Math.Max(most, places[m].Length);
                foreach (var p in places[m]) { low = Vector3.Min(low, p); high = Vector3.Max(high, p); }
            }
            var size = high - low;
            float pixel = Math.Max(size.X, Math.Max(size.Y, size.Z)) * 1.05f / Pixels;
            if (!(pixel > 0) || float.IsInfinity(pixel)) return seen;
            var middle = (low + high) / 2;
            // The depth (towards the camera; MinValue: nothing) of what the game shows and of the nearest back we would add, and whose they are.
            float[] game = new float[Pixels * Pixels], added = new float[Pixels * Pixels];
            int[] shown = new int[Pixels * Pixels], whose = new int[Pixels * Pixels];
            var at = new Vector3[most];
            foreach (float height in Heights)
                foreach (float turn in Turns)
                {
                    float h = height * MathF.PI / 180, t = turn * MathF.PI / 180;
                    var towards = new Vector3(MathF.Sin(t) * MathF.Cos(h), MathF.Sin(h), MathF.Cos(t) * MathF.Cos(h));
                    var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, towards));
                    var up = Vector3.Cross(towards, right);
                    for (int i = 0; i < game.Length; i++) { game[i] = float.MinValue; added[i] = float.MinValue; }
                    for (int m = 0; m < meshes.Count; m++)
                    {
                        var place = places[m];
                        for (int v = 0; v < place.Length; v++)
                        {
                            var p = place[v] - middle;
                            at[v] = new Vector3(Vector3.Dot(p, right) / pixel + Pixels / 2f, Vector3.Dot(p, up) / pixel + Pixels / 2f, Vector3.Dot(p, towards));
                        }
                        var indices = meshes[m].Indices;
                        for (int i = 0; i + 2 < indices.Length; i += 3)
                        {
                            Vector3 a = at[indices[i]], b = at[indices[i + 1]], c = at[indices[i + 2]];
                            float area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y); // (over 0: counter-clockwise, its front)
                            if (Math.Abs(area) < 1e-6f || area < 0 && sides[m] == Side.Front) continue;
                            bool ours = area < 0 && sides[m] == Side.Added;
                            Fill(a, b, c, area, ours ? added : game, ours ? whose : shown, m);
                        }
                    }
                    for (int i = 0; i < game.Length; i++)
                    {
                        // (nothing behind it: MinValue, far away)
                        float before = added[i] - game[i];
                        if (added[i] == float.MinValue || before < -Level) continue;
                        // (level: its own mesh's front there is just its outline, where front and back meet; another mesh's would flicker with it)
                        if (before < Level && whose[i] == shown[i]) continue;
                        if (before < Near) seen[whose[i]].Hides += pixel * pixel;
                        else seen[whose[i]].Fills += pixel * pixel;
                    }
                }
            return seen;
        }

        static void Fill(Vector3 a, Vector3 b, Vector3 c, float area, float[] depth, int[] whose, int mesh)
        {
            int left = Math.Max(0, (int)MathF.Ceiling(Math.Min(a.X, Math.Min(b.X, c.X)) - 0.5f)), last = Math.Min(Pixels - 1, (int)MathF.Floor(Math.Max(a.X, Math.Max(b.X, c.X)) - 0.5f));
            int bottom = Math.Max(0, (int)MathF.Ceiling(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 0.5f)), top = Math.Min(Pixels - 1, (int)MathF.Floor(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - 0.5f));
            // (each corner's share and the depth change by the same step from pixel to pixel along a row; multiplied, not added up: a coat and
            // its lining lie closer than such a sum drifts)
            float stepA = (b.Y - c.Y) / area, stepB = (c.Y - a.Y) / area, stepZ = stepA * a.Z + stepB * b.Z - (stepA + stepB) * c.Z;
            for (int y = bottom; y <= top; y++)
            {
                float px = left + 0.5f, py = y + 0.5f;
                float wa = ((b.X - px) * (c.Y - py) - (c.X - px) * (b.Y - py)) / area, wb = ((c.X - px) * (a.Y - py) - (a.X - px) * (c.Y - py)) / area;
                float z = wa * a.Z + wb * b.Z + (1 - wa - wb) * c.Z;
                for (int k = 0, i = y * Pixels + left; k <= last - left; k++, i++)
                {
                    float u = wa + k * stepA, v = wb + k * stepB, d = z + k * stepZ;
                    if (u < 0 || v < 0 || u + v > 1 || d <= depth[i]) continue;
                    depth[i] = d;
                    whose[i] = mesh;
                }
            }
        }

        // The mesh as its skeleton rests: a few bodies bind their meshes in another pose (MastersPeople.BuildMeshes).
        static Vector3[] AtRest(Lmd.Mesh mesh, Dictionary<string, Matrix4x4> world)
        {
            if (world == null || mesh.Joints == null || mesh.Weights == null || mesh.Palette.Length == 0 || mesh.InverseBind.Length < mesh.Palette.Length) return mesh.Positions;
            var move = new Matrix4x4[mesh.Palette.Length];
            bool moved = false;
            for (int p = 0; p < move.Length; p++)
            {
                move[p] = world.TryGetValue(mesh.Palette[p], out var w) ? mesh.InverseBind[p] * w : Matrix4x4.Identity;
                moved |= (Vector3.Transform(Vector3.One, move[p]) - Vector3.One).Length() > 1e-3f;
            }
            if (!moved) return mesh.Positions;
            var at = new Vector3[mesh.Positions.Length];
            for (int v = 0; v < at.Length; v++)
            {
                float sum = 0;
                var p = Vector3.Zero;
                for (int k = v * 4; k < v * 4 + 4; k++)
                {
                    float w = Math.Max(0, mesh.Weights[k]);
                    if (w == 0 || mesh.Joints[k] >= move.Length) continue;
                    p += Vector3.Transform(mesh.Positions[v], move[mesh.Joints[k]]) * w;
                    sum += w;
                }
                at[v] = sum > 1e-6f ? p / sum : mesh.Positions[v];
            }
            return at;
        }
    }
}
