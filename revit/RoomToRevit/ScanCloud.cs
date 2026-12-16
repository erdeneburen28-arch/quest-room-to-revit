// Walk-around scan points received from the headset, and the meshes made from them.
// Coordinates: metres, Revit axes (z up from the scanned floor).
using System;
using System.IO;
using System.Text;

namespace RoomToRevit
{
    public class ScanCloud
    {
        public const int BytesPerPoint = 28; // x,y,z,nx,ny,nz float32 + r,g,b,hits bytes
        public const int MaxPoints = 4_000_000;

        public int Count;
        public float[] X, Y, Z, NX, NY, NZ;
        public byte[] R, G, B, Hits;

        /// <summary>Detailed mesh for the OBJ/PLY export.</summary>
        public ScanMesh ExportMesh;
        /// <summary>Lighter mesh for the Revit layer.</summary>
        public ScanMesh RevitMesh;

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

        /// <summary>Builds both meshes. Slow (seconds), so call it off Revit's thread when possible.</summary>
        public void PrepareMeshes(int maxRevitTriangles = 120_000)
        {
            if (Count < 100) return;
            ExportMesh = SurfaceMesher.Build(this, 0.02);
            foreach (double v in new[] { 0.04, 0.06, 0.08, 0.12 })
            {
                RevitMesh = SurfaceMesher.Build(this, v);
                if (RevitMesh.TriangleCount <= maxRevitTriangles) break;
            }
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
