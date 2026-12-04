using System.Numerics;
using ModCloset2.Core;
using ModCloset2.Detect;
using ModCloset2.Fit;
using Xunit;

namespace ModCloset2.Tests;

public class HoleFillTests
{
    [Fact]
    public void AddingNothingKeepsTheFile()
    {
        var (p, t) = Shapes.Tube(0.15f, 1.0f, 1.3f, rings: 6, segments: 12);
        var bytes  = TinyModel.Write(p, t);
        Assert.Equal(bytes, MdlPatch.AddTriangles(bytes, new Dictionary<int, int[]>()));
    }

    [Fact]
    public void AddedTrianglesAreReadBack()
    {
        var (p, t) = Shapes.Tube(0.15f, 1.0f, 1.3f, rings: 6, segments: 12);
        var bytes  = TinyModel.Write(p, t);
        var copy   = MdlPatch.AddTriangles(bytes, new Dictionary<int, int[]> { [0] = new[] { 0, 1, 2 } });
        var mesh   = MdlReader.Read(copy).Meshes[0];
        Assert.Equal(t.Length + 24, mesh.Indices.Length); // one triangle, padded to 24 indices
        Assert.Equal(new[] { 0, 1, 2 }, mesh.Indices[t.Length..(t.Length + 3)]);
        Assert.Equal(t, mesh.Indices[..t.Length]);
        Assert.Equal(mesh.Indices.Length, mesh.SubMeshes.Single().Count);
        Assert.Equal(bytes.Length + 48, copy.Length);
    }

    [Fact]
    public void AHoleOverAGapIsClosed()
    {
        var torso = FitMesh.Of(Shapes.Tube(0.14f, 1.00f, 1.30f).Positions, Shapes.Tube(0.14f, 1.00f, 1.30f).Triangles);
        var legs  = FitMesh.Of(Shapes.Tube(0.14f, 0.60f, 1.00f).Positions, Shapes.Tube(0.14f, 0.60f, 1.00f).Triangles);
        var (p, t) = Shapes.Tube(0.15f, 0.96f, 1.30f, drop: (r, s) => r is >= 14 and < 18 && s is >= 0 and < 4);
        var bytes  = TinyModel.Write(p, t);
        var model  = MdlReader.Read(bytes);
        var gaps   = FitScan.Run(FitMesh.From(model, 201), torso, legs).Where(f => f.Kind == FitProblemKind.Gap).SelectMany(f => f.Where).ToList();
        Assert.NotEmpty(gaps);

        var fills = HoleFill.Find(model, gaps, torso.Positions.Concat(legs.Positions).ToList(), out var holes);
        Assert.Equal(1, holes);
        var after = MdlReader.Read(MdlPatch.AddTriangles(bytes, fills));
        var found = FitScan.Run(FitMesh.From(after, 201), torso, legs);
        Assert.DoesNotContain(found, f => f.Kind == FitProblemKind.Gap);

        // the new triangles face out, as the piece does
        var tree = new TriangleTree(FitMesh.From(after, 201));
        var hit  = tree.Nearest(new Vector3(0.03f, 1.15f, 0.16f), 0.05f)!.Value;
        Assert.True(tree.SmoothNormal(hit.Triangle, hit.Point).Z > 0.5f);
    }

    [Fact]
    public void TheBodyGoesThroughAnOpening()
    {
        // a sleeve's end (a ring round the arm) with a gap reported right at it: the arm goes through, so it stays open
        var (p, t) = Shapes.Tube(0.05f, 1.0f, 1.2f, rings: 4, segments: 16);
        var model  = MdlReader.Read(TinyModel.Write(p, t));
        var arm    = Shapes.Tube(0.04f, 0.8f, 1.4f, rings: 30, segments: 16).Positions;
        var gap    = new[] { new Vector3(0, 1.0f, 0.04f) };
        Assert.NotEmpty(HoleFill.Find(model, gap));
        Assert.Empty(HoleFill.Find(model, gap, arm));
    }

    [Fact]
    public void DoubleSidedClothHasAHoleOnEachSide()
    {
        // the same tube twice: outside facing out, and the inside (same places, turned round, normals facing in)
        Func<int, int, bool> hole = (r, s) => r is >= 14 and < 18 && s is >= 0 and < 4;
        var (p, t) = Shapes.Tube(0.15f, 0.96f, 1.30f, drop: hole);
        var n      = p.Length;
        var points = p.Concat(p).ToArray();
        var normals = p.Select(v => Vector3.Normalize(new Vector3(v.X, 0, v.Z))).Concat(p.Select(v => -Vector3.Normalize(new Vector3(v.X, 0, v.Z)))).ToArray();
        var tris   = t.Concat(Enumerable.Range(0, t.Length / 3).SelectMany(i => new[] { t[i * 3] + n, t[i * 3 + 2] + n, t[i * 3 + 1] + n })).ToArray();
        var model  = MdlReader.Read(TinyModel.Write(points, tris, normals: normals));
        Assert.Equal(6, HoleFill.Rings(model.Meshes[0]).Count); // both ends and the hole, on each side
        var fills = HoleFill.Find(model, new[] { new Vector3(0.03f, 1.15f, 0.14f) }, null, out var holes);
        Assert.Equal(2, holes);
    }

    [Fact]
    public void OpeningsAreNotHoles()
    {
        // the tube's own ends are rings too, but no gap is near them
        var (p, t) = Shapes.Tube(0.15f, 0.96f, 1.30f);
        var model  = MdlReader.Read(TinyModel.Write(p, t));
        Assert.Equal(2, HoleFill.Rings(model.Meshes[0]).Count);
        Assert.Empty(HoleFill.Find(model, new[] { new Vector3(0, 1.15f, 0.14f) }));
    }
}
