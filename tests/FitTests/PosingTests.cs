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

public class StandardPoseTests
{
    [Fact]
    public void SittingBringsTheThighsForward()
    {
        var skeleton = new StandardPoses.Skeleton(
            new[] { "n_root", "j_asi_a_l", "j_asi_c_l" },
            new[] { -1, 0, 1 },
            new[]
            {
                new Posing.Qs(Vector3.Zero, Quaternion.Identity, Vector3.One),
                new Posing.Qs(new Vector3(0.1f, 1f, 0), Quaternion.Identity, Vector3.One),
                new Posing.Qs(new Vector3(0, -0.45f, 0), Quaternion.Identity, Vector3.One),
            });
        var sitting = StandardPoses.All.First(p => p.Name == "Sitting").Turns;
        var skins   = StandardPoses.Make(skeleton, sitting);
        var thigh   = Vector3.Transform(new Vector3(0.1f, 0.8f, 0), skins["j_asi_a_l"]);
        Assert.InRange(thigh.Z, 0.19f, 0.21f);
        Assert.InRange(thigh.Y, 0.97f, 1f);
        // the shin hangs down again from the knee
        var shin = Vector3.Transform(new Vector3(0.1f, 0.35f, 0), skins["j_asi_c_l"]);
        Assert.True(shin.Y < 0.95f && shin.Z > 0.4f, shin.ToString());
        // a bone no turn reaches stays put
        Assert.True(skins["n_root"].IsIdentity);
    }
}
