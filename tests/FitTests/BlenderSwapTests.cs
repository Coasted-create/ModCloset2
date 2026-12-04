using System.Numerics;
using ModCloset2.Detect;
using ModCloset2.Fit;
using Xunit;

namespace ModCloset2.Tests;

public class BlenderSwapTests
{
    private static (byte[] Bytes, Vector3[] P, int[] T) Model()
    {
        var (p, t) = Shapes.Tube(0.15f, 1.0f, 1.3f, rings: 6, segments: 12);
        return (TinyModel.Write(p, t), p, t);
    }

    private static string Folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mc-blender-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void TheFolderHoldsThePieceTheBodyAndTheAddOn()
    {
        var (bytes, p, _) = Model();
        var body   = MdlReader.Read(TinyModel.Write(Shapes.Tube(0.14f, 0.9f, 1.3f, rings: 4, segments: 8).Positions, Shapes.Tube(0.14f, 0.9f, 1.3f, rings: 4, segments: 8).Triangles));
        var folder = Folder();
        BlenderSwap.Write(folder, bytes, new[] { body }, "Test · Body");
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(folder, BlenderSwap.Original)));
        var parts = BlenderSwap.Decode(File.ReadAllBytes(Path.Combine(folder, BlenderSwap.Piece)));
        Assert.Equal(2, parts.Count);
        Assert.False(parts[0].Reference);
        Assert.True(parts[1].Reference);
        Assert.Equal(p.Length, parts[0].Points.Length);
        Assert.Contains("Test · Body", File.ReadAllText(Path.Combine(folder, BlenderSwap.Opener)));
        Assert.Contains("def register", File.ReadAllText(Path.Combine(folder, BlenderSwap.AddOn)));
    }

    [Fact]
    public void SendingBackUnchangedChangesNothing()
    {
        var (bytes, _, _) = Model();
        var parts  = BlenderSwap.Weld(MdlReader.Read(bytes)).Select(w => new BlenderSwap.Part(w.Name, false, Enumerable.Range(0, w.Points.Length).ToArray(), w.Points, w.Triangles)).ToList();
        var back   = BlenderSwap.Decode(BlenderSwap.Encode(parts));
        var result = BlenderSwap.Apply(bytes, back);
        Assert.Equal(0, result.Moved);
        Assert.Equal(0, result.Dropped);
        Assert.Equal(bytes, result.Bytes);
    }

    [Fact]
    public void MovedPointsDeletedFacesAndNewFacesComeBack()
    {
        var (bytes, p, t) = Model();
        var w = BlenderSwap.Weld(MdlReader.Read(bytes))[0];

        // as Blender gives it back: its own order of points (reversed), one point moved out, the first two faces deleted,
        // and one new point with a new face
        var n      = w.Points.Length;
        var ids    = Enumerable.Range(0, n).Reverse().Append(-1).ToArray();
        var points = Enumerable.Range(0, n).Reverse().Select(i => i == 20 ? w.Points[i] * new Vector3(1.1f, 1, 1.1f) : w.Points[i]).Append(new Vector3(0, 2, 0)).ToArray();
        int At(int id) => n - 1 - id;
        var tris = new List<int>();
        for (var k = 6; k < w.Triangles.Length; ++k)
            tris.Add(At(w.Triangles[k]));
        tris.AddRange(new[] { At(0), At(1), n });
        var back = new BlenderSwap.Part(w.Name + "", false, ids, points, tris.ToArray());

        var result = BlenderSwap.Apply(bytes, new[] { back });
        Assert.Equal(1, result.Moved);
        Assert.Equal(2, result.Dropped);
        Assert.Equal(1, result.Added);
        Assert.Equal(1, result.NewPoints);
        Assert.InRange(result.MostMm, 14, 16);

        var model = MdlReader.Read(result.Bytes);
        var mesh  = model.Meshes[0];
        Assert.Equal(p[20].X * 1.1f, mesh.Positions[20 * 3], 4);
        Assert.Equal(p[21].X, mesh.Positions[21 * 3], 5);
        Assert.Equal(mesh.Indices[0], mesh.Indices[1]);
        Assert.Equal(mesh.Indices[3], mesh.Indices[5]);
        Assert.Equal(t[6], mesh.Indices[6]);

        // the new point is the mesh's last vertex, where Blender put it; the new face uses it
        Assert.Equal(p.Length + 1, mesh.VertexCount);
        Assert.Equal(2f, mesh.Positions[p.Length * 3 + 1], 5);
        Assert.Equal(new[] { 0, 1, p.Length }, mesh.Indices[t.Length..(t.Length + 3)]);
    }

    /// <summary> With MC_BLENDER_DIR set: writes a work folder there, to try the add-on in a real Blender by hand. </summary>
    [Fact]
    public void WritesAFolderToTryByHand()
    {
        if (Environment.GetEnvironmentVariable("MC_BLENDER_DIR") is not { Length: > 0 } dir)
            return;
        Directory.CreateDirectory(dir);
        var (bytes, _, _) = Model();
        var tube = Shapes.Tube(0.14f, 0.9f, 1.3f, rings: 4, segments: 8);
        BlenderSwap.Write(dir, bytes, new[] { MdlReader.Read(TinyModel.Write(tube.Positions, tube.Triangles)) }, "Tube · Body");
        if (File.Exists(Path.Combine(dir, "back.mcx.keep")))
        {
            var back   = BlenderSwap.Decode(File.ReadAllBytes(Path.Combine(dir, "back.mcx.keep")));
            var result = BlenderSwap.Apply(bytes, back);
            var mesh   = MdlReader.Read(result.Bytes).Meshes[0];
            File.WriteAllText(Path.Combine(dir, "result.txt"), $"{result.Moved} {result.Dropped} {result.Added} {result.Missing} {result.MostMm} new points {result.NewPoints} vertices {mesh.VertexCount} triangles {mesh.Indices.Length / 3}");
        }
    }

    [Fact]
    public void TheAddOnIsPython()
    {
        // the add-on's syntax, when a python is there to read it (Blender's own is checked by hand)
        var folder = Folder();
        var file   = Path.Combine(folder, "addon.py");
        File.WriteAllText(file, BlenderSwap.AddOnSource);
        File.WriteAllText(Path.Combine(folder, "open.py"), BlenderSwap.OpenerSource);
        foreach (var f in new[] { file, Path.Combine(folder, "open.py") })
        {
            System.Diagnostics.Process? run;
            try
            {
                run = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("python3", $"-m py_compile \"{f}\"") { RedirectStandardError = true });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return; // no python here
            }

            run!.WaitForExit();
            Assert.True(run.ExitCode == 0, run.StandardError.ReadToEnd());
        }
    }
}
