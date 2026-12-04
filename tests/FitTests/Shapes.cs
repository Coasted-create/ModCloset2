using System.Numerics;

namespace ModCloset2.Tests;

/// <summary> Simple shapes standing in for bodies and clothes: open tubes around the y axis. </summary>
public static class Shapes
{
    /// <summary>
    /// An open tube from <paramref name="y0"/> up to <paramref name="y1"/>, its outside facing out. Triangles for which
    /// <paramref name="drop"/> says yes (by ring and segment) are left out, to cut holes.
    /// </summary>
    public static (Vector3[] Positions, int[] Triangles) Tube(float radius, float y0, float y1, int rings = 24, int segments = 48,
        Func<int, int, bool>? drop = null, Func<float, float>? radiusAt = null)
    {
        var p = new List<Vector3>();
        for (var r = 0; r <= rings; ++r)
        {
            var y = y0 + (y1 - y0) * r / rings;
            var rad = radiusAt?.Invoke(y) ?? radius;
            for (var s = 0; s < segments; ++s)
            {
                var a = MathF.Tau * s / segments;
                p.Add(new Vector3(MathF.Sin(a) * rad, y, MathF.Cos(a) * rad));
            }
        }

        var t = new List<int>();
        for (var r = 0; r < rings; ++r)
            for (var s = 0; s < segments; ++s)
            {
                if (drop?.Invoke(r, s) == true)
                    continue;
                int a = r * segments + s, b = r * segments + (s + 1) % segments;
                int c = a + segments, d = b + segments;
                // outward: (b - a) x (c - a) points away from the axis
                t.AddRange(new[] { a, b, c, b, d, c });
            }

        return (p.ToArray(), t.ToArray());
    }
}
