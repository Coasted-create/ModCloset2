using System.Numerics;
using ModCloset2.Detect;

namespace ModCloset2.Fit;

// Pure code (no game, no Dalamud). Linked into tests/FitTests.

/// <summary>
/// A model put in a pose (plan phase 5): each vertex moved by the bones it is weighted to, as the game skins it. The
/// pose is a skin matrix per bone name: from where the bone is in the model as made (its bind pose) to where it is now
/// (row vectors: <c>v * matrix</c>).
/// </summary>
public static class Posing
{
    /// <summary> A bone's place as translation, rotation and scale. </summary>
    public readonly record struct Qs(Vector3 Translation, Quaternion Rotation, Vector3 Scale)
    {
        public Matrix4x4 Matrix
            => Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Translation);
    }

    /// <summary>
    /// The skin matrices of a skeleton: its bones' names, parents (-1 for a root), the pose as made (each bone relative to
    /// its parent) and the pose now (each bone in model space). Bones whose matrices are not finite are left out.
    /// </summary>
    public static Dictionary<string, Matrix4x4> SkinMatrices(IReadOnlyList<string> names, IReadOnlyList<int> parents,
        IReadOnlyList<Qs> reference, IReadOnlyList<Qs> now)
    {
        var count = Math.Min(Math.Min(names.Count, parents.Count), Math.Min(reference.Count, now.Count));
        var bind  = new Matrix4x4[count];
        var done  = new bool[count];
        var map   = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);

        Matrix4x4 Bind(int b, int depth)
        {
            if (done[b])
                return bind[b];
            var local = reference[b].Matrix;
            var p     = parents[b];
            bind[b] = p >= 0 && p < count && p != b && depth < 256 ? local * Bind(p, depth + 1) : local;
            done[b] = true;
            return bind[b];
        }

        for (var b = 0; b < count; ++b)
        {
            if (names[b].Length == 0 || map.ContainsKey(names[b]))
                continue;
            if (!Matrix4x4.Invert(Bind(b, 0), out var inverse))
                continue;
            var skin = inverse * now[b].Matrix;
            if (float.IsFinite(skin.M11) && float.IsFinite(skin.M41) && float.IsFinite(skin.M42) && float.IsFinite(skin.M43))
                map[names[b]] = skin;
        }

        return map;
    }

    /// <summary>
    /// A copy of the model with every vertex skinned by the pose. A vertex whose bones the pose does not know keeps the
    /// part of its weight on them in place.
    /// </summary>
    public static ModelData Apply(ModelData model, IReadOnlyDictionary<string, Matrix4x4> pose)
    {
        var copy = new ModelData { Version = model.Version, BoundingBox = model.BoundingBox };
        copy.Bones.AddRange(model.Bones);
        copy.Materials.AddRange(model.Materials);
        copy.Attributes.AddRange(model.Attributes);
        copy.Shapes.AddRange(model.Shapes);
        foreach (var m in model.Meshes)
        {
            var positions = (float[])m.Positions.Clone();
            var k         = m.Influences;
            if (k > 0 && m.Weights.Length >= m.VertexCount * k && m.BoneIndices.Length >= m.VertexCount * k)
            {
                var skins = m.BoneNames.Select(n => pose.TryGetValue(n, out var s) ? s : (Matrix4x4?)null).ToArray();
                for (var v = 0; v < m.VertexCount; ++v)
                {
                    var p   = new Vector3(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);
                    var sum = Vector3.Zero;
                    var w   = 0f;
                    for (var j = 0; j < k; ++j)
                    {
                        var weight = m.Weights[v * k + j];
                        if (weight <= 0)
                            continue;
                        var bone = m.BoneIndices[v * k + j];
                        var to   = bone < skins.Length && skins[bone] is { } s ? Vector3.Transform(p, s) : p;
                        sum += to * weight;
                        w   += weight;
                    }

                    if (w > 0)
                    {
                        var q = sum / w;
                        positions[v * 3]     = q.X;
                        positions[v * 3 + 1] = q.Y;
                        positions[v * 3 + 2] = q.Z;
                    }
                }
            }

            copy.Meshes.Add(new MeshData
            {
                Positions     = positions,
                Indices       = m.Indices,
                BoneNames     = m.BoneNames,
                BoneIndices   = m.BoneIndices,
                Weights       = m.Weights,
                Influences    = m.Influences,
                MaterialIndex = m.MaterialIndex,
                Source        = m.Source,
                SubMeshes     = m.SubMeshes,
            });
        }

        return copy;
    }
}

/// <summary>
/// Poses every character can be checked in without standing in them (the fit check's standard poses): a few bones of the
/// skeleton as made turned in model space (Y up, the character facing +Z, its left at +X) about where they start.
/// </summary>
public static class StandardPoses
{
    /// <summary> A skeleton as made: bone names, parents, and each bone relative to its parent. </summary>
    public sealed record Skeleton(IReadOnlyList<string> Names, IReadOnlyList<int> Parents, IReadOnlyList<Posing.Qs> Reference);

    /// <summary> The poses: a name (English, translated later) and the turns (bone, axis, degrees), parents before children. </summary>
    public static readonly (string Name, (string Bone, Vector3 Axis, float Degrees)[] Turns)[] All =
    {
        ("Sitting", new[]
        {
            ("j_asi_a_l", Vector3.UnitX, -85f), ("j_asi_a_r", Vector3.UnitX, -85f),
            ("j_asi_c_l", Vector3.UnitX, 85f), ("j_asi_c_r", Vector3.UnitX, 85f),
        }),
        ("Running", new[]
        {
            ("j_asi_a_l", Vector3.UnitX, -45f), ("j_asi_a_r", Vector3.UnitX, 30f),
            ("j_asi_c_l", Vector3.UnitX, 40f), ("j_asi_c_r", Vector3.UnitX, 60f),
            ("j_ude_a_l", Vector3.UnitX, 35f), ("j_ude_a_r", Vector3.UnitX, -35f),
        }),
        ("Arms up", new[]
        {
            ("j_ude_a_l", Vector3.UnitZ, 100f), ("j_ude_a_r", Vector3.UnitZ, -100f),
        }),
        ("Bending forward", new[]
        {
            ("j_sebo_a", Vector3.UnitX, 35f), ("j_sebo_b", Vector3.UnitX, 20f),
        }),
    };

    /// <summary> The skin matrices of a standard pose for a skeleton (bones it does not have are left as made). </summary>
    public static Dictionary<string, Matrix4x4> Make(Skeleton s, (string Bone, Vector3 Axis, float Degrees)[] turns)
    {
        var count = Math.Min(Math.Min(s.Names.Count, s.Parents.Count), s.Reference.Count);
        var bind  = new Matrix4x4[count];
        var done  = new bool[count];

        Matrix4x4 Bind(int b, int depth)
        {
            if (done[b])
                return bind[b];
            var p = s.Parents[b];
            bind[b] = p >= 0 && p < count && p != b && depth < 256 ? s.Reference[b].Matrix * Bind(p, depth + 1) : s.Reference[b].Matrix;
            done[b] = true;
            return bind[b];
        }

        for (var b = 0; b < count; ++b)
            Bind(b, 0);
        var posed = (Matrix4x4[])bind.Clone();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var b = 0; b < count; ++b)
            index.TryAdd(s.Names[b], b);

        bool Below(int child, int bone)
        {
            for (var (c, depth) = (child, 0); c >= 0 && c < count && depth < 256; c = s.Parents[c], ++depth)
                if (c == bone)
                    return true;
            return false;
        }

        foreach (var (bone, axis, degrees) in turns)
        {
            if (!index.TryGetValue(bone, out var b))
                continue;
            var pivot = posed[b].Translation;
            var turn  = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateFromAxisAngle(axis, degrees * MathF.PI / 180) * Matrix4x4.CreateTranslation(pivot);
            for (var d = 0; d < count; ++d)
                if (Below(d, b))
                    posed[d] *= turn;
        }

        var skins = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        for (var b = 0; b < count; ++b)
            if (s.Names[b].Length > 0 && !skins.ContainsKey(s.Names[b]) && Matrix4x4.Invert(bind[b], out var inverse))
                skins[s.Names[b]] = inverse * posed[b];
        return skins;
    }
}
