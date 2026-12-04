using System.Numerics;
using ModCloset2.Core;
using ModCloset2.Fit;
using Xunit;

namespace ModCloset2.Tests;

public class FitScanTests
{
    // A torso (the top's own slot) from the waist to the chest, legs (the slot beside) below it.
    private static FitMesh Torso()
        => Mesh(Shapes.Tube(0.14f, 1.00f, 1.30f));

    private static FitMesh Legs(float radius = 0.14f)
        => Mesh(Shapes.Tube(radius, 0.60f, 1.00f));

    private static FitMesh Mesh((Vector3[] P, int[] T) s)
        => FitMesh.Of(s.P, s.T);

    [Fact]
    public void WeldingKeepsATubeOpenOnlyAtItsEnds()
    {
        var tube  = Torso();
        var edges = FitScan.OpenEdges(tube);
        Assert.Equal(2 * 48, edges.Count);
    }

    [Fact]
    public void NearestPointIsOnTheSurface()
    {
        var tree = new TriangleTree(Torso());
        var hit  = tree.Nearest(new Vector3(0, 1.15f, 0.20f), 0.2f);
        Assert.NotNull(hit);
        Assert.InRange(hit!.Value.Distance, 0.055f, 0.065f);
        var n = tree.SmoothNormal(hit.Value.Triangle, hit.Value.Point);
        Assert.True(n.Z > 0.9f, "the normal points out");
    }

    [Fact]
    public void RayFindsTheTube()
    {
        var tree = new TriangleTree(Torso());
        var hit  = tree.Ray(new Vector3(0, 1.15f, 0), Vector3.UnitZ, 1);
        Assert.NotNull(hit);
        Assert.InRange(hit!.Value.T, 0.135f, 0.145f);
        Assert.Null(tree.Ray(new Vector3(0, 1.5f, 0), Vector3.UnitZ, 1));
    }

    [Fact]
    public void AGoodFitHasNoProblems()
    {
        // a little off the body, and over the legs' top by a few centimetres, as a top's hem is
        var piece = Mesh(Shapes.Tube(0.15f, 0.96f, 1.30f));
        var found = FitScan.Run(piece, Torso(), Legs());
        Assert.Empty(found);
    }

    [Fact]
    public void AHoleInThePieceIsAGap()
    {
        // a hole of 4 rings by 4 segments on the front, at chest height
        var piece = Mesh(Shapes.Tube(0.15f, 0.96f, 1.30f, drop: (r, s) => r is >= 14 and < 18 && s is >= 0 and < 4));
        var found = FitScan.Run(piece, Torso(), Legs());
        var gap   = Assert.Single(found);
        Assert.Equal(FitProblemKind.Gap, gap.Kind);
        Assert.All(gap.Where, p => Assert.True(p.Z > 0.05f, "the gap is at the front"));
    }

    [Fact]
    public void BodyPokingOutUnderTheHemShowsThrough()
    {
        // the piece goes down over the hips, but the hips of the body beside it are wider than the piece
        var piece = Mesh(Shapes.Tube(0.15f, 0.80f, 1.30f));
        var found = FitScan.Run(piece, Torso(), Legs(radius: 0.16f));
        Assert.Contains(found, f => f.Kind == FitProblemKind.BodyShowsThrough && f.SizeMm is > 5 and < 15);
    }

    [Fact]
    public void AnEdgeStandingOffTheBodyBesideIsASeamGap()
    {
        // the piece ends at the waist 1.5 cm away from the legs' body
        var piece = Mesh(Shapes.Tube(0.155f, 1.00f, 1.30f));
        var found = FitScan.Run(piece, Torso(), Legs());
        Assert.Contains(found, f => f.Kind == FitProblemKind.SeamGap && f.SizeMm is > 10 and < 20);
    }

    [Fact]
    public void SettingsPickTheOptionsThatAreOn()
    {
        var def = new Detect.ModDefinition();
        var g   = new Detect.GroupDef { Name = "Size", Type = "Single", DefaultSettings = 0 };
        g.Options.Add(new Detect.OptionDef { Name = "Small" });
        g.Options.Add(new Detect.OptionDef { Name = "Large" });
        def.Groups.Add(g);
        var picked = def.WithSettings(new Dictionary<string, List<string>> { ["Size"] = new() { "Large" } });
        Assert.Equal(1, picked.Groups[0].DefaultSettings);
        Assert.Equal(0, def.Groups[0].DefaultSettings);
    }
}

public class LooseClothTests
{
    // a skirt hanging from the game's skirt bones, or from the hips
    private static FitMesh Skirt(string bone, float radius)
    {
        var (p, t) = Shapes.Tube(radius, 0.70f, 1.00f);
        var mesh = new ModCloset2.Detect.MeshData
        {
            Positions   = p.SelectMany(v => new[] { v.X, v.Y, v.Z }).ToArray(),
            Indices     = t,
            BoneNames   = new[] { bone },
            Influences  = 1,
            BoneIndices = new byte[p.Length],
            Weights     = Enumerable.Repeat(1f, p.Length).ToArray(),
        };
        var model = new ModCloset2.Detect.ModelData();
        model.Meshes.Add(mesh);
        return FitMesh.From(model, 201);
    }

    [Theory]
    [InlineData("j_sk_f_a_l", FitProblemKind.LooseShowsThrough)]
    [InlineData("j_kosi", FitProblemKind.BodyShowsThrough)]
    public void ClippingOnLooseClothIsAWarning(string bone, FitProblemKind kind)
    {
        var legs   = FitMesh.Of(Shapes.Tube(0.14f, 0.50f, 1.10f).Positions, Shapes.Tube(0.14f, 0.50f, 1.10f).Triangles);
        var skirt  = Skirt(bone, 0.13f);
        var found  = FitScan.Run(skirt, FitMesh.Of(Array.Empty<Vector3>(), Array.Empty<int>()), legs);
        Assert.Contains(found, p => p.Kind == kind);
        Assert.DoesNotContain(found, p => p.Kind is FitProblemKind.LooseShowsThrough or FitProblemKind.BodyShowsThrough && p.Kind != kind);
    }
}
