// Saves the scan as files other programs can open.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace RoomToRevit
{
    public static class MeshExport
    {
        /// <summary>
        /// OBJ with vertex colours ("v x y z r g b"), Y-up like most viewers expect
        /// (Revit x, y, z becomes OBJ x, z, -y). Opens in Blender, MeshLab, CloudCompare.
        /// </summary>
        public static void WriteObj(string path, ScanMesh m, Func<float, float, float, (float, float, float)> xf)
        {
            var ci = CultureInfo.InvariantCulture;
            using var w = new StreamWriter(path, false, new UTF8Encoding(false));
            w.WriteLine("# Room to Revit walk-around scan (metres, Y up). Vertex colours as 'v x y z r g b'.");
            for (int i = 0; i < m.VertexCount; i++)
            {
                var (x, y, z) = xf(m.V[3 * i], m.V[3 * i + 1], m.V[3 * i + 2]);
                w.Write("v ");
                w.Write(x.ToString("0.####", ci)); w.Write(' ');
                w.Write(z.ToString("0.####", ci)); w.Write(' ');
                w.Write((-y).ToString("0.####", ci)); w.Write(' ');
                w.Write((m.C[3 * i] / 255f).ToString("0.###", ci)); w.Write(' ');
                w.Write((m.C[3 * i + 1] / 255f).ToString("0.###", ci)); w.Write(' ');
                w.WriteLine((m.C[3 * i + 2] / 255f).ToString("0.###", ci));
            }
            for (int t = 0; t < m.TriangleCount; t++)
                w.WriteLine($"f {m.T[3 * t] + 1} {m.T[3 * t + 1] + 1} {m.T[3 * t + 2] + 1}");
        }

        /// <summary>
        /// OBJ with the real photo texture: writes name.obj, name.mtl and the texture image is
        /// expected next to them as textureFile. Y-up like WriteObj.
        /// </summary>
        public static void WriteTexturedObj(string objPath, ScanMesh m, TexturedMesh tm, string textureFile,
            Func<float, float, float, (float, float, float)> xf, bool zUp = false)
        {
            var ci = CultureInfo.InvariantCulture;
            string mtlPath = Path.ChangeExtension(objPath, ".mtl");
            File.WriteAllText(mtlPath,
                "# Room to Revit scan texture\nnewmtl scan\nKa 1 1 1\nKd 1 1 1\nKs 0 0 0\nillum 1\nmap_Kd " + textureFile + "\n",
                new UTF8Encoding(false));

            using var w = new StreamWriter(objPath, false, new UTF8Encoding(false));
            w.WriteLine(zUp ? "# Room to Revit walk-around scan with photo texture (metres, Revit axes, Z up)."
                            : "# Room to Revit walk-around scan with photo texture (metres, Y up).");
            w.WriteLine("mtllib " + Path.GetFileName(mtlPath));
            for (int i = 0; i < m.VertexCount; i++)
            {
                var (x, y, z) = xf(m.V[3 * i], m.V[3 * i + 1], m.V[3 * i + 2]);
                w.Write("v ");
                w.Write(x.ToString("0.####", ci)); w.Write(' ');
                if (zUp) { w.Write(y.ToString("0.####", ci)); w.Write(' '); w.WriteLine(z.ToString("0.####", ci)); continue; }
                w.Write(z.ToString("0.####", ci)); w.Write(' ');
                w.WriteLine((-y).ToString("0.####", ci));
            }
            // Texture coordinates: corners of neighbouring triangles share them, so write each once.
            var vt = new Dictionary<long, int>();
            var corner = new int[m.TriangleCount * 3];
            double inv = 1.0 / tm.AtlasSize;
            for (int c = 0; c < corner.Length; c++)
            {
                int px = tm.UV[2 * c], py = tm.UV[2 * c + 1];
                long key = ((long)px << 32) | (uint)py;
                if (!vt.TryGetValue(key, out int id))
                {
                    id = vt.Count + 1;
                    vt[key] = id;
                    w.Write("vt ");
                    w.Write((px * inv).ToString("0.######", ci)); w.Write(' ');
                    w.WriteLine((py * inv).ToString("0.######", ci));
                }
                corner[c] = id;
            }
            w.WriteLine("usemtl scan");
            for (int t = 0; t < m.TriangleCount; t++)
                w.WriteLine($"f {m.T[3 * t] + 1}/{corner[3 * t]} {m.T[3 * t + 1] + 1}/{corner[3 * t + 1]} {m.T[3 * t + 2] + 1}/{corner[3 * t + 2]}");
        }

        /// <summary>Binary PLY mesh with vertex colours, Z up (same axes as Revit, metres).</summary>
        public static void WritePlyMesh(string path, ScanMesh m, Func<float, float, float, (float, float, float)> xf)
        {
            using var fs = File.Create(path);
            var head = "ply\nformat binary_little_endian 1.0\ncomment Room to Revit scan, metres, Z up\n" +
                       $"element vertex {m.VertexCount}\nproperty float x\nproperty float y\nproperty float z\n" +
                       "property uchar red\nproperty uchar green\nproperty uchar blue\n" +
                       $"element face {m.TriangleCount}\nproperty list uchar int vertex_indices\nend_header\n";
            var hb = Encoding.ASCII.GetBytes(head);
            fs.Write(hb, 0, hb.Length);
            using var w = new BinaryWriter(fs);
            for (int i = 0; i < m.VertexCount; i++)
            {
                var (x, y, z) = xf(m.V[3 * i], m.V[3 * i + 1], m.V[3 * i + 2]);
                w.Write(x); w.Write(y); w.Write(z);
                w.Write(m.C[3 * i]); w.Write(m.C[3 * i + 1]); w.Write(m.C[3 * i + 2]);
            }
            for (int t = 0; t < m.TriangleCount; t++)
            {
                w.Write((byte)3); w.Write(m.T[3 * t]); w.Write(m.T[3 * t + 1]); w.Write(m.T[3 * t + 2]);
            }
        }

        /// <summary>Binary PLY point cloud with colours and normals, Z up, metres.</summary>
        public static void WritePlyPoints(string path, ScanCloud s, Func<float, float, float, (float, float, float)> xf)
        {
            using var fs = File.Create(path);
            var head = "ply\nformat binary_little_endian 1.0\ncomment Room to Revit scan points, metres, Z up\n" +
                       $"element vertex {s.Count}\nproperty float x\nproperty float y\nproperty float z\n" +
                       "property float nx\nproperty float ny\nproperty float nz\n" +
                       "property uchar red\nproperty uchar green\nproperty uchar blue\nend_header\n";
            var hb = Encoding.ASCII.GetBytes(head);
            fs.Write(hb, 0, hb.Length);
            using var w = new BinaryWriter(fs);
            for (int i = 0; i < s.Count; i++)
            {
                var (x, y, z) = xf(s.X[i], s.Y[i], s.Z[i]);
                w.Write(x); w.Write(y); w.Write(z);
                w.Write(s.NX[i]); w.Write(s.NY[i]); w.Write(s.NZ[i]);
                w.Write(s.R[i]); w.Write(s.G[i]); w.Write(s.B[i]);
            }
        }
    }
}
