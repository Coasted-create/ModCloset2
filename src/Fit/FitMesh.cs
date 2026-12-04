using System.Numerics;
using ModCloset2.Core;
using ModCloset2.Detect;

namespace ModCloset2.Fit;

// Pure code (no game, no Dalamud): the fit check's view of a model. Linked into tests/FitTests.

/// <summary>
/// One model as the fit check sees it: every triangle of LOD 0 with its corners welded by position (a model splits a
/// vertex wherever its texture coordinates or normals jump; welded, an edge that only one triangle uses is a real edge of
/// the surface), and per welded corner its normal, whether it is bare skin, and the body region it is on.
/// </summary>
public sealed class FitMesh
{
    /// <summary> Corners closer than this are one (metres): a tenth of a millimetre. </summary>
    public const float WeldDistance = 1e-4f;

    public Vector3[] Positions { get; private init; } = Array.Empty<Vector3>();
    public Vector3[] Normals { get; private init; } = Array.Empty<Vector3>();

    /// <summary> Three corners per triangle, into <see cref="Positions"/>. </summary>
    public int[] Triangles { get; private init; } = Array.Empty<int>();

    /// <summary> Per triangle: it belongs to a mesh with a skin material (bare skin the garment carries). </summary>
    public bool[] SkinTriangle { get; private init; } = Array.Empty<bool>();

    /// <summary> Per corner: every triangle it is part of is skin. </summary>
    public bool[] SkinCorner { get; private init; } = Array.Empty<bool>();

    /// <summary>
    /// Per corner: it hangs mostly from the game's physics bones (a skirt's, a coat tail's, a ribbon's), so the game moves it
    /// with physics and pushes it off the body as you move.
    /// </summary>
    public bool[] Loose { get; private init; } = Array.Empty<bool>();

    /// <summary> Whether a bone is one the game moves with physics: skirt bones and the extra bones clothing hangs from. </summary>
    public static bool IsPhysicsBone(string bone)
        => bone.StartsWith("j_sk_", StringComparison.Ordinal)
        || bone.StartsWith("j_ex_", StringComparison.Ordinal) && !bone.StartsWith("j_ex_h", StringComparison.Ordinal) && !bone.StartsWith("j_ex_met", StringComparison.Ordinal);

    /// <summary> Whether a triangle hangs from physics bones (most of its corners do). </summary>
    public bool LooseTriangle(int t)
        => Loose.Length == Positions.Length
        && (Loose[Triangles[t * 3]] ? 1 : 0) + (Loose[Triangles[t * 3 + 1]] ? 1 : 0) + (Loose[Triangles[t * 3 + 2]] ? 1 : 0) >= 2;

    /// <summary> Per corner: the region of the body it is on. </summary>
    public BodyRegions[] Regions { get; private init; } = Array.Empty<BodyRegions>();

    /// <summary> Per corner: the corner in the model it was welded from (first mesh, first vertex). </summary>
    public (int Mesh, int Vertex)[] Origins { get; private init; } = Array.Empty<(int, int)>();

    public int TriangleCount
        => Triangles.Length / 3;

    /// <summary> Welds a decoded model. Meshes whose material passes <paramref name="skip"/> are left out. </summary>
    public static FitMesh From(ModelData model, int race, Func<string, bool>? skip = null)
        => From(new[] { model }, race, skip);

    /// <summary> Welds several models into one mesh (a body of four slots). </summary>
    public static FitMesh From(IReadOnlyList<ModelData> models, int race, Func<string, bool>? skip = null)
    {
        var index     = new Dictionary<(int, int, int), int>();
        var positions = new List<Vector3>();
        var origins   = new List<(int, int)>();
        var bones     = new List<string>();
        var loose     = new List<bool>();
        var tris      = new List<int>();
        var skinTris  = new List<bool>();
        var meshNo    = 0;
        foreach (var model in models)
            foreach (var mesh in model.Meshes)
            {
                var material = mesh.MaterialIndex < model.Materials.Count ? model.Materials[mesh.MaterialIndex] : string.Empty;
                var me       = meshNo++;
                if (skip?.Invoke(material) == true)
                    continue;

                var skin  = Geometry.IsSkinMaterial(material);
                var local = new int[mesh.VertexCount];
                for (var v = 0; v < mesh.VertexCount; ++v)
                {
                    var p   = new Vector3(mesh.Positions[v * 3], mesh.Positions[v * 3 + 1], mesh.Positions[v * 3 + 2]);
                    var key = Key(p);
                    if (!index.TryGetValue(key, out var at))
                    {
                        at = positions.Count;
                        index[key] = at;
                        positions.Add(p);
                        origins.Add((me, v));
                        bones.Add(MainBone(mesh, v));
                        loose.Add(LooseShare(mesh, v) > 0.5f);
                    }

                    local[v] = at;
                }

                for (var t = 0; t + 2 < mesh.Indices.Length; t += 3)
                {
                    int a = local[mesh.Indices[t]], b = local[mesh.Indices[t + 1]], c = local[mesh.Indices[t + 2]];
                    if (a == b || b == c || a == c)
                        continue; // collapsed by the weld
                    tris.Add(a);
                    tris.Add(b);
                    tris.Add(c);
                    skinTris.Add(skin);
                }
            }

        var pos     = positions.ToArray();
        var normals = new Vector3[pos.Length];
        var skinAll = new bool[pos.Length];
        var used    = new bool[pos.Length];
        Array.Fill(skinAll, true);
        for (var t = 0; t < skinTris.Count; ++t)
        {
            int a = tris[t * 3], b = tris[t * 3 + 1], c = tris[t * 3 + 2];
            var n = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]); // area weighted
            normals[a] += n;
            normals[b] += n;
            normals[c] += n;
            foreach (var k in new[] { a, b, c })
            {
                used[k] = true;
                if (!skinTris[t])
                    skinAll[k] = false;
            }
        }

        var regions = new BodyRegions[pos.Length];
        for (var i = 0; i < pos.Length; ++i)
        {
            normals[i] = normals[i].LengthSquared() > 0 ? Vector3.Normalize(normals[i]) : Vector3.UnitZ;
            if (!used[i])
                skinAll[i] = false;
            regions[i] = RegionOf(bones[i], pos[i], race);
        }

        return new FitMesh
        {
            Positions    = pos,
            Normals      = normals,
            Triangles    = tris.ToArray(),
            SkinTriangle = skinTris.ToArray(),
            SkinCorner   = skinAll,
            Regions      = regions,
            Origins      = origins.ToArray(),
            Loose        = loose.ToArray(),
        };
    }

    /// <summary> A plain mesh from positions and triangles (tests, tools). </summary>
    public static FitMesh Of(Vector3[] positions, int[] triangles, int race = 201)
    {
        var data = new MeshData
        {
            Positions = positions.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray(),
            Indices   = triangles,
        };
        var model = new ModelData();
        model.Meshes.Add(data);
        return From(model, race);
    }

    private static (int, int, int) Key(Vector3 p)
        => ((int)MathF.Round(p.X / WeldDistance), (int)MathF.Round(p.Y / WeldDistance), (int)MathF.Round(p.Z / WeldDistance));

    /// <summary> The bone with the largest weight on a vertex ("" when the mesh has no skinning). </summary>
    private static string MainBone(MeshData mesh, int v)
    {
        if (mesh.Influences == 0 || mesh.BoneNames.Length == 0)
            return string.Empty;
        var best = -1f;
        var bone = string.Empty;
        for (var j = 0; j < mesh.Influences; ++j)
        {
            var w = mesh.Weights[v * mesh.Influences + j];
            var i = mesh.BoneIndices[v * mesh.Influences + j];
            if (w > best && i < mesh.BoneNames.Length)
            {
                best = w;
                bone = mesh.BoneNames[i];
            }
        }

        return bone;
    }

    /// <summary> How much of a vertex's weight is on physics bones (0 to 1). </summary>
    private static float LooseShare(MeshData mesh, int v)
    {
        if (mesh.Influences == 0 || mesh.BoneNames.Length == 0)
            return 0;
        float on = 0, all = 0;
        for (var j = 0; j < mesh.Influences; ++j)
        {
            var w = mesh.Weights[v * mesh.Influences + j];
            var i = mesh.BoneIndices[v * mesh.Influences + j];
            all += w;
            if (i < mesh.BoneNames.Length && IsPhysicsBone(mesh.BoneNames[i]))
                on += w;
        }

        return all > 0 ? on / all : 0;
    }

    /// <summary> The region a corner is on: by its bone when the bone says, else by where it is. </summary>
    public static BodyRegions RegionOf(string bone, Vector3 p, int race)
    {
        var r = bone.Length > 0 ? BodyMap.OfBone(bone) : BodyMap.ByPosition;
        if (r == BodyMap.ByPosition)
            r = BodyMap.OfPosition(bone, p.X, p.Y, p.Z, race);
        return r == BodyMap.Away ? BodyRegions.None : r;
    }
}
