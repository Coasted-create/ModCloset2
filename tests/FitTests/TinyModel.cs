using System.Numerics;
using System.Text;

namespace ModCloset2.Tests;

/// <summary>
/// Writes a small but whole .mdl file (version 5, one level of detail, one mesh, float positions and normals, one
/// material, one bone), laid out as the plugin's reader reads it, to test reading and writing without game files.
/// </summary>
public static class TinyModel
{
    public static byte[] Write(Vector3[] positions, int[] triangles, string material = "/mt_c0201e0001_top_a.mtrl", Vector3[]? normals = null)
    {
        const int stride = 24; // position (3 floats) + normal (3 floats), one stream

        // declarations: position, normal, end
        var decl = new MemoryStream();
        var dw   = new BinaryWriter(decl);
        void Element(byte stream, byte offset, byte type, byte usage)
        {
            dw.Write(stream); dw.Write(offset); dw.Write(type); dw.Write(usage); dw.Write(0u);
        }

        Element(0, 0, 2, 0);  // position, Single3
        Element(0, 12, 2, 3); // normal, Single3
        Element(255, 0, 0, 0);
        while (decl.Length < 17 * 8)
            dw.Write((byte)0);

        // strings: bone, material
        var strings = new MemoryStream();
        var bone    = (uint)strings.Length;
        strings.Write(Encoding.UTF8.GetBytes("j_kosi\0"));
        var mat = (uint)strings.Length;
        strings.Write(Encoding.UTF8.GetBytes(material + "\0"));
        while (strings.Length % 4 != 0)
            strings.WriteByte(0);

        var rt = new MemoryStream();
        var w  = new BinaryWriter(rt);
        w.Write((ushort)2); // string count
        w.Write((ushort)0);
        w.Write((uint)strings.Length);
        w.Write(strings.ToArray());

        // model header
        w.Write(1f);           // radius
        w.Write((ushort)1);    // meshes
        w.Write((ushort)0);    // attributes
        w.Write((ushort)1);    // sub-meshes
        w.Write((ushort)1);    // materials
        w.Write((ushort)1);    // bones
        w.Write((ushort)1);    // bone tables
        w.Write((ushort)0);    // shapes
        w.Write((ushort)0);    // shape meshes
        w.Write((ushort)0);    // shape values
        w.Write((byte)1);      // lods
        w.Write((byte)0);      // flags 1
        w.Write((ushort)0);    // element ids
        w.Write((byte)0);      // terrain shadow meshes
        w.Write((byte)0);      // flags 2
        w.Write(new byte[8]);  // clip distances
        w.Write((ushort)0);    // culling grid
        w.Write((ushort)0);    // terrain shadow sub-meshes
        w.Write(new byte[4]);
        w.Write((ushort)0);    // bone table array count
        w.Write(new byte[10]);

        // three levels of detail: only the first has the mesh
        for (var i = 0; i < 3; ++i)
        {
            w.Write((ushort)(i == 0 ? 0 : 1));
            w.Write((ushort)(i == 0 ? 1 : 0));
            w.Write(new byte[56]);
        }

        // the mesh
        w.Write((ushort)positions.Length);
        w.Write((ushort)0);
        w.Write((uint)triangles.Length);
        w.Write((ushort)0); // material
        w.Write((ushort)0); // sub-mesh index
        w.Write((ushort)1); // sub-mesh count
        w.Write((ushort)0); // bone table
        w.Write(0u);        // start index
        w.Write(0u); w.Write(0u); w.Write(0u);
        w.Write((byte)stride); w.Write((byte)0); w.Write((byte)0);
        w.Write((byte)1);

        // sub-mesh: all indices
        w.Write(0u); w.Write((uint)triangles.Length); w.Write(0u); w.Write(0u);
        w.Write(mat);  // material name
        w.Write(bone); // bone name
        for (var i = 0; i < 64; ++i)
            w.Write((ushort)0);
        w.Write(1u);   // bone table count
        w.Write(0u);   // bone map bytes
        w.Write((byte)0); // padding
        // bounding boxes: model, mesh, water, fog
        var min = positions.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
        var max = positions.Aggregate(new Vector3(float.MinValue), Vector3.Max);
        for (var b = 0; b < 4; ++b)
        {
            w.Write(min.X); w.Write(min.Y); w.Write(min.Z); w.Write(1f);
            w.Write(max.X); w.Write(max.Y); w.Write(max.Z); w.Write(1f);
        }

        var vertices = new MemoryStream();
        var vw       = new BinaryWriter(vertices);
        for (var i = 0; i < positions.Length; ++i)
        {
            var p = positions[i];
            vw.Write(p.X); vw.Write(p.Y); vw.Write(p.Z);
            var n = normals?[i] ?? (p.LengthSquared() > 0 ? Vector3.Normalize(new Vector3(p.X, 0, p.Z)) : Vector3.UnitZ);
            vw.Write(n.X); vw.Write(n.Y); vw.Write(n.Z);
        }

        var indices = new MemoryStream();
        foreach (var i in triangles)
            indices.Write(BitConverter.GetBytes((ushort)i));
        while (indices.Length % 16 != 0)
            indices.WriteByte(0);

        var stack   = (uint)decl.Length;
        var runtime = (uint)rt.Length;
        var vOff    = 0x44 + stack + runtime;
        var iOff    = vOff + (uint)vertices.Length;

        var file = new MemoryStream();
        var fw   = new BinaryWriter(file);
        fw.Write(0x01000005u);
        fw.Write(stack);
        fw.Write(runtime);
        fw.Write((ushort)1); // declarations
        fw.Write((ushort)1); // materials
        fw.Write(vOff); fw.Write(vOff); fw.Write(vOff);
        fw.Write(iOff); fw.Write(iOff); fw.Write(iOff);
        fw.Write((uint)vertices.Length); fw.Write(0u); fw.Write(0u);
        fw.Write((uint)indices.Length); fw.Write(0u); fw.Write(0u);
        fw.Write((byte)1);
        fw.Write(new byte[3]);
        fw.Write(decl.ToArray());
        fw.Write(rt.ToArray());
        fw.Write(vertices.ToArray());
        fw.Write(indices.ToArray());
        return file.ToArray();
    }
}
