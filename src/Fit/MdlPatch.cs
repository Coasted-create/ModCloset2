using System.Buffers.Binary;
using System.Numerics;
using ModCloset2.Detect;

namespace ModCloset2.Fit;

// Pure code (no game, no Dalamud). Linked into tests/FitTests.

/// <summary>
/// Writes moved vertices into a copy of a model file (plan phase 2). The copy is the original byte for byte except the
/// positions (and normals, when asked) of the vertices and the model's bounding boxes: no triangle, material, bone or
/// shape is added or taken away, so whatever the game reads of the file stays as the mod's author made it. Every level
/// of detail is moved, and the vertices that shape keys swap in with them (they are vertices of the same meshes).
/// </summary>
public static class MdlPatch
{
    private const byte Single3 = 2, Single4 = 3, Half4 = 14;

    /// <summary>
    /// A copy of <paramref name="mdl"/> with every vertex at <paramref name="move"/>(its position). Normals are turned by
    /// <paramref name="turn"/>(position, normal) when given. Throws <see cref="InvalidDataException"/> on a damaged file or
    /// a position type it cannot write.
    /// </summary>
    public static byte[] Move(byte[] mdl, Func<Vector3, Vector3> move, Func<Vector3, Vector3, Vector3>? turn = null)
        => Move(mdl, (_, _, _, p) => move(p), turn);

    /// <summary>
    /// As above, with the vertex known: <paramref name="move"/>(level of detail, mesh of the file, vertex of the mesh,
    /// position).
    /// </summary>
    public static byte[] Move(byte[] mdl, Func<int, int, int, Vector3, Vector3> move, Func<Vector3, Vector3, Vector3>? turn = null)
    {
        MdlReader.Read(mdl, out var layout);
        var copy = (byte[])mdl.Clone();
        var min  = new Vector3(float.MaxValue);
        var max  = new Vector3(float.MinValue);
        var any  = false;

        for (var lod = 0; lod < layout.LodCount; ++lod)
        {
            var (first, count) = layout.LodMeshes[lod];
            for (var mi = first; mi < first + count && mi < layout.Meshes.Count; ++mi)
            {
                var mesh = layout.Meshes[mi];
                if (mesh.Position is not { } pe)
                    continue;
                for (var v = 0; v < mesh.VertexCount; ++v)
                {
                    var at = (long)layout.VertexOffset[lod] + mesh.Offsets[pe.Stream] + (long)v * mesh.Strides[pe.Stream] + pe.Offset;
                    var p  = ReadVector(mdl, at, pe.Type);
                    var q  = move(lod, mi, v, p);
                    if (!float.IsFinite(q.X) || !float.IsFinite(q.Y) || !float.IsFinite(q.Z))
                        q = p;
                    WriteVector(copy, at, pe.Type, q);
                    min = Vector3.Min(min, q);
                    max = Vector3.Max(max, q);
                    any = true;

                    if (turn is not null && mesh.Normal is { } ne)
                    {
                        var nat = (long)layout.VertexOffset[lod] + mesh.Offsets[ne.Stream] + (long)v * mesh.Strides[ne.Stream] + ne.Offset;
                        if (ne.Type is Single3 or Single4 or Half4)
                        {
                            var n = turn(p, ReadVector(mdl, nat, ne.Type));
                            if (n.LengthSquared() > 0 && float.IsFinite(n.X))
                                WriteVector(copy, nat, ne.Type, Vector3.Normalize(n));
                        }
                    }
                }
            }
        }

        // the model's own box and the box of its meshes grow (never shrink) to hold what moved
        if (any)
            for (var box = 0; box < 2; ++box)
            {
                var at = layout.BoundingBoxes + box * 32;
                if (at + 32 > copy.Length)
                    break;
                var oldMin = new Vector3(F(copy, at), F(copy, at + 4), F(copy, at + 8));
                var oldMax = new Vector3(F(copy, at + 16), F(copy, at + 20), F(copy, at + 24));
                var nMin   = Vector3.Min(oldMin, min);
                var nMax   = Vector3.Max(oldMax, max);
                W(copy, at, nMin.X);
                W(copy, at + 4, nMin.Y);
                W(copy, at + 8, nMin.Z);
                W(copy, at + 16, nMax.X);
                W(copy, at + 20, nMax.Y);
                W(copy, at + 24, nMax.Z);
            }

        return copy;
    }

    /// <summary>
    /// A copy of <paramref name="mdl"/> without some triangles of the first level of detail (mesh of the file, triangle
    /// of the mesh): each is made a triangle of no size (its three corners the same vertex), so no buffer changes size.
    /// </summary>
    public static byte[] DropTriangles(byte[] mdl, IEnumerable<(int Mesh, int Triangle)> drop)
    {
        MdlReader.Read(mdl, out var layout);
        var copy = (byte[])mdl.Clone();
        foreach (var (mesh, tri) in drop)
        {
            if (mesh < 0 || mesh >= layout.MeshIndices.Count)
                continue;
            var (start, count) = layout.MeshIndices[mesh];
            if (tri < 0 || (tri + 1) * 3L > count)
                continue;
            var at = (long)layout.IndexOffset[0] + (start + tri * 3L) * 2;
            if (at < 0 || at + 6 > copy.Length)
                throw new InvalidDataException("The model file is cut off.");
            var first = BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan((int)at));
            BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan((int)at + 2), first);
            BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan((int)at + 4), first);
        }

        return copy;
    }

    /// <summary>
    /// A copy of <paramref name="mdl"/> with triangles added to meshes of the first level of detail (mesh of the file →
    /// three vertex indices of that mesh per triangle). The new triangles go at the end of each mesh's last sub-mesh; the
    /// index buffer grows, and every offset behind it moves along (later meshes, sub-meshes, shape meshes, the lower
    /// levels of detail). Vertices are not added. Throws <see cref="InvalidDataException"/> when the file is laid out in a
    /// way this cannot follow.
    /// </summary>
    public static byte[] AddTriangles(byte[] mdl, IReadOnlyDictionary<int, int[]> add)
    {
        if (add.Values.All(t => t.Length == 0))
            return (byte[])mdl.Clone();
        MdlReader.Read(mdl, out var layout);
        if (layout.LodCount == 0)
            throw new InvalidDataException("The model has no level of detail.");

        // the meshes whose indices are in the first level of detail's buffer: its meshes, and its water, shadow, terrain
        // shadow and fog meshes
        var lod  = layout.LodsAt;
        var lod0 = new SortedSet<int>();
        foreach (var at in new[] { 0, 12, 16, 20, 24 })
        {
            int first = U16(mdl, lod + at), count = U16(mdl, lod + at + 2);
            for (var i = first; i < first + count && i < layout.MeshIndices.Count; ++i)
                lod0.Add(i);
        }

        foreach (var (mesh, tris) in add)
        {
            if (!lod0.Contains(mesh) || tris.Length % 3 != 0)
                throw new InvalidDataException("Triangles can only be added to meshes of the first level of detail.");
            var vc = layout.Meshes[mesh].VertexCount;
            if (tris.Any(i => i < 0 || i >= vc))
                throw new InvalidDataException("A new triangle names a vertex the mesh does not have.");
        }

        var order    = lod0.OrderBy(m => layout.MeshIndices[m].Start).ToList();
        var oldStart = layout.IndexOffset[0];
        var oldSize  = layout.IndexSize[0];
        var oldCount = oldSize / 2;
        var indices  = new List<ushort>((int)oldCount + add.Values.Sum(t => t.Length) + 64);
        var starts   = new Dictionary<int, (uint Old, uint New)>();
        var added    = new Dictionary<int, int>();
        uint read = 0;
        foreach (var m in order)
        {
            var (start, count) = layout.MeshIndices[m];
            if (start < read || start + count > oldCount)
                throw new InvalidDataException("The model's meshes overlap.");
            // what lies between the meshes (padding) stays as it is
            for (; read < start; ++read)
                indices.Add(U16(mdl, (int)(oldStart + read * 2)));
            starts[m] = (start, (uint)indices.Count);
            for (var i = 0u; i < count; ++i)
                indices.Add(U16(mdl, (int)(oldStart + (start + i) * 2)));
            read = start + count;

            if (add.TryGetValue(m, out var tris) && tris.Length > 0)
            {
                // padded with triangles of no size to a multiple of 24 indices, so what follows keeps its alignment
                var list = tris.ToList();
                while (list.Count % 24 != 0)
                    list.AddRange(new[] { tris[0], tris[0], tris[0] });
                indices.AddRange(list.Select(i => (ushort)i));
                added[m] = list.Count;
            }
        }

        for (; read < oldCount; ++read)
            indices.Add(U16(mdl, (int)(oldStart + read * 2)));
        var newSize = (uint)indices.Count * 2;
        var delta   = (int)(newSize - oldSize);
        var oldEnd  = oldStart + oldSize;

        var copy = new byte[mdl.Length + delta];
        mdl.AsSpan(0, (int)oldStart).CopyTo(copy);
        for (var i = 0; i < indices.Count; ++i)
            BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan((int)oldStart + i * 2), indices[i]);
        mdl.AsSpan((int)oldEnd).CopyTo(copy.AsSpan((int)(oldStart + newSize)));

        uint Shift(uint offset)
            => offset >= oldEnd ? (uint)(offset + delta) : offset;

        // the file's header: index buffer size, where the other levels of detail are
        W32(copy, 52, newSize);
        for (var i = 1; i < 3; ++i)
        {
            W32(copy, 16 + i * 4, Shift(R32(copy, 16 + i * 4)));
            W32(copy, 28 + i * 4, Shift(R32(copy, 28 + i * 4)));
        }

        // the levels of detail: buffer sizes and offsets
        for (var i = 0; i < 3; ++i)
        {
            var at = layout.LodsAt + i * 60;
            if (i == 0)
                W32(copy, at + 48, (uint)(R32(copy, at + 48) + delta));
            foreach (var field in new[] { 32, 52, 56 })
                W32(copy, at + field, Shift(R32(copy, at + field)));
        }

        // the meshes and their sub-meshes
        foreach (var (m, (oldS, newS)) in starts)
        {
            var at = layout.MeshesAt + m * 36;
            var more = added.GetValueOrDefault(m);
            W32(copy, at + 4, R32(copy, at + 4) + (uint)more);
            W32(copy, at + 16, newS);
            var (firstSub, subCount) = layout.MeshSubMeshes[m];
            for (var k = 0; k < subCount && firstSub + k < layout.SubMeshCount; ++k)
            {
                var sat = layout.SubMeshesAt + (firstSub + k) * 16;
                W32(copy, sat, R32(copy, sat) - oldS + newS);
                if (k == subCount - 1)
                    W32(copy, sat + 4, R32(copy, sat + 4) + (uint)more);
            }

            if (subCount == 0 && more > 0)
                throw new InvalidDataException("The mesh has no sub-mesh to add triangles to.");
        }

        // the shape meshes of the first level of detail: where their mesh starts
        var byOld = starts.Values.ToDictionary(v => v.Old, v => v.New);
        for (var sh = 0; sh < layout.ShapeCount; ++sh)
        {
            var at    = layout.ShapesAt + sh * 16;
            var first = U16(copy, at + 4);
            var count = U16(copy, at + 10);
            for (var j = first; j < first + count && j < layout.ShapeMeshCount; ++j)
            {
                var mat = layout.ShapeMeshesAt + j * 12;
                if (byOld.TryGetValue(R32(copy, mat), out var moved))
                    W32(copy, mat, moved);
            }
        }

        return copy;
    }

    /// <summary>
    /// A copy of <paramref name="mdl"/> with vertices added to meshes of the first level of detail (mesh of the file → new
    /// vertices). Each new vertex is a copy of a template vertex of the same mesh (its normal, UVs, colour and weights)
    /// at a new position; they go at the end of the mesh, so it keeps its vertices' numbers (and its shape keys stay
    /// right). The vertex buffer grows and everything behind it moves along. Throws <see cref="InvalidDataException"/>
    /// when a mesh would pass 65535 vertices or the file is laid out in a way this cannot follow.
    /// </summary>
    public static byte[] AddVertices(byte[] mdl, IReadOnlyDictionary<int, IReadOnlyList<(int Template, Vector3 Position)>> add)
    {
        if (add.Values.All(v => v.Count == 0))
            return (byte[])mdl.Clone();
        MdlReader.Read(mdl, out var layout);
        if (layout.LodCount == 0)
            throw new InvalidDataException("The model has no level of detail.");
        var lod  = layout.LodsAt;
        int lod0First = U16(mdl, lod), lod0Count = U16(mdl, lod + 2);
        var vStart = R32(mdl, 16);
        var vSize  = R32(mdl, 40);
        var vEnd   = vStart + vSize;

        // what goes where in the vertex buffer: at the end of each stream of each mesh, the new vertices' bytes
        var inserts = new List<(uint At, byte[] Bytes)>();
        foreach (var (mesh, list) in add)
        {
            if (list.Count == 0)
                continue;
            if (mesh < lod0First || mesh >= lod0First + lod0Count || mesh >= layout.Meshes.Count)
                throw new InvalidDataException("Vertices can only be added to meshes of the first level of detail.");
            var m = layout.Meshes[mesh];
            if (m.VertexCount + list.Count > ushort.MaxValue)
                throw new InvalidDataException("A mesh would have more vertices than a model can hold.");
            for (var stream = 0; stream < 3; ++stream)
            {
                int stride = m.Strides[stream];
                if (stride == 0)
                    continue;
                var bytes = new byte[list.Count * stride];
                for (var i = 0; i < list.Count; ++i)
                {
                    var (template, position) = list[i];
                    if (template < 0 || template >= m.VertexCount)
                        throw new InvalidDataException("A new vertex's template is not a vertex of the mesh.");
                    var from = (long)vStart + m.Offsets[stream] + (long)template * stride;
                    if (from + stride > mdl.Length)
                        throw new InvalidDataException("The model file is cut off.");
                    mdl.AsSpan((int)from, stride).CopyTo(bytes.AsSpan(i * stride));
                    if (m.Position is { } pe && pe.Stream == stream)
                    {
                        var at = i * stride + pe.Offset;
                        if (pe.Type is Single3 or Single4)
                        {
                            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at), position.X);
                            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at + 4), position.Y);
                            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at + 8), position.Z);
                        }
                        else if (pe.Type == Half4)
                        {
                            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), BitConverter.HalfToUInt16Bits((Half)position.X));
                            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 2), BitConverter.HalfToUInt16Bits((Half)position.Y));
                            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 4), BitConverter.HalfToUInt16Bits((Half)position.Z));
                        }
                        else
                        {
                            throw new InvalidDataException("The model stores its vertices in a way that cannot be changed.");
                        }
                    }
                }

                var end = m.Offsets[stream] + (uint)(m.VertexCount * stride);
                if (vStart + end > vEnd)
                    throw new InvalidDataException("The model's vertex streams are laid out in a way that cannot be followed.");
                inserts.Add((end, bytes));
            }
        }

        // the vertex buffer grows by a multiple of 16 bytes, so what follows keeps its alignment
        var grown = inserts.Sum(i => i.Bytes.Length);
        var pad   = (16 - grown % 16) % 16;
        inserts.Add((vSize, new byte[pad]));
        var delta = grown + pad;
        inserts.Sort((a, b) => a.At.CompareTo(b.At));

        var copy = new byte[mdl.Length + delta];
        mdl.AsSpan(0, (int)vStart).CopyTo(copy);
        var write = (int)vStart;
        uint read = 0;
        foreach (var (at, bytes) in inserts)
        {
            mdl.AsSpan((int)(vStart + read), (int)(at - read)).CopyTo(copy.AsSpan(write));
            write += (int)(at - read);
            read  =  at;
            bytes.CopyTo(copy.AsSpan(write));
            write += bytes.Length;
        }

        mdl.AsSpan((int)(vStart + read)).CopyTo(copy.AsSpan(write));

        // a stream starting at or after an insertion moves by what was inserted before it
        uint Inside(uint offset)
            => offset + (uint)inserts.Where(i => i.At <= offset && !(i.At == vSize && offset < vSize)).Sum(i => i.Bytes.Length);
        uint Shift(uint offset)
            => offset >= vEnd ? (uint)(offset + delta) : offset;

        // header: the first vertex buffer's size, and every offset behind it
        W32(copy, 40, vSize + (uint)delta);
        for (var i = 0; i < 3; ++i)
        {
            if (i > 0)
                W32(copy, 16 + i * 4, Shift(R32(copy, 16 + i * 4)));
            W32(copy, 28 + i * 4, Shift(R32(copy, 28 + i * 4)));
        }

        for (var i = 0; i < 3; ++i)
        {
            var at = layout.LodsAt + i * 60;
            if (i == 0)
                W32(copy, at + 44, (uint)(R32(copy, at + 44) + delta));
            foreach (var field in new[] { 32, 52, 56 })
                if (!(i == 0 && field == 52))
                    W32(copy, at + field, Shift(R32(copy, at + field)));
        }

        // the meshes of the first level of detail: their streams move, the ones with new vertices count them
        for (var mi = lod0First; mi < lod0First + lod0Count && mi < layout.Meshes.Count; ++mi)
        {
            var at = layout.MeshesAt + mi * 36;
            var m  = layout.Meshes[mi];
            for (var stream = 0; stream < 3; ++stream)
                if (m.Strides[stream] > 0)
                    W32(copy, at + 20 + stream * 4, Inside(m.Offsets[stream]));
            if (add.TryGetValue(mi, out var list) && list.Count > 0)
                BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(at), (ushort)(m.VertexCount + list.Count));
        }

        // the bounding boxes hold the new vertices
        var all = add.Values.SelectMany(v => v).Select(v => v.Position).ToList();
        var min = all.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
        var max = all.Aggregate(new Vector3(float.MinValue), Vector3.Max);
        for (var box = 0; box < 2; ++box)
        {
            var at = layout.BoundingBoxes + box * 32;
            if (at + 32 > copy.Length)
                break;
            var oMin = new Vector3(F(copy, at), F(copy, at + 4), F(copy, at + 8));
            var oMax = new Vector3(F(copy, at + 16), F(copy, at + 20), F(copy, at + 24));
            var nMin = Vector3.Min(oMin, min);
            var nMax = Vector3.Max(oMax, max);
            W(copy, at, nMin.X); W(copy, at + 4, nMin.Y); W(copy, at + 8, nMin.Z);
            W(copy, at + 16, nMax.X); W(copy, at + 20, nMax.Y); W(copy, at + 24, nMax.Z);
        }

        return copy;
    }

    private static ushort U16(byte[] b, int at)
        => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at));

    private static uint R32(byte[] b, int at)
        => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));

    private static void W32(byte[] b, int at, uint v)
        => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);

    private static Vector3 ReadVector(byte[] b, long at, byte type)
    {
        Check(b, at, type);
        var s = b.AsSpan((int)at);
        return type switch
        {
            Single3 or Single4 => new Vector3(BinaryPrimitives.ReadSingleLittleEndian(s), BinaryPrimitives.ReadSingleLittleEndian(s[4..]), BinaryPrimitives.ReadSingleLittleEndian(s[8..])),
            _ => new Vector3((float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(s)),
                (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(s[2..])),
                (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(s[4..]))),
        };
    }

    private static void WriteVector(byte[] b, long at, byte type, Vector3 v)
    {
        Check(b, at, type);
        var s = b.AsSpan((int)at);
        if (type is Single3 or Single4)
        {
            BinaryPrimitives.WriteSingleLittleEndian(s, v.X);
            BinaryPrimitives.WriteSingleLittleEndian(s[4..], v.Y);
            BinaryPrimitives.WriteSingleLittleEndian(s[8..], v.Z);
            return;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(s, BitConverter.HalfToUInt16Bits((Half)v.X));
        BinaryPrimitives.WriteUInt16LittleEndian(s[2..], BitConverter.HalfToUInt16Bits((Half)v.Y));
        BinaryPrimitives.WriteUInt16LittleEndian(s[4..], BitConverter.HalfToUInt16Bits((Half)v.Z));
    }

    private static void Check(byte[] b, long at, byte type)
    {
        if (type is not (Single3 or Single4 or Half4))
            throw new InvalidDataException("The model stores its vertices in a way that cannot be changed.");
        var size = type is Half4 ? 6 : 12;
        if (at < 0 || at + size > b.Length)
            throw new InvalidDataException("The model file is cut off.");
    }

    private static float F(byte[] b, int at)
        => BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(at));

    private static void W(byte[] b, int at, float v)
        => BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(at), v);
}
