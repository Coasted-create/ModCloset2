using System.Numerics;
using ModCloset2.Detect;
using ModCloset2.Fit;
using Xunit;

namespace ModCloset2.Tests;

public class PosingTests
{
    private static readonly string[] Names = { "n_root", "j_ude_a_l" };
    private static readonly int[] Parents = { -1, 0 };

    private static Posing.Qs At(Vector3 t, Quaternion? r = null)
        => new(t, r ?? Quaternion.Identity, Vector3.One);

    private static ModelData Stick()
    {
        // two vertices: one on the root, one on the arm bone
        var mesh = new MeshData
        {
            Positions   = new[] { 0f, 0.5f, 0f, 0f, 2f, 0f },
            Indices     = new[] { 0, 1, 1 },
            BoneNames   = Names,
            BoneIndices = new byte[] { 0, 0, 0, 0, 1, 0, 0, 0 },
            Weights     = new[] { 1f, 0, 0, 0, 1f, 0, 0, 0 },
            Influences  = 4,
        };
        var model = new ModelData();
        model.Meshes.Add(mesh);
        return model;
    }

    [Fact]
    public void ThePoseAsMadeMovesNothing()
    {
        var reference = new[] { At(Vector3.Zero), At(Vector3.UnitY) };
        var now       = new[] { At(Vector3.Zero), At(Vector3.UnitY) };
        var posed     = Posing.Apply(Stick(), Posing.SkinMatrices(Names, Parents, reference, now));
        Assert.Equal(new[] { 0f, 0.5f, 0f, 0f, 2f, 0f }, posed.Meshes[0].Positions.Select(v => MathF.Round(v, 5)));
    }

    [Fact]
    public void ARaisedArmTakesItsVerticesAlong()
    {
        // the arm bone turned a quarter round the z axis where it starts (one up from the root)
        var reference = new[] { At(Vector3.Zero), At(Vector3.UnitY) };
        var now       = new[] { At(Vector3.Zero), At(Vector3.UnitY, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2)) };
        var posed     = Posing.Apply(Stick(), Posing.SkinMatrices(Names, Parents, reference, now)).Meshes[0].Positions;
        Assert.Equal(0.5f, posed[1], 4);  // the root's vertex stays
        Assert.Equal(-1f, posed[3], 4);   // the arm's swings out to the side
        Assert.Equal(1f, posed[4], 4);
    }

    [Fact]
    public void BonesThePoseDoesNotKnowStayPut()
    {
        var posed = Posing.Apply(Stick(), new Dictionary<string, Matrix4x4>());
        Assert.Equal(2f, posed.Meshes[0].Positions[4]);
    }
}
