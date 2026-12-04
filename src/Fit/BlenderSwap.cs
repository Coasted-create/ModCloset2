using System.Numerics;
using System.Text;
using ModCloset2.Detect;

namespace ModCloset2.Fit;

// Pure code (no game, no Dalamud). Linked into tests/FitTests.

/// <summary>
/// The round trip to Blender (plan phase 4). Mod Closet writes a work folder: the piece's model as it is now
/// (original.mdl), its first level of detail and the body beside it as simple meshes (piece.mcx), and the small Blender
/// add-on that opens them and sends the piece back (back.mcx). What comes back is written into a copy of the original
/// model: points moved in Blender move (and the lower levels of detail and shape keys with them), faces deleted in
/// Blender are taken out, and new faces come in (new points copy the UVs, colour and weights of the nearest old point).
/// </summary>
public static class BlenderSwap
{
    public const string Original = "original.mdl", Piece = "piece.mcx", Back = "back.mcx", AddOn = "modcloset_blender.py", Opener = "open.py";

    /// <summary> One mesh of the exchange file: its points (game model space), an id per point, its triangles. </summary>
    public sealed record Part(string Name, bool Reference, int[] Ids, Vector3[] Points, int[] Triangles);

    /// <summary> One mesh of the piece's first level of detail, welded: which vertices of the file each point stands for. </summary>
    public sealed record Welded(int Mesh, string Name, Vector3[] Points, List<int>[] Vertices, int[] Triangles);

    // ======== the folder ========

    /// <summary> Writes the work folder for a piece (the folder must exist). <paramref name="body"/> is shown for reference. </summary>
    public static void Write(string folder, byte[] original, IReadOnlyList<ModelData> body, string title)
    {
        var model = MdlReader.Read(original);
        var parts = Weld(model).Select(w => new Part(w.Name, false, Enumerable.Range(0, w.Points.Length).ToArray(), w.Points, w.Triangles)).ToList();
        var n     = 0;
        foreach (var b in body)
            foreach (var m in b.Meshes)
            {
                var pts = new Vector3[m.VertexCount];
                for (var i = 0; i < pts.Length; ++i)
                    pts[i] = new Vector3(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]);
                parts.Add(new Part($"Your body {++n}", true, new int[pts.Length], pts, m.Indices.ToArray()));
            }

        File.WriteAllBytes(Path.Combine(folder, Original), original);
        File.WriteAllBytes(Path.Combine(folder, Piece), Encode(parts));
        File.WriteAllText(Path.Combine(folder, AddOn), AddOnSource);
        File.WriteAllText(Path.Combine(folder, Opener), OpenerSource.Replace("{TITLE}", title.Replace("\\", "\\\\").Replace("\"", "\\\"")));
        File.Delete(Path.Combine(folder, Back));
    }

    /// <summary> The meshes of the first level of detail, each welded by position (a point per place, not per seam of the UVs). </summary>
    public static List<Welded> Weld(ModelData model)
    {
        var list = new List<Welded>();
        for (var k = 0; k < model.Meshes.Count; ++k)
        {
            var m      = model.Meshes[k];
            var index  = new Dictionary<(int, int, int), int>();
            var points = new List<Vector3>();
            var verts  = new List<List<int>>();
            var map    = new int[m.VertexCount];
            for (var v = 0; v < m.VertexCount; ++v)
            {
                var p   = new Vector3(m.Positions[v * 3], m.Positions[v * 3 + 1], m.Positions[v * 3 + 2]);
                var key = ((int)MathF.Round(p.X / FitMesh.WeldDistance), (int)MathF.Round(p.Y / FitMesh.WeldDistance), (int)MathF.Round(p.Z / FitMesh.WeldDistance));
                if (!index.TryGetValue(key, out var id))
                {
                    index[key] = id = points.Count;
                    points.Add(p);
                    verts.Add(new List<int>());
                }

                verts[id].Add(v);
                map[v] = id;
            }

            var tris = m.Indices.Select(i => map[i]).ToArray();
            var mat  = m.MaterialIndex < model.Materials.Count ? Path.GetFileNameWithoutExtension(model.Materials[m.MaterialIndex].Replace('\\', '/')) : "mesh";
            list.Add(new Welded(m.Source, $"{k:D2} {mat}", points.ToArray(), verts.ToArray(), tris));
        }

        return list;
    }

    // ======== bringing it back ========

    /// <summary> What came back from Blender, written into the original model. </summary>
    /// <param name="Added"> New faces made in Blender, brought back (their new points copy the nearest old point's UVs and weights). </param>
    public sealed record Result(byte[] Bytes, int Moved, float MostMm, int Dropped, int Added, int Missing)
    {
        public int NewPoints { get; init; }
    }

    /// <summary>
    /// Writes what came back into a copy of the original model. Parts are matched by name; a part that did not come back
    /// is left as it was (<see cref="Result.Missing"/>). Throws <see cref="InvalidDataException"/> on a damaged file.
    /// </summary>
    public static Result Apply(byte[] original, IReadOnlyList<Part> back)
    {
        var model  = MdlReader.Read(original);
        var welded = Weld(model);
        var byName = back.Where(p => !p.Reference).GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.First());
        var moves  = new Dictionary<(int Mesh, int Vertex), Vector3>();
        var drop   = new List<(int, int)>();
        var newVertices = new Dictionary<int, IReadOnlyList<(int Template, Vector3 Position)>>();
        var newFaces    = new Dictionary<int, int[]>();
        var lod0   = new List<Vector3>();
        var lod0M  = new List<Vector3>();
        int moved = 0, added = 0, missing = 0;
        var most  = 0f;
        foreach (var w in welded)
        {
            if (!byName.TryGetValue(w.Name, out var part))
            {
                ++missing;
                continue;
            }

            // a point per id: the first that carries it; points with no id of the piece, or one already taken, are new
            var at  = new int[w.Points.Length];
            Array.Fill(at, -1);
            var own = new bool[part.Points.Length];
            for (var i = 0; i < part.Ids.Length; ++i)
            {
                var id = part.Ids[i];
                if (id >= 0 && id < at.Length && at[id] < 0)
                {
                    at[id] = i;
                    own[i] = true;
                }
            }

            for (var id = 0; id < w.Points.Length; ++id)
            {
                var d = at[id] >= 0 ? part.Points[at[id]] - w.Points[id] : Vector3.Zero;
                if (!float.IsFinite(d.X) || !float.IsFinite(d.Y) || !float.IsFinite(d.Z))
                    d = Vector3.Zero;
                lod0.Add(w.Points[id]);
                lod0M.Add(d);
                if (d.Length() > 1e-5f)
                {
                    ++moved;
                    most = MathF.Max(most, d.Length());
                    foreach (var v in w.Vertices[id])
                        moves[(w.Mesh, v)] = d;
                }
            }

            // the faces that are still there, by their points' ids; the rest of what came back is new
            var before = new HashSet<(int, int, int)>();
            for (var t = 0; t + 2 < w.Triangles.Length; t += 3)
                before.Add(Sorted(w.Triangles[t], w.Triangles[t + 1], w.Triangles[t + 2]));
            var kept     = new HashSet<(int, int, int)>();
            var vertexOf = new Dictionary<int, int>(); // a point that came back → the mesh's vertex for it
            var count    = model.Meshes.First(m => m.Source == w.Mesh).VertexCount;
            var fresh    = new List<(int Template, Vector3 Position)>();
            var faces    = new List<int>();
            int Vertex(int i)
            {
                if (vertexOf.TryGetValue(i, out var v))
                    return v;
                if (own[i])
                    return vertexOf[i] = w.Vertices[part.Ids[i]][0];
                // a new point: a copy of the vertex of the nearest point that was there before
                var best = 0;
                var bestD = float.MaxValue;
                for (var k = 0; k < w.Points.Length; ++k)
                {
                    var dd = Vector3.DistanceSquared(w.Points[k], part.Points[i]);
                    if (dd < bestD)
                    {
                        bestD = dd;
                        best  = k;
                    }
                }

                fresh.Add((w.Vertices[best][0], part.Points[i]));
                return vertexOf[i] = count + fresh.Count - 1;
            }

            for (var t = 0; t + 2 < part.Triangles.Length; t += 3)
            {
                int a = part.Triangles[t], b = part.Triangles[t + 1], c = part.Triangles[t + 2];
                if (a < 0 || b < 0 || c < 0 || a >= own.Length || b >= own.Length || c >= own.Length || a == b || b == c || a == c)
                    continue;
                if (own[a] && own[b] && own[c] && before.Contains(Sorted(part.Ids[a], part.Ids[b], part.Ids[c])))
                {
                    kept.Add(Sorted(part.Ids[a], part.Ids[b], part.Ids[c]));
                    continue;
                }

                if (!float.IsFinite(part.Points[a].X + part.Points[b].X + part.Points[c].X))
                    continue;
                faces.AddRange(new[] { Vertex(a), Vertex(b), Vertex(c) });
                ++added;
            }

            if (count + fresh.Count > ushort.MaxValue)
                throw new InvalidDataException("Too many new points came back from Blender for one mesh.");
            if (fresh.Count > 0)
                newVertices[w.Mesh] = fresh;
            if (faces.Count > 0)
                newFaces[w.Mesh] = faces.ToArray();

            for (var t = 0; t + 2 < w.Triangles.Length; t += 3)
            {
                int a = w.Triangles[t], b = w.Triangles[t + 1], c = w.Triangles[t + 2];
                if (a == b || b == c || a == c)
                    continue; // no size in the model already
                if (!kept.Contains(Sorted(a, b, c)))
                    drop.Add((w.Mesh, t / 3));
            }
        }

        var bytes = original;
        if (moves.Count > 0)
        {
            // the first level of detail point by point; the others (and their shape keys) like the points near them
            var field  = new DisplacementField(lod0, lod0M);
            var lod0Of = new HashSet<int>(welded.Select(w => w.Mesh));
            bytes = MdlPatch.Move(bytes, (lod, mesh, v, p) =>
                lod == 0 && lod0Of.Contains(mesh)
                    ? moves.TryGetValue((mesh, v), out var d) ? p + d : p
                    : field.Move(p));
        }

        if (drop.Count > 0)
            bytes = MdlPatch.DropTriangles(bytes, drop);
        if (newVertices.Count > 0)
            bytes = MdlPatch.AddVertices(bytes, newVertices);
        if (newFaces.Count > 0)
            bytes = MdlPatch.AddTriangles(bytes, newFaces);
        return new Result(bytes, moved, most * 1000, drop.Count, added, missing) { NewPoints = newVertices.Values.Sum(v => v.Count) };
    }

    private static (int, int, int) Sorted(int a, int b, int c)
    {
        if (a > b) (a, b) = (b, a);
        if (b > c) (b, c) = (c, b);
        if (a > b) (a, b) = (b, a);
        return (a, b, c);
    }

    // ======== the exchange file ========
    // "MCX1", u32 parts; per part: u16 name bytes, UTF-8 name, u8 flags (1: for reference), u32 points, i32 id per point,
    // three f32 per point (game model space), u32 triangles, three u32 per triangle. Little-endian.

    public static byte[] Encode(IReadOnlyList<Part> parts)
    {
        var ms = new MemoryStream();
        var w  = new BinaryWriter(ms);
        w.Write("MCX1"u8);
        w.Write((uint)parts.Count);
        foreach (var p in parts)
        {
            var name = Encoding.UTF8.GetBytes(p.Name);
            w.Write((ushort)Math.Min(name.Length, ushort.MaxValue));
            w.Write(name, 0, Math.Min(name.Length, ushort.MaxValue));
            w.Write((byte)(p.Reference ? 1 : 0));
            w.Write((uint)p.Points.Length);
            foreach (var id in p.Ids)
                w.Write(id);
            foreach (var v in p.Points)
            {
                w.Write(v.X);
                w.Write(v.Y);
                w.Write(v.Z);
            }

            w.Write((uint)(p.Triangles.Length / 3));
            for (var i = 0; i < p.Triangles.Length / 3 * 3; ++i)
                w.Write((uint)p.Triangles[i]);
        }

        return ms.ToArray();
    }

    /// <summary> Reads an exchange file. Throws <see cref="InvalidDataException"/> when it is not one or is cut off. </summary>
    public static List<Part> Decode(byte[] bytes)
    {
        try
        {
            var r = new BinaryReader(new MemoryStream(bytes));
            if (!r.ReadBytes(4).AsSpan().SequenceEqual("MCX1"u8))
                throw new InvalidDataException("This is not a file Mod Closet's Blender add-on wrote.");
            var count = r.ReadUInt32();
            if (count > 4096)
                throw new InvalidDataException("The file from Blender is damaged.");
            var list = new List<Part>();
            for (var k = 0; k < count; ++k)
            {
                var name   = Encoding.UTF8.GetString(r.ReadBytes(r.ReadUInt16()));
                var flags  = r.ReadByte();
                var points = r.ReadUInt32();
                if (points > 4_000_000 || points * 16L > bytes.Length)
                    throw new InvalidDataException("The file from Blender is damaged.");
                var ids = new int[points];
                for (var i = 0; i < points; ++i)
                    ids[i] = r.ReadInt32();
                var pts = new Vector3[points];
                for (var i = 0; i < points; ++i)
                    pts[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                var tris = r.ReadUInt32();
                if (tris > 8_000_000 || tris * 12L > bytes.Length)
                    throw new InvalidDataException("The file from Blender is damaged.");
                var t = new int[tris * 3];
                for (var i = 0; i < t.Length; ++i)
                    t[i] = (int)Math.Min(r.ReadUInt32(), int.MaxValue);
                list.Add(new Part(name, (flags & 1) != 0, ids, pts, t));
            }

            return list;
        }
        catch (EndOfStreamException)
        {
            throw new InvalidDataException("The file from Blender is cut off.");
        }
    }

    // ======== the Blender side ========

    /// <summary> Run by Blender ("blender --python open.py"): loads the add-on from the folder and opens the piece. </summary>
    public const string OpenerSource = """
        # Written by Mod Closet 2: opens a piece in Blender. Blender runs this with --python.
        import importlib.util, os, sys
        folder = os.path.dirname(os.path.abspath(__file__))
        spec = importlib.util.spec_from_file_location("modcloset_blender", os.path.join(folder, "modcloset_blender.py"))
        mod = importlib.util.module_from_spec(spec)
        sys.modules["modcloset_blender"] = mod
        spec.loader.exec_module(mod)
        try:
            mod.register()
        except ValueError:
            pass  # installed as an add-on already
        mod.start(folder, "{TITLE}")
        """;

    /// <summary> The add-on: a "Mod Closet" tab in the 3D view's sidebar with "Send back to Mod Closet". Installable on its own too. </summary>
    public const string AddOnSource = """
        # Mod Closet 2's Blender add-on: opens a piece Mod Closet sends, and sends it back.
        # Points you move, faces you delete and new faces you make come back to the game model.
        bl_info = {
            "name": "Mod Closet",
            "author": "Mod Closet 2",
            "version": (1, 0, 0),
            "blender": (3, 0, 0),
            "location": "View3D > Sidebar > Mod Closet",
            "description": "Open pieces from Mod Closet 2 and send them back",
            "category": "Import-Export",
        }

        import os
        import struct

        import bpy


        def _read(path):
            with open(path, "rb") as f:
                data = f.read()
            if data[:4] != b"MCX1":
                raise ValueError("not a Mod Closet file")
            o = 4
            (count,) = struct.unpack_from("<I", data, o)
            o += 4
            parts = []
            for _ in range(count):
                (ln,) = struct.unpack_from("<H", data, o)
                o += 2
                name = data[o:o + ln].decode("utf-8")
                o += ln
                flags = data[o]
                o += 1
                (vc,) = struct.unpack_from("<I", data, o)
                o += 4
                ids = struct.unpack_from("<%di" % vc, data, o)
                o += 4 * vc
                pos = struct.unpack_from("<%df" % (vc * 3), data, o)
                o += 12 * vc
                (tc,) = struct.unpack_from("<I", data, o)
                o += 4
                tri = struct.unpack_from("<%dI" % (tc * 3), data, o)
                o += 12 * tc
                parts.append((name, flags, ids, pos, tri))
            return parts


        def _write(path, parts):
            out = bytearray(b"MCX1")
            out += struct.pack("<I", len(parts))
            for name, flags, ids, pos, tri in parts:
                raw = name.encode("utf-8")
                out += struct.pack("<H", len(raw)) + raw + struct.pack("<B", flags)
                out += struct.pack("<I", len(ids))
                out += struct.pack("<%di" % len(ids), *ids)
                out += struct.pack("<%df" % len(pos), *pos)
                out += struct.pack("<I", len(tri) // 3)
                out += struct.pack("<%dI" % len(tri), *tri)
            tmp = path + ".tmp"
            with open(tmp, "wb") as f:
                f.write(out)
            os.replace(tmp, path)


        def start(folder, title=""):
            # an empty new file: take Blender's start-up cube, camera and light away
            if not bpy.data.filepath:
                for ob in list(bpy.data.objects):
                    if ob.name in ("Cube", "Camera", "Light"):
                        bpy.data.objects.remove(ob, do_unlink=True)
            scene = bpy.context.scene
            scene["modcloset_folder"] = folder
            scene["modcloset_title"] = title
            piece = bpy.data.collections.new("Piece")
            body = bpy.data.collections.new("Your body (not sent back)")
            scene.collection.children.link(piece)
            scene.collection.children.link(body)
            mat = bpy.data.materials.new("Your body")
            mat.diffuse_color = (0.55, 0.6, 0.75, 1.0)
            for name, flags, ids, pos, tri in _read(os.path.join(folder, "piece.mcx")):
                # game space is Y up; Blender is Z up
                verts = [(pos[i * 3], -pos[i * 3 + 2], pos[i * 3 + 1]) for i in range(len(ids))]
                faces = [f for f in (tri[i * 3:i * 3 + 3] for i in range(len(tri) // 3)) if len(set(f)) == 3]
                me = bpy.data.meshes.new(name)
                me.from_pydata(verts, [], faces)
                if not flags & 1:
                    attr = me.attributes.new("mc_id", "INT", "POINT")
                    attr.data.foreach_set("value", ids)
                me.validate()
                me.update()
                ob = bpy.data.objects.new(name, me)
                if flags & 1:
                    body.objects.link(ob)
                    me.materials.append(mat)
                    ob.hide_select = True
                else:
                    piece.objects.link(ob)
                    ob["modcloset"] = 1
                    ob["modcloset_name"] = name  # Blender may shorten or number the object's own name


        class MODCLOSET_OT_send_back(bpy.types.Operator):
            bl_idname = "modcloset.send_back"
            bl_label = "Send back to Mod Closet"
            bl_description = "Send the piece back to Mod Closet, which checks it and offers to save it as a new mod"

            def execute(self, context):
                folder = context.scene.get("modcloset_folder")
                if not folder or not os.path.isdir(folder):
                    self.report({"ERROR"}, "This file was not opened from Mod Closet.")
                    return {"CANCELLED"}
                if context.object is not None and context.object.mode != "OBJECT":
                    bpy.ops.object.mode_set(mode="OBJECT")
                depsgraph = context.evaluated_depsgraph_get()
                parts = []
                for ob in context.scene.objects:
                    if ob.type != "MESH" or ob.get("modcloset") != 1:
                        continue
                    ev = ob.evaluated_get(depsgraph)
                    me = ev.to_mesh()
                    try:
                        me.calc_loop_triangles()
                        n = len(me.vertices)
                        ids = [-1] * n
                        attr = me.attributes.get("mc_id")
                        if attr is not None and attr.domain == "POINT" and attr.data_type == "INT":
                            attr.data.foreach_get("value", ids)
                        mw = ob.matrix_world
                        pos = []
                        for v in me.vertices:
                            p = mw @ v.co
                            pos += (p.x, p.z, -p.y)
                        tri = []
                        for t in me.loop_triangles:
                            tri += t.vertices
                        parts.append((ob.get("modcloset_name", ob.name), 0, ids, pos, tri))
                    finally:
                        ev.to_mesh_clear()
                _write(os.path.join(folder, "back.mcx"), parts)
                self.report({"INFO"}, "Sent to Mod Closet. Look at the piece's panel in the game.")
                return {"FINISHED"}


        class MODCLOSET_PT_panel(bpy.types.Panel):
            bl_space_type = "VIEW_3D"
            bl_region_type = "UI"
            bl_category = "Mod Closet"
            bl_label = "Mod Closet"

            def draw(self, context):
                col = self.layout.column()
                if not context.scene.get("modcloset_folder"):
                    col.label(text="Open a piece from Mod Closet's panel.")
                    return
                title = context.scene.get("modcloset_title", "")
                if title:
                    col.label(text=title)
                col.operator("modcloset.send_back", icon="EXPORT")
                col.label(text="Your body is there to see;")
                col.label(text="only the piece is sent back.")


        _classes = (MODCLOSET_OT_send_back, MODCLOSET_PT_panel)


        def register():
            for c in _classes:
                bpy.utils.register_class(c)


        def unregister():
            for c in reversed(_classes):
                bpy.utils.unregister_class(c)
        """;
}
