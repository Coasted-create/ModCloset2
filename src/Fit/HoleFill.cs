using System.Numerics;
using ModCloset2.Detect;

namespace ModCloset2.Fit;

// Pure code (no game, no Dalamud). Linked into tests/FitTests.

/// <summary>
/// Filling holes in a piece (plan phase 6): a hole is a small closed ring of open edges in one mesh of the piece, with
/// a gap the fit check found under it (so neck, waist and wrist openings, where the body goes through, are left open).
/// It is closed with triangles between the ring's own vertices: nothing new is added to the vertex buffers, only to the
/// index buffer (<see cref="MdlPatch.AddTriangles"/>).
/// </summary>
public static class HoleFill
{
    /// <summary> Rings longer than this (metres around) are openings, not holes. </summary>
    public const float MaxPerimeter = 0.40f;

    /// <summary> The triangles that close the holes near <paramref name="gaps"/>: file mesh → vertex indices. </summary>
    public static Dictionary<int, int[]> Find(ModelData model, IReadOnlyList<Vector3> gaps, IReadOnlyList<Vector3>? body = null)
        => Find(model, gaps, body, out _);

    /// <summary>
    /// As above, with how many holes are closed. <paramref name="body"/> (the body's points) tells openings from holes:
    /// the body goes through an opening (it is on both sides of the ring, inside it), and lies under a hole.
    /// </summary>
    public static Dictionary<int, int[]> Find(ModelData model, IReadOnlyList<Vector3> gaps, IReadOnlyList<Vector3>? body, out int holes)
    {
        var result = new Dictionary<int, int[]>();
        holes = 0;
        if (gaps.Count == 0)
            return result;
        foreach (var m in model.Meshes)
        {
            var material = m.MaterialIndex < model.Materials.Count ? model.Materials[m.MaterialIndex] : string.Empty;
            if (Geometry.IsSkinMaterial(material))
                continue;
            var tris = new List<int>();
            foreach (var ring in Rings(m))
            {
                var points    = ring.Select(v => P(m, v)).ToList();
                var perimeter = 0f;
                for (var i = 0; i < points.Count; ++i)
                    perimeter += Vector3.Distance(points[i], points[(i + 1) % points.Count]);
                if (perimeter > MaxPerimeter || ring.Count > 96)
                    continue;
                var centre = points.Aggregate(Vector3.Zero, (a, b) => a + b) / points.Count;
                var radius = points.Max(p => Vector3.Distance(p, centre));
                if (!gaps.Any(g => Vector3.Distance(g, centre) <= radius * 1.5f + 0.01f))
                    continue;
                if (body is not null && GoesThrough(points, centre, radius, body))
                    continue;
                tris.AddRange(Close(ring, points));
                ++holes;
            }

            if (tris.Count > 0)
                result[m.Source] = tris.ToArray();
        }

        return result;
    }

    /// <summary> The body is on both sides of the ring's plane, close to it and inside the ring's reach. </summary>
    private static bool GoesThrough(IReadOnlyList<Vector3> ring, Vector3 centre, float radius, IReadOnlyList<Vector3> body)
    {
        var normal = Vector3.Zero;
        for (var i = 0; i < ring.Count; ++i)
            normal += Vector3.Cross(ring[i] - centre, ring[(i + 1) % ring.Count] - centre);
        if (normal.LengthSquared() < 1e-14f)
            return false;
        normal = Vector3.Normalize(normal);
        bool above = false, below = false;
        foreach (var b in body)
        {
            var d = Vector3.Dot(b - centre, normal);
            if (MathF.Abs(d) > radius)
                continue;
            if ((b - centre - normal * d).Length() > radius * 0.8f)
                continue;
            if (d > 0.002f)
                above = true;
            else if (d < -0.002f)
                below = true;
            if (above && below)
                return true;
        }

        return false;
    }

    private static Vector3 N(MeshData m, int v)
        => new(m.Normals[v * 3], m.Normals[v * 3 + 1], m.Normals[v * 3 + 2]);

    private static Vector3 P(MeshData m, int v)
        => new(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);

    /// <summary>
    /// The rings of open edges of a mesh, as vertices of the mesh (one per place: the first vertex at it), in the order the
    /// triangles beside them go round. Rings that branch are left out.
    /// </summary>
    public static List<List<int>> Rings(MeshData m)
    {
        // one id per place (vertices split for UV seams or normals are one place)
        // one id per place and side: vertices split for UV seams or hard edges are one place, but the front and the back
        // of double-sided cloth (normals facing apart) are two, so a hole through both is two rings
        var index   = new Dictionary<(int, int, int), List<int>>();
        var first   = new List<int>();
        var id      = new int[m.VertexCount];
        var normals = m.Normals.Length >= m.VertexCount * 3;
        for (var v = 0; v < m.VertexCount; ++v)
        {
            var p   = P(m, v);
            var key = ((int)MathF.Round(p.X / FitMesh.WeldDistance), (int)MathF.Round(p.Y / FitMesh.WeldDistance), (int)MathF.Round(p.Z / FitMesh.WeldDistance));
            if (!index.TryGetValue(key, out var ids))
                index[key] = ids = new List<int>();
            var k = -1;
            foreach (var other in ids)
                if (!normals || Vector3.Dot(N(m, v), N(m, first[other])) > -0.2f)
                {
                    k = other;
                    break;
                }

            if (k < 0)
            {
                k = first.Count;
                first.Add(v);
                ids.Add(k);
            }

            id[v] = k;
        }

        // directed edges; an edge is open when no triangle has it either way round more than once in all
        var uses = new Dictionary<(int, int), int>();
        var directed = new List<(int A, int B)>();
        for (var t = 0; t + 2 < m.Indices.Length; t += 3)
        {
            int a = id[m.Indices[t]], b = id[m.Indices[t + 1]], c = id[m.Indices[t + 2]];
            if (a == b || b == c || a == c)
                continue;
            foreach (var (x, y) in new[] { (a, b), (b, c), (c, a) })
            {
                var key = x < y ? (x, y) : (y, x);
                uses[key] = uses.GetValueOrDefault(key) + 1;
                directed.Add((x, y));
            }
        }

        var next = new Dictionary<int, int>();
        var bad  = new HashSet<int>();
        foreach (var (a, b) in directed)
        {
            if (uses[a < b ? (a, b) : (b, a)] != 1)
                continue;
            if (!next.TryAdd(a, b))
                bad.Add(a);
        }

        var rings = new List<List<int>>();
        var seen  = new HashSet<int>();
        foreach (var start in next.Keys)
        {
            if (seen.Contains(start))
                continue;
            var ring = new List<int>();
            var at   = start;
            var ok   = true;
            while (seen.Add(at))
            {
                if (bad.Contains(at) || !next.TryGetValue(at, out var to))
                {
                    ok = false;
                    break;
                }

                ring.Add(at);
                at = to;
            }

            if (ok && at == start && ring.Count >= 3)
                rings.Add(ring.Select(k => first[k]).ToList());
        }

        return rings;
    }

    /// <summary>
    /// Triangles that close a ring (ear by ear, in the plane the ring lies in most), turned so that each of the ring's edges
    /// is met the other way round from the triangle beside it.
    /// </summary>
    public static List<int> Close(IReadOnlyList<int> ring, IReadOnlyList<Vector3> points)
    {
        // the ring's normal (Newell) and a plane to work in
        var normal = Vector3.Zero;
        for (var i = 0; i < points.Count; ++i)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            normal += new Vector3((a.Y - b.Y) * (a.Z + b.Z), (a.Z - b.Z) * (a.X + b.X), (a.X - b.X) * (a.Y + b.Y));
        }

        var tris = new List<int>();
        if (normal.LengthSquared() < 1e-14f)
        {
            // flat to nothing: a fan
            for (var i = 1; i + 1 < ring.Count; ++i)
                tris.AddRange(new[] { ring[0], ring[i + 1], ring[i] });
            return tris;
        }

        normal = Vector3.Normalize(normal);
        var u    = Vector3.Normalize(Vector3.Cross(MathF.Abs(normal.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY, normal));
        var w    = Vector3.Cross(normal, u);
        var flat = points.Select(p => new Vector2(Vector3.Dot(p, u), Vector3.Dot(p, w))).ToList();
        var left = Enumerable.Range(0, ring.Count).ToList();

        static float Cross(Vector2 a, Vector2 b, Vector2 c)
            => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        var guard = ring.Count * ring.Count;
        while (left.Count > 3 && guard-- > 0)
        {
            var cut = false;
            for (var i = 0; i < left.Count; ++i)
            {
                int ia = left[(i + left.Count - 1) % left.Count], ib = left[i], ic = left[(i + 1) % left.Count];
                Vector2 a = flat[ia], b = flat[ib], c = flat[ic];
                if (Cross(a, b, c) <= 1e-12f)
                    continue; // not convex here (the ring goes round counter-clockwise about its normal)
                var inside = false;
                foreach (var j in left)
                {
                    if (j == ia || j == ib || j == ic)
                        continue;
                    var p = flat[j];
                    if (Cross(a, b, p) >= 0 && Cross(b, c, p) >= 0 && Cross(c, a, p) >= 0)
                    {
                        inside = true;
                        break;
                    }
                }

                if (inside)
                    continue;
                tris.AddRange(new[] { ring[ia], ring[ic], ring[ib] });
                left.RemoveAt(i);
                cut = true;
                break;
            }

            if (!cut)
                break;
        }

        // what is left (three corners, or a ring the ears could not take apart): a fan
        for (var i = 1; i + 1 < left.Count; ++i)
            tris.AddRange(new[] { ring[left[0]], ring[left[i + 1]], ring[left[i]] });
        return tris;
    }
}
