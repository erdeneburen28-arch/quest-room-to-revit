// Builds the room (floor, ceiling, walls, doors, windows) from the point cloud you scanned,
// instead of Meta's room setup. Plain C# with no Unity types, so it can run in the background
// and be tested on a PC.
//
// Coordinates are Unity's: x and z horizontal, y up, metres.
//
//   1. Floor and ceiling: the most common height of upward / downward facing dots.
//   2. Walls: dots that face sideways are grouped into straight lines (RANSAC), snapped to the
//      room's main directions, and kept if they reach most of the way up (so furniture sides are
//      not taken for walls).
//   3. The lines are joined into a closed outline: neighbouring walls meet at their corner; two
//      parallel walls in a row get a short connecting wall (a step in the wall).
//   4. Doors and windows: gaps in the dots on each wall, with wall above a door, and wall above
//      and below a window.
using System;
using System.Collections.Generic;
using System.Linq;

namespace RoomToRevit
{
    /// <summary>One wall: its interior face from S to E (Meta's order), normal pointing into the room.</summary>
    public sealed class AutoWall
    {
        public double Sx, Sz, Ex, Ez, Nx, Nz;
        public double Length => Math.Sqrt((Ex - Sx) * (Ex - Sx) + (Ez - Sz) * (Ez - Sz));
    }

    /// <summary>A door or window on wall Wall, from U0 to U1 metres along it (from S), Z0 to Z1 above the floor.</summary>
    public sealed class AutoOpening
    {
        public int Wall;
        public string Kind;
        public double U0, U1, Z0, Z1;
    }

    public sealed class AutoRoom
    {
        public double FloorY, CeilY;
        public bool FoundCeiling;
        public List<AutoWall> Walls = new List<AutoWall>();
        public List<AutoOpening> Openings = new List<AutoOpening>();
        public string Note = "";
    }

    /// <summary>A straight wall line n·p = D (n horizontal, unit) with where the wall starts and ends on it.</summary>
    public sealed class WallLine
    {
        public double Nx, Nz, D;
        public double Sx, Sz, Ex, Ez; // start and end hints along the line (for taps: both the tap point)

        public static WallLine Through(double px, double pz, double nx, double nz)
        {
            double l = Math.Sqrt(nx * nx + nz * nz);
            nx /= l; nz /= l;
            return new WallLine { Nx = nx, Nz = nz, D = nx * px + nz * pz, Sx = px, Sz = pz, Ex = px, Ez = pz };
        }

        public void Project(double px, double pz, out double qx, out double qz)
        {
            double e = Nx * px + Nz * pz - D;
            qx = px - Nx * e; qz = pz - Nz * e;
        }
    }

    public static class RoomFromScan
    {
        const double WallTol = 0.035;   // dots within 3.5 cm of a wall line belong to it
        const double MinWall = 0.45;    // shorter pieces are ignored
        const double SnapDeg = 8;       // lines this close to the room's main directions are squared up

        // ---------- Whole room ----------

        public static AutoRoom Build(MeshInput m, int seed = 1)
        {
            var room = new AutoRoom();
            int n = m.Count;
            if (n < 2000) { room.Note = "Not enough dots. Scan the room in Point cloud mode first."; return room; }

            // 1. Floor and ceiling
            var up = new List<double>(); var down = new List<double>(); var all = new double[n];
            for (int i = 0; i < n; i++)
            {
                all[i] = m.Y[i];
                if (m.NY[i] > 0.85f) up.Add(m.Y[i]);
                else if (m.NY[i] < -0.85f) down.Add(m.Y[i]);
            }
            Array.Sort(all);
            room.FloorY = up.Count > 200 ? Level(up, lowest: true) : all[(int)(n * 0.01)];
            room.FoundCeiling = down.Count > 200;
            room.CeilY = room.FoundCeiling ? Level(down, lowest: false) : all[(int)(n * 0.99)];
            double h = room.CeilY - room.FloorY;
            if (h < 1.8 || h > 6) { room.CeilY = room.FloorY + 2.7; room.FoundCeiling = false; h = 2.7; }

            // 2. Sideways-facing dots between floor and ceiling
            var idx = new List<int>();
            for (int i = 0; i < n; i++)
                if (Math.Abs(m.NY[i]) < 0.35f && m.Y[i] > room.FloorY + 0.15 && m.Y[i] < room.CeilY - 0.15) idx.Add(i);
            if (idx.Count < 500) { room.Note = "Not enough wall dots. Scan the walls from floor to ceiling."; return room; }

            double main = MainDirection(m, idx);
            var segs = FindWalls(m, idx, room.FloorY, h, main, seed);
            if (segs.Count < 3) { room.Note = $"Found only {segs.Count} wall(s). Scan all walls, from floor to ceiling."; return room; }

            // 3. Join into an outline, going round the room's centre.
            double cx = 0, cz = 0, wsum = 0;
            foreach (var s in segs)
            {
                double len = Dist(s.Sx, s.Sz, s.Ex, s.Ez);
                cx += (s.Sx + s.Ex) / 2 * len; cz += (s.Sz + s.Ez) / 2 * len; wsum += len;
            }
            cx /= wsum; cz /= wsum;
            foreach (var s in segs)
            {
                // Start/end hints in anticlockwise order around the centre.
                double cr = (s.Sx - cx) * (s.Ez - cz) - (s.Sz - cz) * (s.Ex - cx);
                if (cr < 0) { (s.Sx, s.Ex) = (s.Ex, s.Sx); (s.Sz, s.Ez) = (s.Ez, s.Sz); }
            }
            segs.Sort((a, b) => Math.Atan2((a.Sz + a.Ez) / 2 - cz, (a.Sx + a.Ex) / 2 - cx)
                .CompareTo(Math.Atan2((b.Sz + b.Ez) / 2 - cz, (b.Sx + b.Ex) / 2 - cx)));
            room.Walls = Close(segs, cx, cz);

            // 4. Doors and windows
            for (int w = 0; w < room.Walls.Count; w++)
                FindOpenings(m, idx, room, w);

            room.Note = $"Found {room.Walls.Count} walls, {room.Openings.Count(o => o.Kind == "door")} doors, " +
                        $"{room.Openings.Count(o => o.Kind == "window")} windows" + (room.FoundCeiling ? "." : " (ceiling not scanned: 2.7 m used).");
            return room;
        }

        /// <summary>Most common height (2 cm steps): the lowest busy level for floors, the highest for ceilings.</summary>
        private static double Level(List<double> ys, bool lowest)
        {
            double min = ys.Min();
            var bins = new Dictionary<int, int>();
            foreach (var y in ys) { int b = (int)((y - min) / 0.02); bins[b] = bins.TryGetValue(b, out var c) ? c + 1 : 1; }
            int max = bins.Values.Max();
            var busy = bins.Where(kv => kv.Value >= max * 0.25).Select(kv => kv.Key);
            int pick = lowest ? busy.Min() : busy.Max();
            double centre = min + (pick + 0.5) * 0.02;
            var near = ys.Where(y => Math.Abs(y - centre) < 0.03).ToList();
            return near.Count > 0 ? near.Average() : centre;
        }

        /// <summary>The room's main wall direction (0..90 degrees), from the dots' normals.</summary>
        private static double MainDirection(MeshInput m, List<int> idx)
        {
            var hist = new double[90];
            foreach (int i in idx)
            {
                double a = Math.Atan2(m.NZ[i], m.NX[i]) * 180 / Math.PI;
                a = ((a % 90) + 90) % 90;
                hist[(int)a % 90] += 1;
            }
            int best = 0; double bestV = -1;
            for (int b = 0; b < 90; b++)
            {
                double v = 0;
                for (int k = -2; k <= 2; k++) v += hist[(b + k + 90) % 90];
                if (v > bestV) { bestV = v; best = b; }
            }
            // Refine: average of the normals within 3 degrees of the peak.
            double peak = best + 0.5, sum = 0; int n = 0;
            foreach (int i in idx)
            {
                double a = Math.Atan2(m.NZ[i], m.NX[i]) * 180 / Math.PI;
                double rel = ((a - peak) % 90 + 135) % 90 - 45; // -45..45 from the peak
                if (Math.Abs(rel) <= 3) { sum += rel; n++; }
            }
            return n > 0 ? peak + sum / n : peak;
        }

        private static List<WallLine> FindWalls(MeshInput m, List<int> idx, double floorY, double h, double main, int seed)
        {
            var rnd = new Random(seed);
            // Work on at most 30 000 dots: plenty to find walls, quick on the headset.
            var sample = idx.Count <= 30000 ? new List<int>(idx) : idx.OrderBy(_ => rnd.Next()).Take(30000).ToList();
            var active = new List<int>(sample);
            var result = new List<WallLine>();
            int minCount = Math.Max(120, sample.Count / 150);

            for (int wall = 0; wall < 24 && active.Count > minCount; wall++)
            {
                int bestCount = 0; double bnx = 0, bnz = 0, bd = 0;
                for (int it = 0; it < 300; it++)
                {
                    int i = active[rnd.Next(active.Count)];
                    double nx = m.NX[i], nz = m.NZ[i], l = Math.Sqrt(nx * nx + nz * nz);
                    if (l < 0.5) continue;
                    nx /= l; nz /= l;
                    double d = nx * m.X[i] + nz * m.Z[i];
                    int c = 0;
                    foreach (int j in active)
                        if (Math.Abs(nx * m.X[j] + nz * m.Z[j] - d) < WallTol && nx * m.NX[j] + nz * m.NZ[j] > 0.75) c++;
                    if (c > bestCount) { bestCount = c; bnx = nx; bnz = nz; bd = d; }
                }
                if (bestCount < minCount) break;

                // Refine: average normal, square up to the main directions, median offset.
                var inl = active.Where(j => Math.Abs(bnx * m.X[j] + bnz * m.Z[j] - bd) < WallTol && bnx * m.NX[j] + bnz * m.NZ[j] > 0.75).ToList();
                double sx = 0, sz = 0;
                foreach (int j in inl) { sx += m.NX[j]; sz += m.NZ[j]; }
                double ang = Math.Atan2(sz, sx) * 180 / Math.PI;
                double rel = ((ang - main) % 90 + 90) % 90;
                if (rel < SnapDeg) ang -= rel; else if (rel > 90 - SnapDeg) ang += 90 - rel;
                double nxF = Math.Cos(ang * Math.PI / 180), nzF = Math.Sin(ang * Math.PI / 180);
                var offs = inl.Select(j => nxF * m.X[j] + nzF * m.Z[j]).OrderBy(v => v).ToList();
                double dF = offs[offs.Count / 2];

                var final = active.Where(j => Math.Abs(nxF * m.X[j] + nzF * m.Z[j] - dF) < WallTol + 0.01 && nxF * m.NX[j] + nzF * m.NZ[j] > 0.6).ToList();
                var gone = new HashSet<int>(final);
                active.RemoveAll(gone.Contains);

                // Pieces along the line: gaps up to 1.6 m are kept inside one wall (doors, unscanned bits).
                double tx = -nzF, tz = nxF;
                var along = final.Select(j => (s: tx * m.X[j] + tz * m.Z[j], y: (double)m.Y[j])).OrderBy(p => p.s).ToList();
                int start = 0;
                for (int k = 1; k <= along.Count; k++)
                {
                    if (k < along.Count && along[k].s - along[k - 1].s < 1.6) continue;
                    var run = along.GetRange(start, k - start);
                    start = k;
                    if (run.Count < minCount / 2) continue;
                    double s0 = run[(int)(run.Count * 0.005)].s, s1 = run[(int)(run.Count * 0.995)].s;
                    if (s1 - s0 < MinWall) continue;
                    // Must reach most of the way up: furniture sides don't.
                    var ys = run.Select(p => p.y).OrderBy(v => v).ToList();
                    double reach = ys[(int)(ys.Count * 0.98)] - ys[(int)(ys.Count * 0.02)];
                    if (reach < 0.5 * h && ys[(int)(ys.Count * 0.98)] < floorY + 0.75 * h) continue;
                    result.Add(new WallLine
                    {
                        Nx = nxF, Nz = nzF, D = dF,
                        Sx = nxF * dF + tx * s0, Sz = nzF * dF + tz * s0,
                        Ex = nxF * dF + tx * s1, Ez = nzF * dF + tz * s1,
                    });
                }
            }

            // Two pieces on (nearly) the same line: one wall.
            for (int a = 0; a < result.Count; a++)
                for (int b = result.Count - 1; b > a; b--)
                {
                    var p = result[a]; var q = result[b];
                    if (p.Nx * q.Nx + p.Nz * q.Nz < 0.99 || Math.Abs(p.D - (p.Nx * (q.Sx + q.Ex) / 2 + p.Nz * (q.Sz + q.Ez) / 2)) > 0.08) continue;
                    double tx = -p.Nz, tz = p.Nx;
                    var ss = new[] { tx * p.Sx + tz * p.Sz, tx * p.Ex + tz * p.Ez, tx * q.Sx + tz * q.Sz, tx * q.Ex + tz * q.Ez };
                    double s0 = ss.Min(), s1 = ss.Max();
                    p.Sx = p.Nx * p.D + tx * s0; p.Sz = p.Nz * p.D + tz * s0;
                    p.Ex = p.Nx * p.D + tx * s1; p.Ez = p.Nz * p.D + tz * s1;
                    result.RemoveAt(b);
                }
            return result;
        }

        // ---------- Joining wall lines into a closed outline ----------

        /// <summary>
        /// Walls in order around the room (each with start/end hints in walking order). Neighbours
        /// meet at their corner; parallel neighbours get a short connecting wall. Closed: the last
        /// wall meets the first.
        /// </summary>
        public static List<AutoWall> Close(List<WallLine> lines, double cx, double cz, bool closed = true)
        {
            int k = lines.Count;
            var junctions = new List<(double x, double z)>[k]; // junction i: between line i and line i+1
            for (int i = 0; i < k; i++)
            {
                if (!closed && i == k - 1) break;
                junctions[i] = Junction(lines[i], lines[(i + 1) % k]);
            }

            var walls = new List<AutoWall>();
            for (int i = 0; i < k; i++)
            {
                var L = lines[i];
                (double x, double z) a, b;
                if (closed || i > 0) { var j = junctions[(i - 1 + k) % k]; a = j[j.Count - 1]; }
                else { L.Project(L.Sx, L.Sz, out var ax, out var az); a = (ax, az); }
                if (closed || i < k - 1) b = junctions[i][0];
                else { L.Project(L.Ex, L.Ez, out var bx, out var bz); b = (bx, bz); }
                walls.Add(Make(a, b, L.Nx, L.Nz, cx, cz, towardsCentre: false)); // the line's own normal already faces into the room
                if ((closed || i < k - 1) && junctions[i].Count == 2)
                {
                    var c1 = junctions[i][0]; var c2 = junctions[i][1];
                    double dx = c2.x - c1.x, dz = c2.z - c1.z;
                    if (dx * dx + dz * dz > 0.03 * 0.03) walls.Add(Make(c1, c2, -dz, dx, cx, cz, towardsCentre: true));
                }
            }
            walls.RemoveAll(w => w.Length < 0.02);
            return walls;
        }

        private static List<(double x, double z)> Junction(WallLine p, WallLine q)
        {
            double det = p.Nx * q.Nz - p.Nz * q.Nx;
            if (Math.Abs(det) > Math.Sin(25 * Math.PI / 180))
            {
                double x = (p.D * q.Nz - q.D * p.Nz) / det, z = (p.Nx * q.D - q.Nx * p.D) / det;
                // A corner far from where both walls were seen is a wrong guess: use a connecting wall.
                if (Dist(x, z, p.Ex, p.Ez) < 3 || Dist(x, z, q.Sx, q.Sz) < 3)
                    return new List<(double, double)> { (x, z) };
            }
            double mx = (p.Ex + q.Sx) / 2, mz = (p.Ez + q.Sz) / 2;
            p.Project(mx, mz, out var ax, out var az);
            q.Project(mx, mz, out var bx, out var bz);
            return new List<(double, double)> { (ax, az), (bx, bz) };
        }

        private static AutoWall Make((double x, double z) a, (double x, double z) b, double nx, double nz, double cx, double cz, bool towardsCentre)
        {
            double l = Math.Sqrt(nx * nx + nz * nz);
            if (l < 1e-9) { nx = 1; nz = 0; l = 1; }
            nx /= l; nz /= l;
            // Normal into the room.
            if (towardsCentre && nx * (cx - (a.x + b.x) / 2) + nz * (cz - (a.z + b.z) / 2) < 0) { nx = -nx; nz = -nz; }
            // Meta's order: start has the smaller coordinate along the wall's local x = (nz, -nx).
            if (a.x * nz - a.z * nx > b.x * nz - b.z * nx) (a, b) = (b, a);
            return new AutoWall { Sx = a.x, Sz = a.z, Ex = b.x, Ez = b.z, Nx = nx, Nz = nz };
        }

        // ---------- Doors and windows ----------

        private static void FindOpenings(MeshInput m, List<int> idx, AutoRoom room, int wi)
        {
            var w = room.Walls[wi];
            double L = w.Length; if (L < 0.6) return;
            double H = room.CeilY - room.FloorY;
            double tx = (w.Ex - w.Sx) / L, tz = (w.Ez - w.Sz) / L;
            const double cell = 0.1;
            int cols = (int)Math.Ceiling(L / cell), rows = (int)Math.Ceiling(H / cell);
            var occ = new bool[cols, rows];
            double d = w.Nx * w.Sx + w.Nz * w.Sz;
            foreach (int i in idx)
            {
                if (Math.Abs(w.Nx * m.X[i] + w.Nz * m.Z[i] - d) > 0.06) continue;
                double u = (m.X[i] - w.Sx) * tx + (m.Z[i] - w.Sz) * tz;
                double z = m.Y[i] - room.FloorY;
                int c = (int)(u / cell), r = (int)(z / cell);
                if (c >= 0 && c < cols && r >= 0 && r < rows) occ[c, r] = true;
            }

            double Filled(int c, double z0, double z1)
            {
                int r0 = Math.Max(0, (int)(z0 / cell)), r1 = Math.Min(rows - 1, (int)(z1 / cell));
                if (r1 < r0) return 0;
                int f = 0;
                for (int r = r0; r <= r1; r++) if (occ[c, r]) f++;
                return f / (double)(r1 - r0 + 1);
            }
            bool SideWall(int c, double z0, double z1) => c >= 0 && c < cols && Filled(c, z0, z1) >= 0.5;

            // Doors: open from the floor to ~1.9 m, wall above (if the room is tall enough), wall either side.
            var isDoor = new bool[cols];
            for (int c = 0; c < cols; c++)
                isDoor[c] = Filled(c, 0.2, 1.8) <= 0.15 && (H < 2.25 || Filled(c, 2.1, Math.Min(2.6, H - 0.05)) >= 0.5);
            var used = new bool[cols];
            for (int c = 0; c < cols; c++)
            {
                if (!isDoor[c]) continue;
                int e = c; while (e + 1 < cols && isDoor[e + 1]) e++;
                double width = (e - c + 1) * cell;
                if (width >= 0.6 && width <= 1.5 && SideWall(c - 1, 0.2, 1.8) && SideWall(e + 1, 0.2, 1.8))
                {
                    double top = 0; int n = 0;
                    for (int k = c; k <= e; k++)
                        for (int r = (int)(1.8 / cell); r < rows; r++) if (occ[k, r]) { top += r * cell; n++; break; }
                    double z1 = n > 0 ? top / n : Math.Min(2.1, H - 0.1);
                    room.Openings.Add(new AutoOpening { Wall = wi, Kind = "door", U0 = c * cell, U1 = (e + 1) * cell, Z0 = 0, Z1 = Math.Max(1.9, z1) });
                    for (int k = c; k <= e; k++) used[k] = true;
                }
                c = e;
            }

            // Windows: an empty band with wall below and above.
            var lo = new double[cols]; var hi = new double[cols]; var has = new bool[cols];
            for (int c = 0; c < cols; c++)
            {
                if (used[c]) continue;
                int r = (int)(0.3 / cell);
                while (r < rows && !occ[c, r]) r++;      // need wall below first (the sill)
                while (r < rows && occ[c, r]) r++;
                int r0 = r;
                while (r < rows && !occ[c, r]) r++;
                int r1 = r;
                if (r0 < rows && r1 < rows && (r1 - r0) * cell >= 0.35 && r0 * cell >= 0.3)
                { has[c] = true; lo[c] = r0 * cell; hi[c] = r1 * cell; }
            }
            for (int c = 0; c < cols; c++)
            {
                if (!has[c]) continue;
                int e = c;
                while (e + 1 < cols && has[e + 1] && Math.Abs(lo[e + 1] - lo[c]) <= 0.15 && Math.Abs(hi[e + 1] - hi[c]) <= 0.15) e++;
                double width = (e - c + 1) * cell;
                double z0 = 0, z1 = 0;
                for (int k = c; k <= e; k++) { z0 += lo[k]; z1 += hi[k]; }
                z0 /= e - c + 1; z1 /= e - c + 1;
                if (width >= 0.4 && width <= 3 && z1 - z0 >= 0.4 && SideWall(c - 1, z0, z1) && SideWall(e + 1, z0, z1))
                    room.Openings.Add(new AutoOpening { Wall = wi, Kind = "window", U0 = c * cell, U1 = (e + 1) * cell, Z0 = z0, Z1 = z1 });
                c = e;
            }
        }

        // ---------- Plane fit (for tapping walls, floor and ceiling) ----------

        /// <summary>
        /// Best-fit plane through points (least squares), ignoring outliers more than 3 cm away
        /// from a first fit. Returns false with too few points.
        /// </summary>
        public static bool FitPlane(IList<double[]> pts, out double[] centre, out double[] normal)
        {
            centre = null; normal = null;
            if (pts.Count < 3) return false;
            Fit(pts, out centre, out normal);
            var c0 = centre; var n0 = normal;
            var keep = pts.Where(p => Math.Abs((p[0] - c0[0]) * n0[0] + (p[1] - c0[1]) * n0[1] + (p[2] - c0[2]) * n0[2]) < 0.03).ToList();
            if (keep.Count >= 3) Fit(keep, out centre, out normal);
            return true;
        }

        private static void Fit(IList<double[]> pts, out double[] c, out double[] n)
        {
            c = new double[3];
            foreach (var p in pts) for (int i = 0; i < 3; i++) c[i] += p[i] / pts.Count;
            var C = new double[3, 3];
            foreach (var p in pts)
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++) C[i, j] += (p[i] - c[i]) * (p[j] - c[j]);
            n = SmallestEigenvector(C);
        }

        /// <summary>Eigenvector of the smallest eigenvalue of a symmetric 3x3 matrix (Jacobi rotations).</summary>
        private static double[] SmallestEigenvector(double[,] a)
        {
            var A = (double[,])a.Clone();
            var V = new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
            for (int sweep = 0; sweep < 50; sweep++)
            {
                double off = Math.Abs(A[0, 1]) + Math.Abs(A[0, 2]) + Math.Abs(A[1, 2]);
                if (off < 1e-15) break;
                for (int p = 0; p < 2; p++)
                    for (int q = p + 1; q < 3; q++)
                    {
                        if (Math.Abs(A[p, q]) < 1e-18) continue;
                        double theta = (A[q, q] - A[p, p]) / (2 * A[p, q]);
                        double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                        if (theta == 0) t = 1;
                        double cs = 1 / Math.Sqrt(t * t + 1), sn = t * cs;
                        for (int k = 0; k < 3; k++)
                        {
                            double akp = A[k, p], akq = A[k, q];
                            A[k, p] = cs * akp - sn * akq; A[k, q] = sn * akp + cs * akq;
                        }
                        for (int k = 0; k < 3; k++)
                        {
                            double apk = A[p, k], aqk = A[q, k];
                            A[p, k] = cs * apk - sn * aqk; A[q, k] = sn * apk + cs * aqk;
                        }
                        for (int k = 0; k < 3; k++)
                        {
                            double vkp = V[k, p], vkq = V[k, q];
                            V[k, p] = cs * vkp - sn * vkq; V[k, q] = sn * vkp + cs * vkq;
                        }
                    }
            }
            int m = 0;
            for (int i = 1; i < 3; i++) if (A[i, i] < A[m, m]) m = i;
            var v = new[] { V[0, m], V[1, m], V[2, m] };
            double l = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            return new[] { v[0] / l, v[1] / l, v[2] / l };
        }

        private static double Dist(double ax, double az, double bx, double bz) => Math.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));
    }
}
