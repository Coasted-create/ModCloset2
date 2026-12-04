using System.Numerics;
using ModCloset2.Fit;
using Xunit;

namespace ModCloset2.Tests;

public class PortLearningTests
{
    private static FitMesh Mesh((Vector3[] P, int[] T) s)
        => FitMesh.Of(s.P, s.T);

    private static readonly FitMesh Small = Mesh(Shapes.Tube(0.14f, 0.8f, 1.5f));
    private static readonly FitMesh Large = Mesh(Shapes.Tube(0.16f, 0.8f, 1.5f));

    private static float Radial(Vector3 p)
        => MathF.Sqrt(p.X * p.X + p.Z * p.Z);

    // a person's port of a top from small to large: the body followed, and the waist (1.1 to 1.2) let out 1 cm more
    private static (FitMesh From, FitMesh To) HandMade()
    {
        var from  = Mesh(Shapes.Tube(0.15f, 1.0f, 1.3f));
        var plain = FitFix.Port(from, Small, Large);
        var to    = from.Positions.Select((p, i) =>
        {
            var q = p + plain[i];
            if (p.Y is > 1.1f and < 1.2f)
                q += Vector3.Normalize(new Vector3(p.X, 0, p.Z)) * 0.01f;
            return q;
        }).ToArray();
        return (from, FitMesh.Of(to, from.Triangles));
    }

    [Fact]
    public void LearnsWhatWasDoneBeyondFollowingTheBody()
    {
        var (from, to) = HandMade();
        var example = PortLearning.Learn(from, to, Small, Large);
        Assert.NotNull(example);
        Assert.Contains(example!.Corrections, c => c.Length() > 0.009f);
    }

    [Fact]
    public void AnotherPieceGetsTheSameCorrectionWhereItComesClose()
    {
        var (from, to) = HandMade();
        var example = PortLearning.Learn(from, to, Small, Large)!;
        // another top: other points, a little looser
        var piece = Mesh(Shapes.Tube(0.152f, 0.95f, 1.35f, rings: 30, segments: 40));
        var extra = PortLearning.Apply(piece, new[] { example });
        for (var i = 0; i < piece.Positions.Length; ++i)
        {
            var p   = piece.Positions[i];
            var out_ = Vector3.Dot(extra[i], Vector3.Normalize(new Vector3(p.X, 0, p.Z)));
            if (p.Y is > 1.12f and < 1.18f)
                Assert.InRange(out_, 0.006f, 0.012f);
            else if (p.Y is < 1.05f or > 1.25f)
                Assert.InRange(MathF.Abs(out_), 0, 0.002f);
        }
    }

    [Fact]
    public void AnotherDesignTeachesNothing()
    {
        var from = Mesh(Shapes.Tube(0.15f, 1.0f, 1.3f));
        var to   = FitMesh.Of(from.Positions.Select(p => p + new Vector3(0, 0.2f, 0)).ToArray(), from.Triangles);
        Assert.Null(PortLearning.Learn(from, to, Small, Large));
        var other = Mesh(Shapes.Tube(0.15f, 1.0f, 1.3f, rings: 10));
        Assert.Null(PortLearning.Learn(from, other, Small, Large));
    }

    [Fact]
    public void NothingIsLearnedFarAway()
    {
        var (from, to) = HandMade();
        var example = PortLearning.Learn(from, to, Small, Large)!;
        var skirt   = Mesh(Shapes.Tube(0.25f, 0.6f, 0.9f));
        Assert.All(PortLearning.Apply(skirt, new[] { example }), m => Assert.Equal(Vector3.Zero, m));
    }
}
