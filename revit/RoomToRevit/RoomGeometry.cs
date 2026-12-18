// Pure geometry: turns the scanned room into clean wall lines, without touching Revit.
// Everything here is in METRES.
using System;
using System.Collections.Generic;
using System.Linq;

namespace RoomToRevit
{
    public struct V2
    {
        public double X, Y;
        public V2(double x, double y) { X = x; Y = y; }
        public static V2 operator +(V2 a, V2 b) => new V2(a.X + b.X, a.Y + b.Y);
        public static V2 operator -(V2 a, V2 b) => new V2(a.X - b.X, a.Y - b.Y);
        public static V2 operator *(V2 a, double s) => new V2(a.X * s, a.Y * s);
        public double Dot(V2 o) => X * o.X + Y * o.Y;
        public double Cross(V2 o) => X * o.Y - Y * o.X;
        public double Length => Math.Sqrt(X * X + Y * Y);
        public V2 Normalized() { double l = Length; return l < 1e-9 ? new V2(0, 0) : new V2(X / l, Y / l); }
        public double DistanceTo(V2 o) => (this - o).Length;
        public override string ToString() => $"({X:0.###}, {Y:0.###})";
    }

    /// <summary>Corrections typed in by the user after measuring with a tape.</summary>
    public class Calibration
    {
        public double ScaleXY = 1.0;
        public double ScaleZ = 1.0;
        public bool IsIdentity => Math.Abs(ScaleXY - 1) < 1e-9 && Math.Abs(ScaleZ - 1) < 1e-9;
    }

    public class PlannedWall
    {
        public string Id;
        public V2 Start;      // interior face
        public V2 End;
        public V2 Inward;     // unit vector into the room
        public double BaseZ;
        public double Height;
        public double Thickness;  // metres; 0 = default wall type
        public double Length => Start.DistanceTo(End);
        public V2 Dir => (End - Start).Normalized();
    }

    public class PlannedOpening
    {
        public string Id;
        public bool IsDoor;
        public string WallId;
        public V2 Center;
        public double CenterZ;
        public double Width;
        public double Height;
        public double SillZ => Math.Max(0, CenterZ - Height / 2);
    }

    public class RoomPlan
    {
        public List<PlannedWall> Walls = new List<PlannedWall>();
        public List<PlannedOpening> Openings = new List<PlannedOpening>();
        public List<V2> FloorOutline = new List<V2>();
        public double CeilingHeight;
        public List<PlannedLevel> Levels = new List<PlannedLevel>();
    }

    /// <summary>A raised / lowered floor part or a dropped / raised ceiling part.</summary>
    public class PlannedLevel
    {
        public bool IsCeiling;
        public List<V2> Outline = new List<V2>();
        public double Z;
    }

    public static class RoomGeometry
    {
        /// <summary>Max gap (m) between two wall ends that are treated as the same corner.</summary>
        public const double CornerSearch = 0.6;

        public static RoomPlan Plan(RoomData room, Calibration cal)
        {
            cal ??= new Calibration();
            var plan = new RoomPlan();

            // Scale around the room's centre so calibration does not move the room.
            V2 c = Centroid(room);
            V2 S(V2 p) => c + (p - c) * cal.ScaleXY;

            foreach (var w in room.walls)
            {
                if (w.start == null || w.end == null) continue;
                var pw = new PlannedWall
                {
                    Id = w.id,
                    Start = S(P(w.start)),
                    End = S(P(w.end)),
                    BaseZ = w.baseZ * cal.ScaleZ,
                    Height = w.height * cal.ScaleZ,
                    Thickness = w.thickness > 0.01 ? w.thickness : 0,
                };
                if (pw.Length < 0.05) continue;
                plan.Walls.Add(pw);
            }

            // Inward direction: trust the headset, but make sure it points at the room centre.
            V2 centre = S(c);
            foreach (var w in plan.Walls)
            {
                var dir = w.Dir;
                var perp = new V2(-dir.Y, dir.X);
                var mid = (w.Start + w.End) * 0.5;
                var toCentre = centre - mid;
                var given = room.walls.First(x => x.id == w.Id).normal;
                V2 n = given != null ? P(given).Normalized() : perp;
                if (n.Length < 0.5) n = perp;
                // snap to exact perpendicular, pick the side facing the centre
                n = perp.Dot(n) >= 0 ? perp : perp * -1;
                if (plan.Walls.Count >= 3 && n.Dot(toCentre) < 0) n = n * -1;
                w.Inward = n;
            }

            CleanCorners(plan.Walls);

            foreach (var p in room.floorOutline) plan.FloorOutline.Add(S(P(p)));
            plan.FloorOutline = Simplify(plan.FloorOutline, 0.01);
            if (plan.FloorOutline.Count < 3 && plan.Walls.Count >= 3)
            {
                // Walls were edited on the headset: outline the floor from the wall corners instead.
                var corners = new List<V2>();
                foreach (var w in plan.Walls)
                    foreach (var p in new[] { w.Start, w.End })
                        if (!corners.Any(q => q.DistanceTo(p) < 0.05)) corners.Add(p);
                plan.FloorOutline = corners.OrderBy(p => Math.Atan2(p.Y - centre.Y, p.X - centre.X)).ToList();
            }
            plan.CeilingHeight = room.ceilingHeight * cal.ScaleZ;
            foreach (var a in room.levelAreas ?? new LevelAreaData[0])
            {
                if (a?.points == null || a.points.Length < 3) continue;
                var lv = new PlannedLevel { IsCeiling = a.kind == "ceiling", Z = a.z * cal.ScaleZ };
                foreach (var p in a.points) if (p != null) lv.Outline.Add(S(P(p)));
                if (lv.Outline.Count >= 3) plan.Levels.Add(lv);
            }

            foreach (var o in room.openings)
            {
                if (o.center == null) continue;
                plan.Openings.Add(new PlannedOpening
                {
                    Id = o.id,
                    IsDoor = string.Equals(o.kind, "door", StringComparison.OrdinalIgnoreCase),
                    WallId = o.wallId,
                    Center = S(new V2(o.center.x, o.center.y)),
                    CenterZ = o.center.z * cal.ScaleZ,
                    Width = o.width * cal.ScaleXY,
                    Height = o.height * cal.ScaleZ,
                });
            }
            return plan;
        }

        /// <summary>Centre of the scanned walls and floor; calibration scales around this point.</summary>
        public static V2 Centroid(RoomData room)
        {
            var pts = room.walls.Where(w => w.start != null && w.end != null)
                .SelectMany(w => new[] { P(w.start), P(w.end) }).ToList();
            pts.AddRange(room.floorOutline.Where(p => p != null).Select(P));
            return pts.Count > 0 ? new V2(pts.Average(p => p.X), pts.Average(p => p.Y)) : new V2(0, 0);
        }

        /// <summary>
        /// Extends or trims wall ends so neighbouring walls meet exactly at their intersection.
        /// Works on a copy of the original lines so the result does not depend on wall order.
        /// </summary>
        public static void CleanCorners(List<PlannedWall> walls, double search = CornerSearch)
        {
            var orig = walls.Select(w => (s: w.Start, e: w.End)).ToList();
            for (int i = 0; i < walls.Count; i++)
            {
                for (int end = 0; end < 2; end++)
                {
                    V2 p = end == 0 ? orig[i].s : orig[i].e;
                    int best = -1; double bestD = search;
                    for (int j = 0; j < walls.Count; j++)
                    {
                        if (j == i) continue;
                        double d = Math.Min(p.DistanceTo(orig[j].s), p.DistanceTo(orig[j].e));
                        if (d < bestD) { bestD = d; best = j; }
                    }
                    if (best < 0) continue;
                    if (!Intersect(orig[i].s, orig[i].e, orig[best].s, orig[best].e, out V2 x)) continue;
                    if (x.DistanceTo(p) > search * 1.5) continue;
                    if (end == 0) walls[i].Start = x; else walls[i].End = x;
                }
            }
        }

        /// <summary>Intersection of two infinite lines. False if nearly parallel (under ~10 degrees).</summary>
        public static bool Intersect(V2 a1, V2 a2, V2 b1, V2 b2, out V2 x)
        {
            x = default;
            V2 r = a2 - a1, s = b2 - b1;
            double denom = r.Cross(s);
            if (Math.Abs(denom) < 0.17 * r.Length * s.Length) return false;
            double t = (b1 - a1).Cross(s) / denom;
            x = a1 + r * t;
            return true;
        }

        public static List<V2> Simplify(List<V2> pts, double minGap)
        {
            var result = new List<V2>();
            foreach (var p in pts)
                if (result.Count == 0 || result[result.Count - 1].DistanceTo(p) >= minGap) result.Add(p);
            while (result.Count > 1 && result[0].DistanceTo(result[result.Count - 1]) < minGap) result.RemoveAt(result.Count - 1);
            return result;
        }

        public static V2 ClosestPointOnSegment(V2 p, V2 a, V2 b, out double t)
        {
            V2 ab = b - a;
            double len2 = ab.Dot(ab);
            t = len2 < 1e-12 ? 0 : Math.Clamp((p - a).Dot(ab) / len2, 0, 1);
            return a + ab * t;
        }

        private static V2 P(Pt2 p) => new V2(p.x, p.y);
    }
}
