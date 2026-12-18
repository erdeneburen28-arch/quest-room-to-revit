// Lays real camera photos onto the scan mesh ("wallpapering"), producing one texture image
// (an "atlas") plus texture coordinates for every triangle corner.
//
// How it works:
//   1. Every pair of triangles that make up one small square of the mesh gets its own little
//      square of pixels in the atlas.
//   2. For each triangle we look for the photos that saw it best: facing it, close to it,
//      and not blocked by something in front (checked with a small depth image per photo).
//   3. Every atlas pixel finds its 3D spot on the mesh, looks it up in the best 3 photos
//      and blends their colours. Spots no photo saw keep the scan's own colour.
//
// Units: metres. Works in any axes, as long as the mesh and the photos use the same ones.
//
// SHARED FILE: an identical copy lives in quest/Assets/RoomToRevit/Texturer.cs.
// Keep both the same.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RoomToRevit
{
    /// <summary>
    /// One camera photo and where it was taken from. Pinhole model: the pixel at (u, v)
    /// (0..1, v = 0 at the bottom) looks along O + t * (A + u*B + v*C).
    /// </summary>
    public class TexView
    {
        public float[] O = new float[3], A = new float[3], B = new float[3], C = new float[3];
        public int W, H;
        /// <summary>RGB, 3 bytes per pixel, row 0 = bottom of the photo (v = 0).</summary>
        public byte[] Rgb;

        // Derived by Prepare()
        internal float Fx, Fy, Fz;       // unit normal of the image plane (camera forward)
        internal float AdotF;            // depth of the image plane along F
        internal float[] Bd = new float[3], Cd = new float[3]; // dual vectors: u = (p - A)·Bd
        internal float[] Depth;          // small depth image, metres along F
        internal int DW, DH;

        internal bool Prepare()
        {
            if (Rgb == null || W <= 0 || H <= 0 || Rgb.Length < W * H * 3) return false;
            float nx = B[1] * C[2] - B[2] * C[1], ny = B[2] * C[0] - B[0] * C[2], nz = B[0] * C[1] - B[1] * C[0];
            float nl = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
            if (nl < 1e-9f) return false;
            nx /= nl; ny /= nl; nz /= nl;
            float ad = A[0] * nx + A[1] * ny + A[2] * nz;
            if (MathF.Abs(ad) < 1e-6f) return false;
            if (ad < 0) { nx = -nx; ny = -ny; nz = -nz; ad = -ad; }
            Fx = nx; Fy = ny; Fz = nz; AdotF = ad;

            float bb = Dot(B, B), bc = Dot(B, C), cc = Dot(C, C);
            float det = bb * cc - bc * bc;
            if (MathF.Abs(det) < 1e-12f) return false;
            float i00 = cc / det, i01 = -bc / det, i11 = bb / det;
            for (int k = 0; k < 3; k++)
            {
                Bd[k] = i00 * B[k] + i01 * C[k];
                Cd[k] = i01 * B[k] + i11 * C[k];
            }
            return true;
        }

        /// <summary>Projects a point. Returns false if it is behind the camera.</summary>
        internal bool Project(float x, float y, float z, out float u, out float v, out float depth)
        {
            float wx = x - O[0], wy = y - O[1], wz = z - O[2];
            depth = wx * Fx + wy * Fy + wz * Fz;
            u = v = 0;
            if (depth < 0.05f) return false;
            float s = AdotF / depth;
            float px = wx * s - A[0], py = wy * s - A[1], pz = wz * s - A[2];
            u = px * Bd[0] + py * Bd[1] + pz * Bd[2];
            v = px * Cd[0] + py * Cd[1] + pz * Cd[2];
            return true;
        }

        private static float Dot(float[] a, float[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    }

    /// <summary>
    /// Straight-on photos of flat surfaces (a wall, the floor, the ceiling): every pixel of a
    /// rectangle in space is looked up in the photos that saw that spot best. Used for the photo
    /// materials on Revit walls. Prepare once, then Render each surface.
    /// </summary>
    public sealed class PlanePhotos
    {
        private const int Tile = 32, Best = 3;
        private readonly List<TexView> _vs = new List<TexView>();
        public int PhotoCount => _vs.Count;

        public PlanePhotos(IList<TexView> views, ScanMesh occluder)
        {
            if (views == null) return;
            foreach (var v in views) if (v != null && v.Prepare()) _vs.Add(v);
            if (occluder != null && occluder.TriangleCount > 0)
            {
                var OV = occluder.V.ToArray(); var OT = occluder.T.ToArray();
                Parallel.For(0, _vs.Count, i => Texturer.RenderDepthFor(_vs[i], OV, OT));
            }
        }

        /// <summary>
        /// RGB image (row 0 = bottom) of the rectangle origin + s*u + t*v (s, t in 0..1), w x h pixels.
        /// coverage = share of pixels that a photo saw without anything in front.
        /// </summary>
        public byte[] Render(float[] o, float[] u, float[] v, int w, int h, out float coverage)
        {
            coverage = 0;
            if (_vs.Count == 0 || w <= 0 || h <= 0) return null;
            var img = new byte[w * h * 3];
            float nx = u[1] * v[2] - u[2] * v[1], ny = u[2] * v[0] - u[0] * v[2], nz = u[0] * v[1] - u[1] * v[0];
            float nl = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
            if (nl < 1e-9f) return null;
            nx /= nl; ny /= nl; nz /= nl;
            int tx = (w + Tile - 1) / Tile, ty = (h + Tile - 1) / Tile;
            int seen = 0;
            Parallel.For(0, tx * ty, ti =>
            {
                int x0 = (ti % tx) * Tile, y0 = (ti / tx) * Tile;
                int x1 = Math.Min(w, x0 + Tile), y1 = Math.Min(h, y0 + Tile);
                var best = new int[Best]; var score = new float[Best];
                int n = Pick(o, u, v, nx, ny, nz, (x0 + x1) * 0.5f / w, (y0 + y1) * 0.5f / h, true, best, score);
                bool occlusionChecked = n > 0;
                if (n == 0) n = Pick(o, u, v, nx, ny, nz, (x0 + x1) * 0.5f / w, (y0 + y1) * 0.5f / h, false, best, score);
                int local = 0;
                for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    float s = (x + 0.5f) / w, t = (y + 0.5f) / h;
                    float X = o[0] + s * u[0] + t * v[0], Y = o[1] + s * u[1] + t * v[1], Z = o[2] + s * u[2] + t * v[2];
                    float r = 0, g = 0, b = 0, ws = 0;
                    for (int k = 0; k < n; k++)
                    {
                        var view = _vs[best[k]];
                        if (!view.Project(X, Y, Z, out float pu, out float pv, out float d)) continue;
                        if (pu < 0 || pu > 1 || pv < 0 || pv > 1) continue;
                        if (occlusionChecked && view.Depth != null && !Clear(view, pu, pv, d)) continue;
                        Texturer.SampleFor(view, pu, pv, out float sr, out float sg, out float sb);
                        r += score[k] * sr; g += score[k] * sg; b += score[k] * sb; ws += score[k];
                    }
                    int oi = (y * w + x) * 3;
                    if (ws <= 0) { img[oi] = img[oi + 1] = img[oi + 2] = 128; continue; }
                    img[oi] = (byte)Math.Clamp((int)(r / ws + 0.5f), 0, 255);
                    img[oi + 1] = (byte)Math.Clamp((int)(g / ws + 0.5f), 0, 255);
                    img[oi + 2] = (byte)Math.Clamp((int)(b / ws + 0.5f), 0, 255);
                    if (occlusionChecked) local++;
                }
                Interlocked.Add(ref seen, local);
            });
            coverage = seen / (float)(w * h);
            return img;
        }

        // Flat surfaces sit a few cm off the scanned surface, so allow more slack than the mesh texture does.
        private static bool Clear(TexView v, float u, float vv, float depth)
        {
            int x = Math.Clamp((int)(u * v.DW), 0, v.DW - 1), y = Math.Clamp((int)(vv * v.DH), 0, v.DH - 1);
            return depth <= v.Depth[y * v.DW + x] + 0.15f + 0.03f * depth;
        }

        private int Pick(float[] o, float[] u, float[] v, float nx, float ny, float nz, float s, float t, bool occl, int[] best, float[] score)
        {
            float mx = o[0] + s * u[0] + t * v[0], my = o[1] + s * u[1] + t * v[1], mz = o[2] + s * u[2] + t * v[2];
            int n = 0;
            for (int vi = 0; vi < _vs.Count; vi++)
            {
                var view = _vs[vi];
                float dx = view.O[0] - mx, dy = view.O[1] - my, dz = view.O[2] - mz;
                float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                if (dist < 1e-3f) continue;
                float cos = MathF.Abs(dx * nx + dy * ny + dz * nz) / dist;
                if (cos < 0.2f) continue;
                if (!view.Project(mx, my, mz, out float pu, out float pv, out float depth)) continue;
                if (pu < 0.02f || pu > 0.98f || pv < 0.02f || pv > 0.98f) continue;
                if (occl && view.Depth != null && !Clear(view, pu, pv, depth)) continue;
                float ru = pu - 0.5f, rv = pv - 0.5f;
                float sc = cos * cos * (1f - 1.2f * (ru * ru + rv * rv)) / (depth * depth);
                sc *= sc;
                int pos = n < best.Length ? n : best.Length;
                while (pos > 0 && score[pos - 1] < sc) pos--;
                if (pos >= best.Length) continue;
                int last = Math.Min(n, best.Length - 1);
                for (int k = last; k > pos; k--) { best[k] = best[k - 1]; score[k] = score[k - 1]; }
                best[pos] = vi; score[pos] = sc;
                if (n < best.Length) n++;
            }
            int keep = n;
            for (int k = 1; k < n; k++) if (score[k] < score[0] * 0.15f) { keep = k; break; }
            return keep;
        }
    }

    public class TexturedMesh
    {
        public int AtlasSize;
        /// <summary>RGB, 3 bytes per pixel, row 0 = bottom (texture v = 0).</summary>
        public byte[] Atlas;
        /// <summary>Atlas pixel position of every triangle corner: x, y per corner, 6 per triangle.
        /// Texture coordinate = value / AtlasSize.</summary>
        public int[] UV;
        public int TexturedTriangles, TotalTriangles;
    }

    public static class Texturer
    {
        private const int ViewsPerTriangle = 3;
        private const int DepthW = 160, DepthH = 120;

        /// <summary>
        /// Textures the mesh with the photos. atlasSize is the starting size; it doubles up to
        /// maxAtlasSize when the mesh has too many triangles for sharp detail. Returns null if
        /// there are no usable photos or the mesh does not fit.
        /// </summary>
        public static TexturedMesh Build(ScanMesh m, IList<TexView> views, int atlasSize, int maxAtlasSize,
            ScanMesh occluder = null, int minCell = 8)
        {
            if (m == null || m.TriangleCount == 0 || views == null) return null;
            var vs = new List<TexView>();
            foreach (var v in views) if (v != null && v.Prepare()) vs.Add(v);
            if (vs.Count == 0) return null;

            var V = m.V.ToArray();
            var T = m.T.ToArray();
            int nt = T.Length / 3;

            // ---- 1. Pair triangles that share an edge (Surface Nets makes them two per square) ----
            var cells = new List<(int t1, int t2)>(nt / 2 + 1);
            for (int t = 0; t < nt; t++)
            {
                if (t + 1 < nt && SharedEdge(T, t, t + 1, out _, out _)) { cells.Add((t, t + 1)); t++; }
                else cells.Add((t, -1));
            }

            int size = atlasSize, per, cell;
            while (true)
            {
                per = (int)Math.Ceiling(Math.Sqrt(cells.Count));
                cell = size / per;
                if (cell >= minCell || size >= maxAtlasSize) break;
                size *= 2;
            }
            if (cell < 4) return null;

            // ---- 2. Depth image per photo, to know what each photo could really see ----
            var occ = occluder ?? m;
            var OV = occ.V.ToArray();
            var OT = occ.T.ToArray();
            Parallel.For(0, vs.Count, i => RenderDepth(vs[i], OV, OT));

            var result = new TexturedMesh
            {
                AtlasSize = size,
                Atlas = new byte[size * size * 3],
                UV = new int[nt * 6],
                TotalTriangles = nt,
            };
            int textured = 0;

            // ---- 3. Fill each cell ----
            Parallel.For(0, cells.Count, () => new Scratch(), (ci, loop, sc) =>
            {
                var (t1, t2) = cells[ci];
                int x0 = (ci % per) * cell, y0 = (ci / per) * cell;
                int lo = 1, hi = cell - 1;
                // Corners in atlas pixels: lower-left triangle (P00, P10, P01), upper-right (P11, P01, P10).
                int[] c1, c2 = null;
                if (t2 >= 0)
                {
                    SharedEdge(T, t1, t2, out int e0, out int e1);
                    int a1 = Apex(T, t1, e0, e1), a2 = Apex(T, t2, e0, e1);
                    // e0 -> (hi, lo), e1 -> (lo, hi), apex1 -> (lo, lo), apex2 -> (hi, hi)
                    c1 = CornersFor(T, t1, (e0, hi, lo), (e1, lo, hi), (a1, lo, lo), x0, y0);
                    c2 = CornersFor(T, t2, (e0, hi, lo), (e1, lo, hi), (a2, hi, hi), x0, y0);
                }
                else
                {
                    c1 = new[] { x0 + lo, y0 + lo, x0 + hi, y0 + lo, x0 + lo, y0 + hi };
                }
                Array.Copy(c1, 0, result.UV, t1 * 6, 6);
                if (t2 >= 0) Array.Copy(c2, 0, result.UV, t2 * 6, 6);

                int n1 = PickViews(vs, V, T, t1, sc.Best1, sc.Score1);
                int n2 = t2 >= 0 ? PickViews(vs, V, T, t2, sc.Best2, sc.Score2) : 0;
                if (n1 > 0) Interlocked.Increment(ref textured);
                if (n2 > 0) Interlocked.Increment(ref textured);

                for (int j = 0; j < cell; j++)
                for (int i = 0; i < cell; i++)
                {
                    float px = x0 + i + 0.5f, py = y0 + j + 0.5f;
                    bool upper = t2 >= 0 && (i + 0.5f) + (j + 0.5f) > cell;
                    int t = upper ? t2 : t1;
                    int[] c = upper ? c2 : c1;
                    Bary(c, px, py, out float w0, out float w1, out float w2);
                    int a = T[3 * t], b = T[3 * t + 1], d = T[3 * t + 2];
                    float X = w0 * V[3 * a] + w1 * V[3 * b] + w2 * V[3 * d];
                    float Y = w0 * V[3 * a + 1] + w1 * V[3 * b + 1] + w2 * V[3 * d + 1];
                    float Z = w0 * V[3 * a + 2] + w1 * V[3 * b + 2] + w2 * V[3 * d + 2];

                    float r = 0, g = 0, bl = 0, wsum = 0;
                    int n = upper ? n2 : n1;
                    int[] best = upper ? sc.Best2 : sc.Best1;
                    float[] score = upper ? sc.Score2 : sc.Score1;
                    for (int k = 0; k < n; k++)
                    {
                        var view = vs[best[k]];
                        if (!view.Project(X, Y, Z, out float u, out float v, out _)) continue;
                        if (u < 0 || u > 1 || v < 0 || v > 1) continue;
                        Sample(view, u, v, out float sr, out float sg, out float sb);
                        float w = score[k];
                        r += w * sr; g += w * sg; bl += w * sb; wsum += w;
                    }
                    if (wsum <= 0)
                    {
                        // No photo saw this spot: use the scan's own colour.
                        r = w0 * m.C[3 * a] + w1 * m.C[3 * b] + w2 * m.C[3 * d];
                        g = w0 * m.C[3 * a + 1] + w1 * m.C[3 * b + 1] + w2 * m.C[3 * d + 1];
                        bl = w0 * m.C[3 * a + 2] + w1 * m.C[3 * b + 2] + w2 * m.C[3 * d + 2];
                        wsum = 1;
                    }
                    int o = ((y0 + j) * size + (x0 + i)) * 3;
                    result.Atlas[o] = ToByte(r / wsum);
                    result.Atlas[o + 1] = ToByte(g / wsum);
                    result.Atlas[o + 2] = ToByte(bl / wsum);
                }
                return sc;
            }, sc => { });

            result.TexturedTriangles = textured;
            foreach (var v in vs) v.Depth = null; // free memory
            return result;
        }

        private class Scratch
        {
            public int[] Best1 = new int[ViewsPerTriangle], Best2 = new int[ViewsPerTriangle];
            public float[] Score1 = new float[ViewsPerTriangle], Score2 = new float[ViewsPerTriangle];
        }

        // ---------- Triangle pairing ----------

        private static bool SharedEdge(int[] T, int t1, int t2, out int e0, out int e1)
        {
            e0 = e1 = -1;
            int found = 0;
            for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
            {
                if (T[3 * t1 + i] != T[3 * t2 + j]) continue;
                if (found == 0) e0 = T[3 * t1 + i]; else e1 = T[3 * t1 + i];
                found++;
            }
            return found == 2 && e0 != e1;
        }

        private static int Apex(int[] T, int t, int e0, int e1)
        {
            for (int i = 0; i < 3; i++) { int x = T[3 * t + i]; if (x != e0 && x != e1) return x; }
            return T[3 * t];
        }

        private static int[] CornersFor(int[] T, int t, (int vtx, int x, int y) p, (int vtx, int x, int y) q,
            (int vtx, int x, int y) r, int x0, int y0)
        {
            var c = new int[6];
            for (int i = 0; i < 3; i++)
            {
                int vtx = T[3 * t + i];
                var s = vtx == p.vtx ? p : vtx == q.vtx ? q : r;
                c[2 * i] = x0 + s.x; c[2 * i + 1] = y0 + s.y;
            }
            return c;
        }

        /// <summary>Barycentric weights of (px, py) in the atlas triangle, clamped onto the triangle.</summary>
        private static void Bary(int[] c, float px, float py, out float w0, out float w1, out float w2)
        {
            float x0 = c[0], y0 = c[1], x1 = c[2], y1 = c[3], x2 = c[4], y2 = c[5];
            float det = (y1 - y2) * (x0 - x2) + (x2 - x1) * (y0 - y2);
            if (MathF.Abs(det) < 1e-9f) { w0 = 1; w1 = w2 = 0; return; }
            w0 = ((y1 - y2) * (px - x2) + (x2 - x1) * (py - y2)) / det;
            w1 = ((y2 - y0) * (px - x2) + (x0 - x2) * (py - y2)) / det;
            w2 = 1 - w0 - w1;
            if (w0 < 0) w0 = 0; if (w1 < 0) w1 = 0; if (w2 < 0) w2 = 0;
            float s = w0 + w1 + w2;
            w0 /= s; w1 /= s; w2 /= s;
        }

        // ---------- Choosing photos ----------

        private static int PickViews(List<TexView> vs, float[] V, int[] T, int t, int[] best, float[] score)
        {
            int a = T[3 * t], b = T[3 * t + 1], c = T[3 * t + 2];
            float ax = V[3 * a], ay = V[3 * a + 1], az = V[3 * a + 2];
            float bx = V[3 * b], by = V[3 * b + 1], bz = V[3 * b + 2];
            float cx = V[3 * c], cy = V[3 * c + 1], cz = V[3 * c + 2];
            float ux = bx - ax, uy = by - ay, uz = bz - az, wx = cx - ax, wy = cy - ay, wz = cz - az;
            float nx = uy * wz - uz * wy, ny = uz * wx - ux * wz, nz = ux * wy - uy * wx;
            float nl = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
            if (nl < 1e-12f) return 0;
            nx /= nl; ny /= nl; nz /= nl;
            float mx = (ax + bx + cx) / 3, my = (ay + by + cy) / 3, mz = (az + bz + cz) / 3;

            int n = 0;
            for (int vi = 0; vi < vs.Count; vi++)
            {
                var v = vs[vi];
                float dx = v.O[0] - mx, dy = v.O[1] - my, dz = v.O[2] - mz;
                float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                if (dist < 1e-3f) continue;
                float cos = (dx * nx + dy * ny + dz * nz) / dist;
                if (cos < 0.2f) continue; // seen from behind or at a grazing angle

                if (!v.Project(mx, my, mz, out float u, out float vv, out float depth)) continue;
                if (u < 0.02f || u > 0.98f || vv < 0.02f || vv > 0.98f) continue;
                if (!Visible(v, u, vv, depth)) continue;
                int seen = 0;
                if (v.Project(ax, ay, az, out float u1, out float v1, out float d1) && In(u1, v1) && Visible(v, u1, v1, d1)) seen++;
                if (v.Project(bx, by, bz, out float u2, out float v2, out float d2) && In(u2, v2) && Visible(v, u2, v2, d2)) seen++;
                if (v.Project(cx, cy, cz, out float u3, out float v3, out float d3) && In(u3, v3) && Visible(v, u3, v3, d3)) seen++;
                if (seen < 2) continue;

                // Prefer facing, close, and near the middle of the photo (sharpest, least distorted).
                float ru = u - 0.5f, rv = vv - 0.5f;
                float centre = 1f - 1.2f * (ru * ru + rv * rv);
                float s = cos * cos * centre / (depth * depth);
                s *= s; // let the best photo dominate the blend

                // Keep the top few, sorted.
                int pos = n < best.Length ? n : best.Length;
                while (pos > 0 && score[pos - 1] < s) pos--;
                if (pos >= best.Length) continue;
                int last = Math.Min(n, best.Length - 1);
                for (int k = last; k > pos; k--) { best[k] = best[k - 1]; score[k] = score[k - 1]; }
                best[pos] = vi; score[pos] = s;
                if (n < best.Length) n++;
            }
            // Drop photos that are much worse than the best one; they only blur.
            int keep = n;
            for (int k = 1; k < n; k++) if (score[k] < score[0] * 0.15f) { keep = k; break; }
            return keep;
        }

        private static bool In(float u, float v) => u >= 0 && u <= 1 && v >= 0 && v <= 1;

        private static bool Visible(TexView v, float u, float vv, float depth)
        {
            int x = Math.Clamp((int)(u * v.DW), 0, v.DW - 1), y = Math.Clamp((int)(vv * v.DH), 0, v.DH - 1);
            float d = v.Depth[y * v.DW + x];
            return depth <= d + 0.05f + 0.03f * depth;
        }

        // ---------- Depth images ----------

        internal static void RenderDepthFor(TexView v, float[] V, int[] T) => RenderDepth(v, V, T);
        internal static void SampleFor(TexView v, float u, float vv, out float r, out float g, out float b) => Sample(v, u, vv, out r, out g, out b);

        private static void RenderDepth(TexView v, float[] V, int[] T)
        {
            int W = DepthW, H = DepthH;
            var z = new float[W * H];
            for (int i = 0; i < z.Length; i++) z[i] = float.MaxValue;
            int nv = V.Length / 3;
            var sx = new float[nv]; var sy = new float[nv]; var sd = new float[nv];
            for (int i = 0; i < nv; i++)
            {
                if (v.Project(V[3 * i], V[3 * i + 1], V[3 * i + 2], out float u, out float vv, out float d))
                { sx[i] = u * W; sy[i] = vv * H; sd[i] = d; }
                else sd[i] = -1;
            }
            for (int t = 0; t < T.Length; t += 3)
            {
                int a = T[t], b = T[t + 1], c = T[t + 2];
                if (sd[a] < 0 || sd[b] < 0 || sd[c] < 0) continue;
                float minX = MathF.Min(sx[a], MathF.Min(sx[b], sx[c])), maxX = MathF.Max(sx[a], MathF.Max(sx[b], sx[c]));
                float minY = MathF.Min(sy[a], MathF.Min(sy[b], sy[c])), maxY = MathF.Max(sy[a], MathF.Max(sy[b], sy[c]));
                if (maxX < 0 || maxY < 0 || minX >= W || minY >= H) continue;
                int x0 = Math.Max(0, (int)MathF.Floor(minX)), x1 = Math.Min(W - 1, (int)MathF.Floor(maxX));
                int y0 = Math.Max(0, (int)MathF.Floor(minY)), y1 = Math.Min(H - 1, (int)MathF.Floor(maxY));
                float det = (sy[b] - sy[c]) * (sx[a] - sx[c]) + (sx[c] - sx[b]) * (sy[a] - sy[c]);
                float zmin = MathF.Min(sd[a], MathF.Min(sd[b], sd[c]));
                if (MathF.Abs(det) < 1e-6f)
                {
                    // Tiny or edge-on: mark the pixels it touches.
                    for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                        if (zmin < z[y * W + x]) z[y * W + x] = zmin;
                    continue;
                }
                for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float w0 = ((sy[b] - sy[c]) * (px - sx[c]) + (sx[c] - sx[b]) * (py - sy[c])) / det;
                    float w1 = ((sy[c] - sy[a]) * (px - sx[c]) + (sx[a] - sx[c]) * (py - sy[c])) / det;
                    float w2 = 1 - w0 - w1;
                    // A little slack so small triangles still cover the pixel they sit in.
                    if (w0 < -0.02f || w1 < -0.02f || w2 < -0.02f)
                    {
                        if (x1 - x0 > 0 || y1 - y0 > 0) continue;
                    }
                    float d = w0 * sd[a] + w1 * sd[b] + w2 * sd[c];
                    if (d < zmin) d = zmin;
                    if (d < z[y * W + x]) z[y * W + x] = d;
                }
            }
            v.Depth = z; v.DW = W; v.DH = H;
        }

        // ---------- Pixels ----------

        private static void Sample(TexView v, float u, float vv, out float r, out float g, out float b)
        {
            float fx = u * v.W - 0.5f, fy = vv * v.H - 0.5f;
            int x0 = (int)MathF.Floor(fx), y0 = (int)MathF.Floor(fy);
            float ax = fx - x0, ay = fy - y0;
            int x1 = Math.Min(x0 + 1, v.W - 1), y1 = Math.Min(y0 + 1, v.H - 1);
            x0 = Math.Max(x0, 0); y0 = Math.Max(y0, 0);
            var p = v.Rgb;
            int i00 = (y0 * v.W + x0) * 3, i10 = (y0 * v.W + x1) * 3, i01 = (y1 * v.W + x0) * 3, i11 = (y1 * v.W + x1) * 3;
            float w00 = (1 - ax) * (1 - ay), w10 = ax * (1 - ay), w01 = (1 - ax) * ay, w11 = ax * ay;
            r = w00 * p[i00] + w10 * p[i10] + w01 * p[i01] + w11 * p[i11];
            g = w00 * p[i00 + 1] + w10 * p[i10 + 1] + w01 * p[i01 + 1] + w11 * p[i11 + 1];
            b = w00 * p[i00 + 2] + w10 * p[i10 + 2] + w01 * p[i01 + 2] + w11 * p[i11 + 2];
        }

        private static byte ToByte(float f) => (byte)Math.Clamp((int)MathF.Round(f), 0, 255);
    }
}
