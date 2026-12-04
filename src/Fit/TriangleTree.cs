using System.Numerics;

namespace ModCloset2.Fit;

// Pure code (no game, no Dalamud). Linked into tests/FitTests.

/// <summary>
/// A bounding volume tree over a mesh's triangles, for the two questions the fit check asks thousands of times: which
/// point of the surface is nearest to a point, and where a ray first meets the surface. Built once per mesh (a body of
/// 60,000 triangles takes a few tens of milliseconds); queries only read it and may run on several threads.
/// </summary>
public sealed class TriangleTree
{
    private const int LeafSize = 6;

    private readonly Vector3[] _p;
    private readonly int[] _tris;
    private readonly int[] _order; // triangle numbers, grouped by leaf
    private readonly List<Node> _nodes = new();

    private struct Node
    {
        public Vector3 Min, Max;
        public int Left, Right; // children; -1 for a leaf
        public int Start, Count; // range of _order for a leaf
    }

    public FitMesh Mesh { get; }

    /// <summary> Builds the tree over the triangles <paramref name="take"/> says yes to (all when null). </summary>
    public TriangleTree(FitMesh mesh, Func<int, bool>? take = null)
    {
        Mesh  = mesh;
        _p    = mesh.Positions;
        _tris = mesh.Triangles;
        _order = Enumerable.Range(0, mesh.TriangleCount).Where(t => take?.Invoke(t) ?? true).ToArray();
        var centres = new Vector3[mesh.TriangleCount];
        foreach (var t in _order)
            centres[t] = (_p[_tris[t * 3]] + _p[_tris[t * 3 + 1]] + _p[_tris[t * 3 + 2]]) / 3f;
        if (_order.Length > 0)
            Build(0, _order.Length, centres);
    }

    public int Count
        => _order.Length;

    private int Build(int start, int count, Vector3[] centres)
    {
        var node = new Node { Min = new Vector3(float.MaxValue), Max = new Vector3(float.MinValue), Left = -1, Right = -1, Start = start, Count = count };
        var cMin = new Vector3(float.MaxValue);
        var cMax = new Vector3(float.MinValue);
        for (var i = start; i < start + count; ++i)
        {
            var t = _order[i];
            for (var k = 0; k < 3; ++k)
            {
                var p = _p[_tris[t * 3 + k]];
                node.Min = Vector3.Min(node.Min, p);
                node.Max = Vector3.Max(node.Max, p);
            }

            cMin = Vector3.Min(cMin, centres[t]);
            cMax = Vector3.Max(cMax, centres[t]);
        }

        var at = _nodes.Count;
        _nodes.Add(node);
        if (count <= LeafSize)
            return at;

        // split at the middle of the longest side of the centres' box
        var size = cMax - cMin;
        var axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        var mid  = Axis(cMin, axis) + Axis(size, axis) / 2;
        var i0   = start;
        var i1   = start + count - 1;
        while (i0 <= i1)
        {
            if (Axis(centres[_order[i0]], axis) < mid)
                ++i0;
            else
            {
                (_order[i0], _order[i1]) = (_order[i1], _order[i0]);
                --i1;
            }
        }

        var leftCount = i0 - start;
        if (leftCount == 0 || leftCount == count)
            leftCount = count / 2; // all centres in one place: split the list in two

        var left  = Build(start, leftCount, centres);
        var right = Build(start + leftCount, count - leftCount, centres);
        node       = _nodes[at];
        node.Left  = left;
        node.Right = right;
        _nodes[at] = node;
        return at;
    }

    private static float Axis(Vector3 v, int axis)
        => axis switch { 0 => v.X, 1 => v.Y, _ => v.Z };

    /// <summary> The nearest point of the surface within <paramref name="maxDistance"/>, or null. </summary>
    public (int Triangle, Vector3 Point, float Distance)? Nearest(Vector3 p, float maxDistance)
    {
        if (_order.Length == 0)
            return null;
        var bestD  = maxDistance * maxDistance;
        var bestT  = -1;
        var bestP  = Vector3.Zero;
        Span<int> stack = stackalloc int[64];
        var top    = 0;
        stack[top++] = 0;
        while (top > 0)
        {
            var n = _nodes[stack[--top]];
            if (BoxDistanceSquared(p, n.Min, n.Max) > bestD)
                continue;
            if (n.Left < 0)
            {
                for (var i = n.Start; i < n.Start + n.Count; ++i)
                {
                    var t = _order[i];
                    var q = ClosestOnTriangle(p, _p[_tris[t * 3]], _p[_tris[t * 3 + 1]], _p[_tris[t * 3 + 2]]);
                    var d = Vector3.DistanceSquared(p, q);
                    if (d < bestD)
                    {
                        bestD = d;
                        bestT = t;
                        bestP = q;
                    }
                }

                continue;
            }

            // the nearer child last, so it is looked at first
            var l = _nodes[n.Left];
            var r = _nodes[n.Right];
            var dl = BoxDistanceSquared(p, l.Min, l.Max);
            var dr = BoxDistanceSquared(p, r.Min, r.Max);
            if (top + 2 > stack.Length)
                continue; // deeper than any sane mesh: give up on this branch
            if (dl < dr)
            {
                stack[top++] = n.Right;
                stack[top++] = n.Left;
            }
            else
            {
                stack[top++] = n.Left;
                stack[top++] = n.Right;
            }
        }

        return bestT < 0 ? null : (bestT, bestP, MathF.Sqrt(bestD));
    }

    /// <summary> Where a ray first meets the surface (distance along the unit <paramref name="dir"/>), or null within <paramref name="maxT"/>. </summary>
    public (int Triangle, float T)? Ray(Vector3 origin, Vector3 dir, float maxT)
    {
        if (_order.Length == 0)
            return null;
        var inv   = new Vector3(1 / dir.X, 1 / dir.Y, 1 / dir.Z);
        var bestT = maxT;
        var best  = -1;
        Span<int> stack = stackalloc int[64];
        var top = 0;
        stack[top++] = 0;
        while (top > 0)
        {
            var n = _nodes[stack[--top]];
            if (!HitsBox(origin, inv, n.Min, n.Max, bestT))
                continue;
            if (n.Left < 0)
            {
                for (var i = n.Start; i < n.Start + n.Count; ++i)
                {
                    var t = _order[i];
                    if (HitTriangle(origin, dir, _p[_tris[t * 3]], _p[_tris[t * 3 + 1]], _p[_tris[t * 3 + 2]], out var at) && at < bestT)
                    {
                        bestT = at;
                        best  = t;
                    }
                }

                continue;
            }

            if (top + 2 > stack.Length)
                continue;
            stack[top++] = n.Left;
            stack[top++] = n.Right;
        }

        return best < 0 ? null : (best, bestT);
    }

    /// <summary> The unit normal of a triangle (by its winding), or zero for a degenerate one. </summary>
    public Vector3 FaceNormal(int t)
    {
        var a = _p[_tris[t * 3]];
        var n = Vector3.Cross(_p[_tris[t * 3 + 1]] - a, _p[_tris[t * 3 + 2]] - a);
        return n.LengthSquared() > 0 ? Vector3.Normalize(n) : Vector3.Zero;
    }

    /// <summary>
    /// The surface's normal at a point found by <see cref="Nearest"/>: the corners' normals weighted by where the point
    /// is. Unlike a face normal this does not flip at an edge or a corner, so "in front" and "behind" stay stable there.
    /// </summary>
    public Vector3 SmoothNormal(int t, Vector3 q)
    {
        int ia = _tris[t * 3], ib = _tris[t * 3 + 1], ic = _tris[t * 3 + 2];
        var (u, v, w) = Barycentric(q, _p[ia], _p[ib], _p[ic]);
        var n = Mesh.Normals[ia] * u + Mesh.Normals[ib] * v + Mesh.Normals[ic] * w;
        return n.LengthSquared() > 0 ? Vector3.Normalize(n) : FaceNormal(t);
    }

    private static float BoxDistanceSquared(Vector3 p, Vector3 min, Vector3 max)
    {
        var d = Vector3.Max(Vector3.Max(min - p, p - max), Vector3.Zero);
        return d.LengthSquared();
    }

    private static bool HitsBox(Vector3 o, Vector3 inv, Vector3 min, Vector3 max, float maxT)
    {
        var t1 = (min - o) * inv;
        var t2 = (max - o) * inv;
        var lo = Vector3.Min(t1, t2);
        var hi = Vector3.Max(t1, t2);
        var near = MathF.Max(MathF.Max(lo.X, lo.Y), MathF.Max(lo.Z, 0));
        var far  = MathF.Min(MathF.Min(hi.X, hi.Y), MathF.Min(hi.Z, maxT));
        return !(near > far) || float.IsNaN(near) || float.IsNaN(far);
    }

    /// <summary> Möller–Trumbore, both sides of the triangle. </summary>
    private static bool HitTriangle(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t)
    {
        t = 0;
        var e1  = b - a;
        var e2  = c - a;
        var p   = Vector3.Cross(d, e2);
        var det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-12f)
            return false;
        var inv = 1 / det;
        var s   = o - a;
        var u   = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1)
            return false;
        var q = Vector3.Cross(s, e1);
        var v = Vector3.Dot(d, q) * inv;
        if (v < 0 || u + v > 1)
            return false;
        t = Vector3.Dot(e2, q) * inv;
        return t > 0;
    }

    /// <summary> The point of triangle abc nearest to p (Ericson, Real-Time Collision Detection 5.1.5). </summary>
    public static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = p - a;
        var d1 = Vector3.Dot(ab, ap);
        var d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0)
            return a;
        var bp = p - b;
        var d3 = Vector3.Dot(ab, bp);
        var d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3)
            return b;
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
            return a + ab * (d1 / (d1 - d3));
        var cp = p - c;
        var d5 = Vector3.Dot(ab, cp);
        var d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6)
            return c;
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
            return a + ac * (d2 / (d2 - d6));
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
            return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
        var denom = 1 / (va + vb + vc);
        return a + ab * (vb * denom) + ac * (vc * denom);
    }

    /// <summary> Weights of a, b and c for a point on the triangle's plane. </summary>
    public static (float U, float V, float W) Barycentric(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var v0 = b - a;
        var v1 = c - a;
        var v2 = p - a;
        var d00 = Vector3.Dot(v0, v0);
        var d01 = Vector3.Dot(v0, v1);
        var d11 = Vector3.Dot(v1, v1);
        var d20 = Vector3.Dot(v2, v0);
        var d21 = Vector3.Dot(v2, v1);
        var den = d00 * d11 - d01 * d01;
        if (MathF.Abs(den) < 1e-20f)
            return (1, 0, 0);
        var v = (d11 * d20 - d01 * d21) / den;
        var w = (d00 * d21 - d01 * d20) / den;
        return (1 - v - w, v, w);
    }
}
