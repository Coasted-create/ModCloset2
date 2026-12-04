using System.Numerics;
using ModCloset2.Core;

namespace ModCloset2.Fit;

// Pure code (no game, no Dalamud). Linked into tests/FitTests.

/// <summary>
/// How far each point of a piece moves, known at the piece's welded corners (LOD 0) and spread to any other point (the
/// lower levels of detail, the vertices shape keys swap in) from the corners near it.
/// </summary>
public sealed class DisplacementField
{
    private const float Reach = 0.03f;

    private readonly Dictionary<(int, int, int), Vector3> _exact = new();
    private readonly Dictionary<(int, int, int), List<(Vector3 P, Vector3 D)>> _cells = new();

    public DisplacementField(FitMesh mesh, Vector3[] moves)
        : this(mesh.Positions, moves)
    { }

    public DisplacementField(IReadOnlyList<Vector3> positions, IReadOnlyList<Vector3> moves)
    {
        for (var i = 0; i < positions.Count; ++i)
        {
            var p = positions[i];
            _exact[Weld(p)] = moves[i];
            var k = Cell(p);
            if (!_cells.TryGetValue(k, out var list))
                _cells[k] = list = new List<(Vector3, Vector3)>();
            list.Add((p, moves[i]));
        }
    }

    private static (int, int, int) Weld(Vector3 p)
        => ((int)MathF.Round(p.X / FitMesh.WeldDistance), (int)MathF.Round(p.Y / FitMesh.WeldDistance), (int)MathF.Round(p.Z / FitMesh.WeldDistance));

    private static (int, int, int) Cell(Vector3 p)
        => ((int)MathF.Floor(p.X / Reach), (int)MathF.Floor(p.Y / Reach), (int)MathF.Floor(p.Z / Reach));

    /// <summary> Where a point goes. </summary>
    public Vector3 Move(Vector3 p)
        => p + At(p);

    /// <summary> How far a point moves: its corner's own move, else the moves of the corners near it, nearer ones counting more. </summary>
    public Vector3 At(Vector3 p)
    {
        if (_exact.TryGetValue(Weld(p), out var d))
            return d;
        var (x, y, z) = Cell(p);
        var sum = Vector3.Zero;
        var w   = 0f;
        for (var i = x - 1; i <= x + 1; ++i)
        for (var j = y - 1; j <= y + 1; ++j)
        for (var k = z - 1; k <= z + 1; ++k)
            if (_cells.TryGetValue((i, j, k), out var list))
                foreach (var (q, m) in list)
                {
                    var dist = Vector3.Distance(p, q);
                    if (dist > Reach)
                        continue;
                    var wt = 1 / (dist * dist + 1e-8f);
                    sum += m * wt;
                    w   += wt;
                }

        return w > 0 ? sum / w : Vector3.Zero;
    }
}

/// <summary> The changes the fit check can make to a piece (plan phases 2 and 3). Each gives a move per welded corner. </summary>
public static class FitFix
{
    /// <summary>
    /// The automatic fix: where the body beside the piece shows through, the piece is pushed out over it along its own
    /// surface's normal (a little more than the body stands out, fading out around the place); where an edge stands off
    /// the body beside at a seam, the edge is pulled onto the body and the piece near it follows.
    /// </summary>
    public static Vector3[] Fix(FitMesh piece, FitMesh otherBodies, FitTuning? tuning = null, CancellationToken stop = default)
    {
        var t      = tuning ?? FitTuning.Default;
        var moves  = new Vector3[piece.Positions.Length];
        var size   = new float[piece.Positions.Length];
        var corners = new PointIndex(piece.Positions, 0.03f);
        var cloth  = new TriangleTree(piece, i => !piece.SkinTriangle[i]);
        const float radius = 0.025f, margin = 0.0015f;

        // 1. push out over the body that shows through
        if (cloth.Count > 0)
        {
            var edge = new PointGrid(FitScan.OpenEdges(piece).SelectMany(e => new[] { e.A, e.B }).Distinct().Select(v => piece.Positions[v]), t.HemZone);
            for (var i = 0; i < otherBodies.Positions.Length; ++i)
            {
                if ((i & 1023) == 0)
                    stop.ThrowIfCancellationRequested();
                var b = otherBodies.Positions[i];
                if (cloth.Nearest(b, t.ShowThroughReach) is not { } near || edge.Within(near.Point, t.HemZone))
                    continue;
                var n = cloth.SmoothNormal(near.Triangle, near.Point);
                var s = Vector3.Dot(b - near.Point, n);
                if (s <= t.ShowThrough)
                    continue;
                foreach (var c in corners.Near(near.Point, radius))
                {
                    if (piece.SkinCorner[c])
                        continue;
                    var amount = (s + margin) * Falloff(Vector3.Distance(piece.Positions[c], near.Point) / radius);
                    if (amount > size[c])
                    {
                        size[c]  = amount;
                        moves[c] = piece.Normals[c] * amount;
                    }
                }
            }
        }

        // 2. pull seams that stand off onto the body beside
        var others = new TriangleTree(otherBodies);
        if (others.Count > 0)
        {
            var ends = new PointGrid(FitScan.OpenEdges(otherBodies).SelectMany(e => new[] { e.A, e.B }).Distinct().Select(v => otherBodies.Positions[v]), t.HemZone);
            foreach (var v in FitScan.OpenEdges(piece).SelectMany(e => new[] { e.A, e.B }).Distinct())
            {
                var p = piece.Positions[v];
                if (others.Nearest(p, t.SeamReach) is not { } near || near.Distance <= t.SeamGap || !ends.Within(near.Point, t.HemZone))
                    continue;
                var pull = (near.Point - p) * ((near.Distance - 0.001f) / near.Distance);
                foreach (var c in corners.Near(p, 0.02f))
                {
                    var m = pull * Falloff(Vector3.Distance(piece.Positions[c], p) / 0.02f);
                    if (m.Length() > moves[c].Length())
                        moves[c] = m;
                }
            }
        }

        Smooth(piece, moves, 2);
        return moves;
    }

    /// <summary>
    /// Porting (plan phase 3): how the piece moves from the body it was made for (<paramref name="from"/>, the body's
    /// model of the piece's own slot) to <paramref name="to"/>. Each point of the old body gets the way to the new body
    /// (vertex to vertex when both bodies are the same mesh in another shape, as sizes of one body mod usually are; else
    /// to the nearest point of the new body); each point of the piece follows the old body's surface under it. Far from
    /// the body (a skirt's hem, a cape) the piece follows a little less.
    /// </summary>
    public static Vector3[] Port(FitMesh piece, FitMesh from, FitMesh to, CancellationToken stop = default)
    {
        var bodyMoves = BodyMoves(from, to, stop);
        Smooth(from, bodyMoves, 2);
        var tree  = new TriangleTree(from);
        var moves = new Vector3[piece.Positions.Length];
        for (var i = 0; i < piece.Positions.Length; ++i)
        {
            if ((i & 1023) == 0)
                stop.ThrowIfCancellationRequested();
            var p = piece.Positions[i];
            if (tree.Nearest(p, 0.30f) is not { } near)
                continue;
            int a = from.Triangles[near.Triangle * 3], b = from.Triangles[near.Triangle * 3 + 1], c = from.Triangles[near.Triangle * 3 + 2];
            var (u, v, w) = TriangleTree.Barycentric(near.Point, from.Positions[a], from.Positions[b], from.Positions[c]);
            var d = bodyMoves[a] * u + bodyMoves[b] * v + bodyMoves[c] * w;
            // close to the body the piece follows it fully; farther out a little less
            var follow = near.Distance <= 0.05f ? 1f : MathF.Max(0.5f, 1f - (near.Distance - 0.05f) / 0.40f);
            moves[i] = d * follow;
        }

        Smooth(piece, moves, 3);
        return moves;
    }

    /// <summary> Per corner of the old body: where it goes on the new body. </summary>
    public static Vector3[] BodyMoves(FitMesh from, FitMesh to, CancellationToken stop = default)
    {
        var moves = new Vector3[from.Positions.Length];
        if (SameMesh(from, to))
        {
            for (var i = 0; i < moves.Length; ++i)
                moves[i] = to.Positions[i] - from.Positions[i];
            return moves;
        }

        var tree = new TriangleTree(to);
        for (var i = 0; i < moves.Length; ++i)
        {
            if ((i & 1023) == 0)
                stop.ThrowIfCancellationRequested();
            var p = from.Positions[i];
            var n = from.Normals[i];
            // along the normal first (out or in): the new body's surface "over" this point; else simply the nearest point
            var outward = tree.Ray(p, n, 0.08f);
            var inward  = tree.Ray(p, -n, 0.08f);
            Vector3? hit = (outward, inward) switch
            {
                ({ } o, { } x) => o.T <= x.T ? p + n * o.T : p - n * x.T,
                ({ } o, null)  => p + n * o.T,
                (null, { } x)  => p - n * x.T,
                _              => tree.Nearest(p, 0.10f)?.Point,
            };
            moves[i] = hit is { } q ? q - p : Vector3.Zero;
        }

        return moves;
    }

    /// <summary> Two bodies are the same mesh in another shape: as many corners and the same triangles. </summary>
    public static bool SameMesh(FitMesh a, FitMesh b)
        => a.Positions.Length == b.Positions.Length && a.Triangles.AsSpan().SequenceEqual(b.Triangles);

    private static float Falloff(float x)
    {
        x = Math.Clamp(x, 0, 1);
        var s = 1 - x;
        return s * s * (3 - 2 * s);
    }

    /// <summary> Evens the moves out over the mesh's edges (each pass: half its own, half its neighbours' mean). </summary>
    public static void Smooth(FitMesh mesh, Vector3[] moves, int passes)
    {
        var neighbours = new List<int>[mesh.Positions.Length];
        for (var t = 0; t < mesh.TriangleCount; ++t)
            for (var k = 0; k < 3; ++k)
            {
                var a = mesh.Triangles[t * 3 + k];
                var b = mesh.Triangles[t * 3 + (k + 1) % 3];
                (neighbours[a] ??= new List<int>()).Add(b);
                (neighbours[b] ??= new List<int>()).Add(a);
            }

        var next = new Vector3[moves.Length];
        for (var pass = 0; pass < passes; ++pass)
        {
            for (var i = 0; i < moves.Length; ++i)
            {
                if (neighbours[i] is not { Count: > 0 } list)
                {
                    next[i] = moves[i];
                    continue;
                }

                var sum = Vector3.Zero;
                foreach (var j in list)
                    sum += moves[j];
                next[i] = moves[i] * 0.5f + sum / list.Count * 0.5f;
            }

            Array.Copy(next, moves, moves.Length);
        }
    }
}

/// <summary> Indices of points in a grid of cubes, for "which of them are within this distance". </summary>
public sealed class PointIndex
{
    private readonly Vector3[] _p;
    private readonly float _cell;
    private readonly Dictionary<(int, int, int), List<int>> _cells = new();

    public PointIndex(Vector3[] points, float cell)
    {
        _p    = points;
        _cell = cell;
        for (var i = 0; i < points.Length; ++i)
        {
            var k = Key(points[i]);
            if (!_cells.TryGetValue(k, out var list))
                _cells[k] = list = new List<int>();
            list.Add(i);
        }
    }

    private (int, int, int) Key(Vector3 p)
        => ((int)MathF.Floor(p.X / _cell), (int)MathF.Floor(p.Y / _cell), (int)MathF.Floor(p.Z / _cell));

    public IEnumerable<int> Near(Vector3 p, float distance)
    {
        var (x, y, z) = Key(p);
        var r  = (int)MathF.Ceiling(distance / _cell);
        var d2 = distance * distance;
        for (var i = x - r; i <= x + r; ++i)
        for (var j = y - r; j <= y + r; ++j)
        for (var k = z - r; k <= z + r; ++k)
            if (_cells.TryGetValue((i, j, k), out var list))
                foreach (var c in list)
                    if (Vector3.DistanceSquared(p, _p[c]) <= d2)
                        yield return c;
    }
}
