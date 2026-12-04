using System.Numerics;
using ModCloset2.Core;

namespace ModCloset2.Fit;

// Pure code (no game, no Dalamud). Linked into tests/FitTests.

/// <summary> The numbers of the fit check, in metres. </summary>
public sealed record FitTuning
{
    public static readonly FitTuning Default = new();

    /// <summary>
    /// The numbers for a strictness: below 0 relaxed (only clear problems: twice the depths, more points), 0 the default,
    /// above 0 strict (half the depths, fewer points).
    /// </summary>
    public static FitTuning For(int strictness)
        => strictness switch
        {
            < 0 => Default with { ShowThrough = 0.004f, SeamGap = 0.012f, MinPoints = 10 },
            > 0 => Default with { ShowThrough = 0.0008f, SeamGap = 0.003f, MinPoints = 2 },
            _   => Default,
        };

    /// <summary> Your body must stand out of the piece by more than this to count as showing through. </summary>
    public float ShowThrough { get; init; } = 0.0015f;

    /// <summary> Only body within this of the piece's surface can show through it (farther: the piece does not reach there). </summary>
    public float ShowThroughReach { get; init; } = 0.03f;

    /// <summary> A ray from the body looks this far out for the piece, and this far in (the piece's own skin may sit inside your body). </summary>
    public float CoverOut { get; init; } = 0.30f;
    public float CoverIn { get; init; } = 0.04f;

    /// <summary> The body of the slots beside covers a spot when it is this close (the seams overlap a little). </summary>
    public float NeighbourCovers { get; init; } = 0.006f;

    /// <summary> An edge of the piece this far from the body beside it is a seam (farther: a hem that hangs free). </summary>
    public float SeamReach { get; init; } = 0.025f;

    /// <summary> A seam edge standing off the body by more than this shows a gap. </summary>
    public float SeamGap { get; init; } = 0.006f;

    /// <summary> Body this close to an open edge of the piece (a hem, a tucked-in end) is beside it, not through it. </summary>
    public float HemZone { get; init; } = 0.015f;

    /// <summary> A region needs this many points with a problem to be reported (single points are noise). </summary>
    public int MinPoints { get; init; } = 4;

    /// <summary> At most this many places are kept per problem (for marks). </summary>
    public int MaxPlaces { get; init; } = 256;
}

/// <summary>
/// The fit check itself: how a piece sits on the body the player wears, in the standing pose of the models.
/// <para>
/// When a piece is worn, the game does not draw your body's model of that slot: the piece brings its own skin. So the
/// body of the piece's own slot only says where the piece must cover, and the bodies of the slots beside it are what is
/// really drawn next to it. Three things are looked at:
/// </para>
/// <list type="number">
/// <item><b>Body shows through:</b> a point of a neighbouring slot's body (the hips under a top, the wrists under gloves)
/// that is in front of the piece's surface where the piece is right there.</item>
/// <item><b>Gaps:</b> a point of the piece's own slot's body with neither the piece nor its skin in front of it or just
/// under it, and no neighbouring body there either: you see through to nothing.</item>
/// <item><b>Seam gaps:</b> an open edge of the piece that ends near a neighbouring slot's body but stands off it.</item>
/// </list>
/// </summary>
public static class FitScan
{
    public static List<FitProblem> Run(FitMesh piece, FitMesh ownBody, FitMesh otherBodies, FitTuning? tuning = null, CancellationToken stop = default)
    {
        var t       = tuning ?? FitTuning.Default;
        var all     = new TriangleTree(piece);
        var cloth   = new TriangleTree(piece, i => !piece.SkinTriangle[i]);
        var others  = new TriangleTree(otherBodies);
        var found   = new List<(FitProblemKind Kind, BodyRegions Region, float Size, Vector3 At)>();

        ShowsThrough(cloth, otherBodies, t, found, stop);
        Gaps(all, others, ownBody, t, found, stop);
        SeamGaps(piece, otherBodies, others, t, found, stop);

        return found.GroupBy(f => (f.Kind, f.Region))
            .Where(g => g.Key.Region != BodyRegions.None && g.Count() >= t.MinPoints)
            .Select(g => new FitProblem(g.Key.Kind, g.Key.Region, g.Count(), g.Max(f => f.Size) * 1000f,
                Spread(g.Select(f => f.At).ToList(), t.MaxPlaces)))
            .OrderBy(p => p.Kind)
            .ThenByDescending(p => p.Points)
            .ToList();
    }

    private static void ShowsThrough(TriangleTree cloth, FitMesh body, FitTuning t, List<(FitProblemKind, BodyRegions, float, Vector3)> found, CancellationToken stop)
    {
        var depth = ShowThroughDepths(cloth, body, t, stop, out var loose);
        for (var i = 0; i < depth.Length; ++i)
            if (depth[i] > t.ShowThrough)
                found.Add((loose[i] ? FitProblemKind.LooseShowsThrough : FitProblemKind.BodyShowsThrough, body.Regions[i], depth[i], body.Positions[i]));
    }

    /// <summary>
    /// How far each point of the body stands out of the cloth (metres, 0 where it does not or is away from it, or beside
    /// the cloth's open edge: a hem, a tucked-in end).
    /// </summary>
    public static float[] ShowThroughDepths(TriangleTree cloth, FitMesh body, FitTuning t, CancellationToken stop)
        => ShowThroughDepths(cloth, body, t, stop, out _);

    /// <summary> As above, with whether the cloth there hangs from physics bones (<see cref="FitMesh.Loose"/>). </summary>
    public static float[] ShowThroughDepths(TriangleTree cloth, FitMesh body, FitTuning t, CancellationToken stop, out bool[] loose)
    {
        var depth = new float[body.Positions.Length];
        loose = new bool[body.Positions.Length];
        if (cloth.Count == 0)
            return depth;
        var edge = new PointGrid(OpenEdges(cloth.Mesh).SelectMany(e => new[] { e.A, e.B }).Distinct().Select(v => cloth.Mesh.Positions[v]), t.HemZone);
        for (var i = 0; i < body.Positions.Length; ++i)
        {
            if ((i & 1023) == 0)
                stop.ThrowIfCancellationRequested();
            var p = body.Positions[i];
            if (cloth.Nearest(p, t.ShowThroughReach) is not { } near)
                continue;
            if (edge.Within(near.Point, t.HemZone))
                continue;
            var n = cloth.SmoothNormal(near.Triangle, near.Point);
            var s = Vector3.Dot(p - near.Point, n);
            if (s > 0)
            {
                depth[i] = s;
                loose[i] = cloth.Mesh.LooseTriangle(near.Triangle);
            }
        }

        return depth;
    }

    private static void Gaps(TriangleTree piece, TriangleTree others, FitMesh body, FitTuning t, List<(FitProblemKind, BodyRegions, float, Vector3)> found, CancellationToken stop)
    {
        for (var i = 0; i < body.Positions.Length; ++i)
        {
            if ((i & 1023) == 0)
                stop.ThrowIfCancellationRequested();
            var p = body.Positions[i];
            var n = body.Normals[i];
            if (others.Nearest(p, t.NeighbourCovers) is not null)
                continue; // where the slots overlap, the body beside covers it
            if (piece.Ray(p - n * t.CoverIn, n, t.CoverIn + t.CoverOut) is not null)
                continue;
            // a loose piece (a skirt, a sleeve) may cover from a slant: look a little to the sides too
            if (Slanted(piece, p, n, t))
                continue;
            var size = piece.Nearest(p, 0.05f)?.Distance ?? 0.05f;
            found.Add((FitProblemKind.Gap, body.Regions[i], size, p));
        }
    }

    private static bool Slanted(TriangleTree piece, Vector3 p, Vector3 n, FitTuning t)
    {
        var side = MathF.Abs(n.Y) < 0.9f ? Vector3.Normalize(Vector3.Cross(n, Vector3.UnitY)) : Vector3.UnitX;
        var up   = Vector3.Cross(side, n);
        foreach (var d in new[] { side, -side, up, -up })
        {
            var dir = Vector3.Normalize(n + d * 0.6f);
            if (piece.Ray(p - n * 0.002f, dir, t.CoverOut) is not null)
                return true;
        }

        return false;
    }

    private static void SeamGaps(FitMesh piece, FitMesh otherBodies, TriangleTree others, FitTuning t, List<(FitProblemKind, BodyRegions, float, Vector3)> found, CancellationToken stop)
    {
        if (others.Count == 0)
            return;
        // where the body beside ends: a seam is where the piece's edge and that end meet
        var ends = new PointGrid(OpenEdges(otherBodies).SelectMany(e => new[] { e.A, e.B }).Distinct().Select(v => otherBodies.Positions[v]), t.HemZone);
        var seen = new HashSet<int>();
        foreach (var (a, b) in OpenEdges(piece))
            foreach (var v in new[] { a, b })
            {
                if (!seen.Add(v))
                    continue;
                if ((seen.Count & 255) == 0)
                    stop.ThrowIfCancellationRequested();
                var p = piece.Positions[v];
                if (others.Nearest(p, t.SeamReach) is not { } near || near.Distance <= t.SeamGap)
                    continue;
                // an edge that hangs over the middle of the body beside covers it; only one at its end leaves a gap
                if (ends.Within(near.Point, t.HemZone))
                    found.Add((FitProblemKind.SeamGap, piece.Regions[v], near.Distance, p));
            }
    }

    /// <summary> Edges used by one triangle only (the welded mesh's open edges), as corner pairs. </summary>
    public static List<(int A, int B)> OpenEdges(FitMesh mesh)
    {
        var count = new Dictionary<(int, int), int>();
        for (var t = 0; t < mesh.TriangleCount; ++t)
            for (var k = 0; k < 3; ++k)
            {
                var a = mesh.Triangles[t * 3 + k];
                var b = mesh.Triangles[t * 3 + (k + 1) % 3];
                var key = a < b ? (a, b) : (b, a);
                count[key] = count.GetValueOrDefault(key) + 1;
            }

        return count.Where(kv => kv.Value == 1).Select(kv => kv.Key).ToList();
    }

    /// <summary> At most <paramref name="max"/> of the places, spread evenly through the list. </summary>
    private static IReadOnlyList<Vector3> Spread(List<Vector3> all, int max)
    {
        if (all.Count <= max)
            return all;
        var step = all.Count / (float)max;
        return Enumerable.Range(0, max).Select(i => all[(int)(i * step)]).ToList();
    }
}

/// <summary> Points in a grid of cubes, for "is any of them within this distance". </summary>
public sealed class PointGrid
{
    private readonly float _cell;
    private readonly Dictionary<(int, int, int), List<Vector3>> _cells = new();

    public PointGrid(IEnumerable<Vector3> points, float cell)
    {
        _cell = MathF.Max(cell, 1e-4f);
        foreach (var p in points)
        {
            var k = Key(p);
            if (!_cells.TryGetValue(k, out var list))
                _cells[k] = list = new List<Vector3>();
            list.Add(p);
        }
    }

    private (int, int, int) Key(Vector3 p)
        => ((int)MathF.Floor(p.X / _cell), (int)MathF.Floor(p.Y / _cell), (int)MathF.Floor(p.Z / _cell));

    public bool Within(Vector3 p, float distance)
    {
        var (x, y, z) = Key(p);
        var r  = (int)MathF.Ceiling(distance / _cell);
        var d2 = distance * distance;
        for (var i = x - r; i <= x + r; ++i)
        for (var j = y - r; j <= y + r; ++j)
        for (var k = z - r; k <= z + r; ++k)
            if (_cells.TryGetValue((i, j, k), out var list))
                foreach (var q in list)
                    if (Vector3.DistanceSquared(p, q) <= d2)
                        return true;
        return false;
    }
}
