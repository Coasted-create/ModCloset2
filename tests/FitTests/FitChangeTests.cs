using System.Numerics;
using ModCloset2.Core;
using ModCloset2.Fit;
using Xunit;

namespace ModCloset2.Tests;

public class FitChangeTests
{
    private static FitMesh Mesh((Vector3[] P, int[] T) s)
        => FitMesh.Of(s.P, s.T);

    private static FitMesh Moved(FitMesh m, Vector3[] moves)
    {
        var p = m.Positions.Select((v, i) => v + moves[i]).ToArray();
        return FitMesh.Of(p, m.Triangles);
    }

    private static float MeanRadius(FitMesh m, float y0, float y1)
        => m.Positions.Where(p => p.Y > y0 && p.Y < y1).Average(p => MathF.Sqrt(p.X * p.X + p.Z * p.Z));

    [Fact]
    public void TheFixPushesThePieceOutOverTheBody()
    {
        var torso = Mesh(Shapes.Tube(0.14f, 1.00f, 1.30f));
        var legs  = Mesh(Shapes.Tube(0.16f, 0.60f, 1.00f));
        var piece = Mesh(Shapes.Tube(0.15f, 0.80f, 1.30f));
        Assert.Contains(FitScan.Run(piece, torso, legs), f => f.Kind == FitProblemKind.BodyShowsThrough);

        var moves = FitFix.Fix(piece, legs);
        var after = Moved(piece, moves);
        Assert.DoesNotContain(FitScan.Run(after, torso, legs), f => f.Kind == FitProblemKind.BodyShowsThrough && f.SizeMm > 3);
        // the chest, far from the hips, stays where it was
        Assert.Equal(0.15f, MeanRadius(after, 1.25f, 1.30f), 3);
    }

    [Fact]
    public void AGoodFitIsLeftAlone()
    {
        var legs  = Mesh(Shapes.Tube(0.14f, 0.60f, 1.00f));
        var piece = Mesh(Shapes.Tube(0.15f, 0.96f, 1.30f));
        var moves = FitFix.Fix(piece, legs);
        Assert.All(moves, m => Assert.True(m.Length() < 1e-4f));
    }

    [Fact]
    public void PortingToTheSameMeshInAnotherSizeFollowsTheBody()
    {
        var from  = Mesh(Shapes.Tube(0.14f, 0.80f, 1.30f));
        var to    = Mesh(Shapes.Tube(0.17f, 0.80f, 1.30f));
        Assert.True(FitFix.SameMesh(from, to));
        var piece = Mesh(Shapes.Tube(0.15f, 0.90f, 1.25f, rings: 10, segments: 30));
        var after = Moved(piece, FitFix.Port(piece, from, to));
        Assert.Equal(0.18f, MeanRadius(after, 1.0f, 1.15f), 2);
    }

    [Fact]
    public void PortingToAnotherMeshFindsItsSurface()
    {
        var from  = Mesh(Shapes.Tube(0.17f, 0.80f, 1.30f));
        var to    = Mesh(Shapes.Tube(0.14f, 0.80f, 1.30f, rings: 17, segments: 40));
        Assert.False(FitFix.SameMesh(from, to));
        var piece = Mesh(Shapes.Tube(0.18f, 0.90f, 1.25f, rings: 10, segments: 30));
        var after = Moved(piece, FitFix.Port(piece, from, to));
        Assert.Equal(0.15f, MeanRadius(after, 1.0f, 1.15f), 2);
    }

    [Fact]
    public void TheFieldMovesOtherPointsLikeTheCornersNearThem()
    {
        var piece = Mesh(Shapes.Tube(0.15f, 1.0f, 1.3f));
        var moves = piece.Positions.Select(p => new Vector3(p.X, 0, p.Z) * 0.1f).ToArray();
        var field = new DisplacementField(piece, moves);
        Assert.Equal(piece.Positions[7] + moves[7], field.Move(piece.Positions[7]));
        // a point between corners (a lower level of detail's vertex) moves about as much as they do
        var between = (piece.Positions[7] + piece.Positions[8]) / 2;
        Assert.InRange(field.At(between).Length(), 0.013f, 0.016f);
    }

    [Theory]
    [InlineData("Rue L", "l")]
    [InlineData("RueM", "m")]
    [InlineData("[Rue] Large", "l")]
    [InlineData("Small Top", "s")]
    [InlineData("Bibo+", "")]
    public void SizesAreReadFromNames(string text, string size)
        => Assert.Equal(size, FitChecker.SizeOf(text));
}
