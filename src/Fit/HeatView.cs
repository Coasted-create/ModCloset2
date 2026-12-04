using System.Numerics;
using ModCloset2.Photo;

namespace ModCloset2.Fit;

// Pure code (no game, no Dalamud). Linked into tests/FitTests.

/// <summary>
/// A picture of a piece on the body you wear, turned to any side, with clipping as a heat map (the in-plugin 3D view):
/// the piece is coloured where your body stands out of it (yellow to red, by how far) and where it stands far off the
/// body (blue); the body is drawn in a skin tone. Drawn with the photo studio's rasteriser, looked at straight on
/// (no perspective), lit from the front.
/// </summary>
public static class HeatView
{
    private static readonly Vector3 Cloth = new(0.78f, 0.74f, 0.84f), Skin = new(0.80f, 0.62f, 0.52f), Background = new(0.09f, 0.067f, 0.11f);

    /// <summary>
    /// How much each corner of the piece clips: metres it goes into the body (above 0), or -1 far off the body. Cloth that
    /// faces the body (the inside of double-sided cloth) is left at 0.
    /// </summary>
    public static float[] Heat(FitMesh piece, FitMesh body)
    {
        var heat = new float[piece.Positions.Length];
        if (body.TriangleCount == 0)
            return heat;
        var tree = new TriangleTree(body);
        for (var i = 0; i < heat.Length; ++i)
        {
            if (tree.Nearest(piece.Positions[i], 0.04f) is not { } near)
            {
                heat[i] = -1;
                continue;
            }

            // into the body: behind the body's surface, by the body's own normal
            var s = Vector3.Dot(near.Point - piece.Positions[i], tree.SmoothNormal(near.Triangle, near.Point));
            heat[i] = s > 0 ? s : 0;
        }

        return heat;
    }

    private static Vector3 HeatColour(float h)
    {
        if (h < 0)
            return new Vector3(0.55f, 0.68f, 0.92f);
        if (h <= 0.002f)
            return Cloth;
        var t = Math.Clamp((h - 0.0015f) / 0.01f, 0, 1);
        return Vector3.Lerp(new Vector3(0.98f, 0.85f, 0.35f), new Vector3(0.95f, 0.22f, 0.25f), t);
    }

    /// <summary> RGBA pixels (<paramref name="width"/> × <paramref name="height"/>) of the piece on the body, turned <paramref name="yawDegrees"/> about the up axis. </summary>
    public static byte[] Render(FitMesh piece, FitMesh body, float yawDegrees, int width, int height, FitTuning? tuning = null)
    {
        tuning ??= FitTuning.For(0);
        var heat   = Heat(piece, body);
        var poking = FitScan.ShowThroughDepths(new TriangleTree(piece, t => t >= piece.SkinTriangle.Length || !piece.SkinTriangle[t]), body, tuning, CancellationToken.None);
        var turn   = Matrix4x4.CreateRotationY(yawDegrees * MathF.PI / 180);
        var colour = new Vector3[width * height];
        var depth  = new float[width * height];
        Array.Fill(colour, Background);

        // framed on the piece (with a little of the body around it)
        var min = piece.Positions.Select(p => Vector3.Transform(p, turn)).Aggregate(new Vector3(float.MaxValue), Vector3.Min);
        var max = piece.Positions.Select(p => Vector3.Transform(p, turn)).Aggregate(new Vector3(float.MinValue), Vector3.Max);
        if (piece.Positions.Length == 0)
            return Encode(colour, width, height);
        var size   = max - min;
        var margin = 0.08f * MathF.Max(size.X, size.Y) + 0.02f;
        min -= new Vector3(margin);
        max += new Vector3(margin);
        var scale  = MathF.Min(width / MathF.Max(max.X - min.X, 1e-3f), height / MathF.Max(max.Y - min.Y, 1e-3f));
        var centre = (min + max) / 2;

        Vector3 Screen(Vector3 p)
        {
            var q = Vector3.Transform(p, turn);
            return new Vector3(width / 2f + (q.X - centre.X) * scale, height / 2f - (q.Y - centre.Y) * scale, q.Z);
        }

        void Draw(FitMesh mesh, Func<int, Vector3> colourOf)
        {
            var screen = mesh.Positions.Select(Screen).ToArray();
            var light  = Vector3.Normalize(new Vector3(-0.3f, 0.4f, 1f));
            for (var t = 0; t < mesh.TriangleCount; ++t)
            {
                int a = mesh.Triangles[t * 3], b = mesh.Triangles[t * 3 + 1], c = mesh.Triangles[t * 3 + 2];
                var n = Vector3.Cross(screen[b] - screen[a], screen[c] - screen[a]);
                // lit by the triangle's own normal (either side: cloth is seen from inside too)
                var face   = Vector3.Cross(mesh.Positions[b] - mesh.Positions[a], mesh.Positions[c] - mesh.Positions[a]);
                var normal = face.LengthSquared() > 0 ? Vector3.TransformNormal(Vector3.Normalize(face), turn) : Vector3.UnitZ;
                var shade  = 0.35f + 0.65f * MathF.Abs(Vector3.Dot(normal, light));
                var sink   = new Sink
                {
                    Colour = colour, Depth = depth, Width = width,
                    A = colourOf(a) * shade, B = colourOf(b) * shade, C = colourOf(c) * shade,
                };
                var tri = new ScreenTriangle(new Vector2(screen[a].X, screen[a].Y), new Vector2(screen[b].X, screen[b].Y), new Vector2(screen[c].X, screen[c].Y),
                    1 / (10 - screen[a].Z), 1 / (10 - screen[b].Z), 1 / (10 - screen[c].Z));
                if (MathF.Abs(n.Z) > 1e-9f)
                    Rasteriser.Fill(tri, width, height, ref sink);
            }
        }

        Draw(body, i => poking[i] > tuning.ShowThrough ? HeatColour(poking[i]) : Skin);
        Draw(piece, i => piece.SkinCorner[i] ? Skin : HeatColour(heat[i]));
        return Encode(colour, width, height);
    }

    private static byte[] Encode(Vector3[] colour, int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < colour.Length; ++i)
        {
            var c = Vector3.Clamp(colour[i], Vector3.Zero, Vector3.One) * 255;
            rgba[i * 4]     = (byte)c.X;
            rgba[i * 4 + 1] = (byte)c.Y;
            rgba[i * 4 + 2] = (byte)c.Z;
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }

    private struct Sink : IPixelSink
    {
        public Vector3[] Colour;
        public float[] Depth;
        public int Width;
        public Vector3 A, B, C;

        public void Pixel(int x, int y, float invZ, float w0, float w1)
        {
            var at = y * Width + x;
            if (invZ <= Depth[at])
                return;
            Depth[at]  = invZ;
            Colour[at] = A * w0 + B * w1 + C * (1 - w0 - w1);
        }
    }
}
