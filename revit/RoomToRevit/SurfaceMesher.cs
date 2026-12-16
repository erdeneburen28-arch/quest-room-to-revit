// Turns scan points (with normals and colours) into a coloured triangle mesh.
//
// Step 1: each point "votes" a signed distance into nearby voxels along its normal
//         (positive = in front of the surface, where the headset was looking from).
// Step 2: Surface Nets: one vertex per voxel cube where the sign changes, and a quad
//         for every voxel edge that crosses the surface.
// Units: metres. Works in any axes (Revit or Unity).
//
// SHARED FILE: an identical copy lives in quest/Assets/RoomToRevit/SurfaceMesher.cs.
// Keep both the same.
using System;
using System.Collections.Generic;

namespace RoomToRevit
{
    /// <summary>Points to mesh: position, normal (facing where they were seen from), colour, sample count.</summary>
    public class MeshInput
    {
        public int Count;
        public float[] X, Y, Z, NX, NY, NZ;
        public byte[] R, G, B, Hits;
    }

    public class ScanMesh
    {
        public List<float> V = new List<float>();     // x,y,z per vertex
        public List<byte> C = new List<byte>();       // r,g,b per vertex
        public List<int> T = new List<int>();         // 3 vertex indices per triangle
        public double VoxelSize;
        public int VertexCount => V.Count / 3;
        public int TriangleCount => T.Count / 3;
    }

    public static class SurfaceMesher
    {
        private struct Vox { public float Sdf, W, R, G, B; }

        private const long Bias = 1 << 20;
        private static long Key(long i, long j, long k) => ((i + Bias) << 42) | ((j + Bias) << 21) | (k + Bias);

        public static ScanMesh Build(MeshInput s, double voxel)
        {
            float v = (float)voxel;
            float trunc = 3f * v;      // how far in front/behind a point votes
            float lateral = 1.5f * v;  // how far sideways a point votes
            int reach = 3;

            var index = new Dictionary<long, int>(Math.Min(s.Count * 8, 4_000_000));
            var vox = new List<Vox>(Math.Min(s.Count * 8, 4_000_000));

            for (int p = 0; p < s.Count; p++)
            {
                float px = s.X[p], py = s.Y[p], pz = s.Z[p];
                float nx = s.NX[p], ny = s.NY[p], nz = s.NZ[p];
                float nl = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                if (nl < 0.5f) continue;
                nx /= nl; ny /= nl; nz /= nl;
                float conf = Math.Min(s.Hits[p], (byte)8) / 8f; // seen more often = more trusted

                int ci = (int)MathF.Floor(px / v), cj = (int)MathF.Floor(py / v), ck = (int)MathF.Floor(pz / v);
                for (int i = ci - reach; i <= ci + reach; i++)
                for (int j = cj - reach; j <= cj + reach; j++)
                for (int k = ck - reach; k <= ck + reach; k++)
                {
                    // voxel centre
                    float dx = (i + 0.5f) * v - px, dy = (j + 0.5f) * v - py, dz = (k + 0.5f) * v - pz;
                    float d = dx * nx + dy * ny + dz * nz;
                    if (d > trunc || d < -trunc) continue;
                    float lx = dx - d * nx, ly = dy - d * ny, lz = dz - d * nz;
                    float l2 = lx * lx + ly * ly + lz * lz;
                    if (l2 > lateral * lateral) continue;
                    float w = MathF.Exp(-l2 / (v * v)) * (0.3f + 0.7f * conf);

                    long key = Key(i, j, k);
                    if (!index.TryGetValue(key, out int idx))
                    {
                        idx = vox.Count;
                        index[key] = idx;
                        vox.Add(default);
                    }
                    var x = vox[idx];
                    x.Sdf += w * d; x.W += w;
                    x.R += w * s.R[p]; x.G += w * s.G[p]; x.B += w * s.B[p];
                    vox[idx] = x;
                }
            }

            var mesh = new ScanMesh { VoxelSize = voxel };
            const float minW = 0.3f;

            bool Get(long i, long j, long k, out Vox o)
            {
                if (index.TryGetValue(Key(i, j, k), out int idx) && vox[idx].W >= minW) { o = vox[idx]; return true; }
                o = default; return false;
            }

            // ---- One vertex per cube (cube min corner = voxel i,j,k; corners are voxel centres) ----
            var cubeVertex = new Dictionary<long, int>();
            var corner = new Vox[8];
            var cornerPos = new (float x, float y, float z)[8];
            var seen = new HashSet<long>();
            foreach (var kv in index)
            {
                // Any cube that has this voxel as a corner may hold the surface.
                long key = kv.Key;
                long bi = ((key >> 42) & 0x1FFFFF) - Bias, bj = ((key >> 21) & 0x1FFFFF) - Bias, bk = (key & 0x1FFFFF) - Bias;
                for (int a = -1; a <= 0; a++)
                for (int b = -1; b <= 0; b++)
                for (int c = -1; c <= 0; c++)
                {
                    long ci = bi + a, cj = bj + b, ck = bk + c;
                    long ck2 = Key(ci, cj, ck);
                    if (!seen.Add(ck2)) continue;

                    bool ok = true; int inside = 0;
                    for (int n = 0; n < 8 && ok; n++)
                    {
                        int ox = n & 1, oy = (n >> 1) & 1, oz = (n >> 2) & 1;
                        ok = Get(ci + ox, cj + oy, ck + oz, out corner[n]);
                        cornerPos[n] = ((ci + ox + 0.5f) * v, (cj + oy + 0.5f) * v, (ck + oz + 0.5f) * v);
                        if (ok && corner[n].Sdf / corner[n].W < 0) inside++;
                    }
                    if (!ok || inside == 0 || inside == 8) continue;

                    // Average of the points where the 12 cube edges cross zero.
                    float sx = 0, sy = 0, sz = 0, cr = 0, cg = 0, cb = 0, cw = 0; int cnt = 0;
                    for (int e = 0; e < 12; e++)
                    {
                        int n0 = Edge[e, 0], n1 = Edge[e, 1];
                        float d0 = corner[n0].Sdf / corner[n0].W, d1 = corner[n1].Sdf / corner[n1].W;
                        if ((d0 < 0) == (d1 < 0)) continue;
                        float t = d0 / (d0 - d1);
                        sx += cornerPos[n0].x + t * (cornerPos[n1].x - cornerPos[n0].x);
                        sy += cornerPos[n0].y + t * (cornerPos[n1].y - cornerPos[n0].y);
                        sz += cornerPos[n0].z + t * (cornerPos[n1].z - cornerPos[n0].z);
                        cnt++;
                    }
                    for (int n = 0; n < 8; n++) { cr += corner[n].R; cg += corner[n].G; cb += corner[n].B; cw += corner[n].W; }
                    if (cnt == 0) continue;

                    cubeVertex[ck2] = mesh.VertexCount;
                    mesh.V.Add(sx / cnt); mesh.V.Add(sy / cnt); mesh.V.Add(sz / cnt);
                    mesh.C.Add(ToByte(cr / cw)); mesh.C.Add(ToByte(cg / cw)); mesh.C.Add(ToByte(cb / cw));
                }
            }

            // ---- One quad per voxel edge that crosses the surface ----
            foreach (var kv in index)
            {
                var a = vox[kv.Value];
                if (a.W < minW) continue;
                long key = kv.Key;
                long i = ((key >> 42) & 0x1FFFFF) - Bias, j = ((key >> 21) & 0x1FFFFF) - Bias, k = (key & 0x1FFFFF) - Bias;
                bool aIn = a.Sdf / a.W < 0;

                // +x edge: cubes around it, counter-clockwise seen from +x
                if (Get(i + 1, j, k, out var bx) && (bx.Sdf / bx.W < 0) != aIn)
                    Quad(mesh, cubeVertex, aIn, Key(i, j - 1, k - 1), Key(i, j, k - 1), Key(i, j, k), Key(i, j - 1, k));
                // +y edge: counter-clockwise seen from +y (z, then x)
                if (Get(i, j + 1, k, out var by) && (by.Sdf / by.W < 0) != aIn)
                    Quad(mesh, cubeVertex, aIn, Key(i - 1, j, k - 1), Key(i - 1, j, k), Key(i, j, k), Key(i, j, k - 1));
                // +z edge: counter-clockwise seen from +z (x, then y)
                if (Get(i, j, k + 1, out var bz) && (bz.Sdf / bz.W < 0) != aIn)
                    Quad(mesh, cubeVertex, aIn, Key(i - 1, j - 1, k), Key(i, j - 1, k), Key(i, j, k), Key(i - 1, j, k));
            }
            return mesh;
        }

        // Edge from an "inside" voxel to an "outside" one: the surface faces the outside voxel.
        private static void Quad(ScanMesh m, Dictionary<long, int> cv, bool firstInside, long q0, long q1, long q2, long q3)
        {
            if (!cv.TryGetValue(q0, out int a) || !cv.TryGetValue(q1, out int b) ||
                !cv.TryGetValue(q2, out int c) || !cv.TryGetValue(q3, out int d)) return;
            if (firstInside) { Tri(m, a, b, c); Tri(m, a, c, d); }
            else { Tri(m, a, c, b); Tri(m, a, d, c); }
        }

        private static void Tri(ScanMesh m, int a, int b, int c) { m.T.Add(a); m.T.Add(b); m.T.Add(c); }

        private static byte ToByte(float f) => (byte)Math.Clamp((int)MathF.Round(f), 0, 255);

        // Cube corners n = x + 2y + 4z; the 12 edges between them.
        private static readonly int[,] Edge =
        {
            {0,1},{2,3},{4,5},{6,7}, // along x
            {0,2},{1,3},{4,6},{5,7}, // along y
            {0,4},{1,5},{2,6},{3,7}, // along z
        };
    }
}
