using System.Numerics;
using ModCloset2.Detect;
using ModCloset2.Fit;
using Xunit;

namespace ModCloset2.Tests;

public class MdlPatchTests
{
    private static (Vector3[] P, int[] T) Tube()
        => Shapes.Tube(0.15f, 1.0f, 1.3f, rings: 6, segments: 12);

    [Fact]
    public void TheTinyModelReadsBack()
    {
        var (p, t) = Tube();
        var model  = MdlReader.TryRead(TinyModel.Write(p, t), out var why);
        Assert.True(model is not null, why);
        var mesh = Assert.Single(model!.Meshes);
        Assert.Equal(p.Length, mesh.VertexCount);
        Assert.Equal(t.Length, mesh.Indices.Length);
        Assert.Equal(p[5].X, mesh.Positions[15], 5);
    }

    [Fact]
    public void MovingNothingChangesNothing()
    {
        var (p, t) = Tube();
        var bytes  = TinyModel.Write(p, t);
        var copy   = MdlPatch.Move(bytes, v => v);
        Assert.Equal(bytes, copy);
    }

    [Fact]
    public void MovedVerticesAreWrittenAndTheBoxGrows()
    {
        var (p, t) = Tube();
        var bytes  = TinyModel.Write(p, t);
        var copy   = MdlPatch.Move(bytes, v => v + new Vector3(v.X, 0, v.Z) * 0.1f);
        var model  = MdlReader.TryRead(copy, out _)!;
        var mesh   = model.Meshes[0];
        for (var i = 0; i < p.Length; ++i)
            Assert.Equal(p[i].X * 1.1f, mesh.Positions[i * 3], 4);
        Assert.True(model.BoundingBox[4] >= 0.15f * 1.1f - 1e-4f, "the box holds the moved vertices");
        Assert.Equal(bytes.Length, copy.Length);
        // the triangles are the same bytes
        Assert.Equal(bytes[^16..], copy[^16..]);
    }
}
