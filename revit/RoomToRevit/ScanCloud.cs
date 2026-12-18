// Walk-around scan points received from the headset, and the meshes made from them.
// Coordinates: metres, Revit axes (z up from the scanned floor).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace RoomToRevit
{
    public class ScanCloud : MeshInput
    {
        public const int BytesPerPoint = 28; // x,y,z,nx,ny,nz float32 + r,g,b,hits bytes
        public const int MaxPoints = 4_000_000;

        /// <summary>Detailed mesh for the OBJ/PLY export.</summary>
        public ScanMesh ExportMesh;
        /// <summary>Lighter mesh for the Revit layer.</summary>
        public ScanMesh RevitMesh;
        /// <summary>Camera photos taken while scanning (may be empty).</summary>
        public List<Keyframe> Keyframes = new List<Keyframe>();
        /// <summary>The detailed mesh with the photos laid on it, or null.</summary>
        public TexturedMesh Textured;
        /// <summary>Why there is no photo texture, if there isn't one.</summary>
        public string TextureNote;

        public static ScanCloud FromBytes(byte[] data, int offset, int count)
        {
            if (count < 0 || count > MaxPoints) throw new InvalidDataException($"Scan has {count} points, more than {MaxPoints}.");
            if (data.Length - offset < (long)count * BytesPerPoint) throw new InvalidDataException("Scan data is cut short.");
            var s = new ScanCloud
            {
                Count = count,
                X = new float[count], Y = new float[count], Z = new float[count],
                NX = new float[count], NY = new float[count], NZ = new float[count],
                R = new byte[count], G = new byte[count], B = new byte[count], Hits = new byte[count],
            };
            int o = offset;
            for (int i = 0; i < count; i++)
            {
                s.X[i] = BitConverter.ToSingle(data, o); s.Y[i] = BitConverter.ToSingle(data, o + 4); s.Z[i] = BitConverter.ToSingle(data, o + 8);
                s.NX[i] = BitConverter.ToSingle(data, o + 12); s.NY[i] = BitConverter.ToSingle(data, o + 16); s.NZ[i] = BitConverter.ToSingle(data, o + 20);
                s.R[i] = data[o + 24]; s.G[i] = data[o + 25]; s.B[i] = data[o + 26]; s.Hits[i] = data[o + 27];
                o += BytesPerPoint;
            }
            return s;
        }

        /// <summary>Builds both meshes and the photo texture. Slow (seconds), so call it off Revit's thread when possible.</summary>
        public void PrepareMeshes(int maxRevitTriangles = 120_000)
        {
            if (Count < 100) return;
            ExportMesh = SurfaceMesher.Build(this, 0.02);
            foreach (double v in new[] { 0.04, 0.06, 0.08, 0.12 })
            {
                RevitMesh = SurfaceMesher.Build(this, v);
                if (RevitMesh.TriangleCount <= maxRevitTriangles) break;
            }
            PrepareTexture();
        }

        /// <summary>The decoded camera photos (scan axes); freed once the scan layers are built.</summary>
        public List<TexView> Views;

        private void PrepareTexture()
        {
            if (Keyframes.Count == 0) { TextureNote = "No camera photos in this scan (made with an older headset app?)."; return; }
            if (ExportMesh == null || ExportMesh.TriangleCount == 0) return;
            var views = new List<TexView>();
            int failed = 0;
            foreach (var k in Keyframes)
            {
                try
                {
                    var (w, h, rgb) = PhotoDecoder.Decode(k.Jpeg, k.Thumb);
                    var v = new TexView { W = w, H = h, Rgb = rgb };
                    Array.Copy(k.Cam, 0, v.O, 0, 3); Array.Copy(k.Cam, 3, v.A, 0, 3);
                    Array.Copy(k.Cam, 6, v.B, 0, 3); Array.Copy(k.Cam, 9, v.C, 0, 3);
                    views.Add(v);
                }
                catch (Exception) { failed++; }
            }
            Views = views; // kept for the wall photo materials (WallPhotos)
            Textured = Texturer.Build(ExportMesh, views, 4096, 8192, RevitMesh);
            if (Textured == null) TextureNote = $"Photo texture skipped ({views.Count} usable photos, {failed} unreadable).";
            else TextureNote = $"Photo texture: {views.Count} photos cover {100.0 * Textured.TexturedTriangles / Math.Max(1, Textured.TotalTriangles):0}% of the mesh.";
        }
    }

    /// <summary>
    /// One camera photo from the headset and where it looked. Cam holds 12 floats: origin O, then
    /// A, B, C so that the pixel at (u, v) (0..1, v = 0 at the bottom) looks along A + u*B + v*C.
    /// Same axes as the scan points.
    /// </summary>
    public class Keyframe
    {
        public const int ThumbW = 16, ThumbH = 12;
        public const int HeaderBytes = 12 * 4 + 4 + 4 + ThumbW * ThumbH * 3 + 4;
        public const int MaxJpegBytes = 16 * 1024 * 1024;
        public const int MaxKeyframes = 1000;

        public float[] Cam = new float[12];
        public int W, H;
        /// <summary>Tiny RGB copy of the photo (row 0 = bottom), to check which way up the JPEG is.</summary>
        public byte[] Thumb;
        public byte[] Jpeg;

        /// <summary>Reads one photo at offset; returns the offset after it.</summary>
        public static int Read(byte[] d, int o, out Keyframe k)
        {
            if (d.Length - o < HeaderBytes) throw new InvalidDataException("Camera photo data is cut short.");
            k = new Keyframe();
            for (int i = 0; i < 12; i++) k.Cam[i] = BitConverter.ToSingle(d, o + 4 * i);
            o += 48;
            k.W = BitConverter.ToInt32(d, o); k.H = BitConverter.ToInt32(d, o + 4); o += 8;
            k.Thumb = new byte[ThumbW * ThumbH * 3];
            Buffer.BlockCopy(d, o, k.Thumb, 0, k.Thumb.Length); o += k.Thumb.Length;
            int len = BitConverter.ToInt32(d, o); o += 4;
            if (len < 0 || len > MaxJpegBytes || d.Length - o < len) throw new InvalidDataException("Camera photo data is cut short.");
            k.Jpeg = new byte[len];
            Buffer.BlockCopy(d, o, k.Jpeg, 0, len);
            return o + len;
        }
    }

    /// <summary>
    /// Reads the headset's message format: one JSON line, then optional binary scan points.
    /// Also used for .json and .r2rscan files saved on the headset.
    /// </summary>
    public static class RoomMessage
    {
        public static RoomData Parse(byte[] message)
        {
            int headLen = JsonEnd(message);
            var room = RoomData.Parse(Encoding.UTF8.GetString(message, 0, headLen));
            if (room.scanPoints > 0)
            {
                // Binary points start right after the newline that ends the JSON.
                int start = headLen;
                while (start < message.Length && message[start] != (byte)'\n') start++;
                room.Scan = ScanCloud.FromBytes(message, start + 1, room.scanPoints);

                // Camera photos follow the points.
                int o = start + 1 + room.scanPoints * ScanCloud.BytesPerPoint;
                int n = Math.Clamp(room.keyframes, 0, Keyframe.MaxKeyframes);
                try
                {
                    for (int i = 0; i < n; i++)
                    {
                        o = Keyframe.Read(message, o, out var k);
                        room.Scan.Keyframes.Add(k);
                    }
                }
                catch (InvalidDataException) { } // keep the photos that arrived whole
            }
            room.RawMessage = message;
            return room;
        }

        /// <summary>Length of the leading JSON object (works for one-line and pretty-printed JSON).</summary>
        public static int JsonEnd(byte[] b)
        {
            int depth = 0; bool inString = false, escape = false, started = false;
            for (int i = 0; i < b.Length; i++)
            {
                byte c = b[i];
                if (inString)
                {
                    if (escape) escape = false;
                    else if (c == (byte)'\\') escape = true;
                    else if (c == (byte)'"') inString = false;
                    continue;
                }
                if (c == (byte)'"') inString = true;
                else if (c == (byte)'{') { depth++; started = true; }
                else if (c == (byte)'}') { depth--; if (started && depth == 0) return i + 1; }
            }
            throw new InvalidDataException("The scan's text part is incomplete.");
        }

        public static RoomData Load(string path) => Parse(File.ReadAllBytes(path));
    }
}
