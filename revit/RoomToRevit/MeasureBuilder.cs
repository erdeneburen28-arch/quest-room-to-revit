// Measurements from the headset's Measure mode, drawn in Revit like they look in the headset:
//   - Length: a 3D model line (line style "Room2Revit measure")
//   - Area:   its outline as model lines + a thin see-through face, yellowish with a diagonal hatch
//   - Volume: a see-through solid (base pushed up by the height), bluish with a diagonal hatch,
//             plus its base outline as model lines
// Each shape is a Generic Model named with its value ("Area 4.52 m²"); the value is also in Comments.
// Sending again replaces the measurements from the last time.
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RoomToRevit
{
    public static class MeasureBuilder
    {
        public const string ShapeId = "Room2Revit measure";
        public const string LineStyle = "Room2Revit measure";
        private const double FeetPerMetre = 1.0 / 0.3048;

        private static readonly Color AreaColor = new Color(255, 217, 51);   // headset area fill (1, 0.85, 0.2)
        private static readonly Color VolumeColor = new Color(64, 140, 255); // headset volume fill (0.25, 0.55, 1)
        private static readonly Color LineColor = new Color(0, 200, 255);

        public static void Build(Document doc, RoomData room, Calibration cal, BuildReport report)
        {
            var all = room.measurements ?? new MeasureData[0];
            cal ??= new Calibration();
            V2 c = RoomGeometry.Centroid(room);
            XYZ P(Pt3 p, double z0) => new XYZ(
                (c.X + (p.x - c.X) * cal.ScaleXY) * FeetPerMetre,
                (c.Y + (p.y - c.Y) * cal.ScaleXY) * FeetPerMetre,
                p.z * cal.ScaleZ * FeetPerMetre + z0);

            using var tx = new Transaction(doc, "Room to Revit: measurements");
            tx.Start();
            RemovePrevious(doc);
            if (all.Length == 0) { tx.Commit(); return; }

            double z0 = RoomBuilder.PickLevel(doc).Elevation;
            var style = MeasureLineStyle(doc);
            ElementId areaMat = null, volMat = null;
            int lengths = 0, areas = 0, volumes = 0;
            foreach (var m in all)
            {
                try
                {
                    if (m?.points == null || m.points.Length < 2) continue;
                    var pts = m.points.Select(p => P(p, z0)).ToList();
                    if (m.kind == "length")
                    {
                        Line3D(doc, pts[0], pts[1], style);
                        lengths++;
                        continue;
                    }
                    if (pts.Count < 3) continue;
                    // Tapped corners are never perfectly flat: lay them on their best-fit plane.
                    XYZ n = Newell(pts);
                    XYZ mid = pts.Aggregate(XYZ.Zero, (a, b) => a + b) / pts.Count;
                    pts = pts.Select(p => p - n * (p - mid).DotProduct(n)).ToList();
                    for (int i = 0; i < pts.Count; i++) Line3D(doc, pts[i], pts[(i + 1) % pts.Count], style);

                    if (m.kind == "volume" && Math.Abs(m.height) > 0.005)
                    {
                        volMat ??= HatchMaterial(doc, "Room2Revit measure volume", VolumeColor);
                        XYZ up = m.up != null ? new XYZ(m.up.x, m.up.y, m.up.z) : XYZ.BasisZ;
                        if (up.GetLength() < 1e-6) up = XYZ.BasisZ;
                        up = up.Normalize();
                        double h = m.height * cal.ScaleZ * FeetPerMetre;
                        if (h < 0) { up = -up; h = -h; }
                        var loop = new CurveLoop();
                        for (int i = 0; i < pts.Count; i++) loop.Append(Line.CreateBound(pts[i], pts[(i + 1) % pts.Count]));
                        var solid = GeometryCreationUtilities.CreateExtrusionGeometry(new[] { loop }, up, h,
                            new SolidOptions(volMat, ElementId.InvalidElementId));
                        Shape(doc, new GeometryObject[] { solid }, "Volume " + m.label);
                        volumes++;
                    }
                    else
                    {
                        areaMat ??= HatchMaterial(doc, "Room2Revit measure area", AreaColor);
                        var b = new TessellatedShapeBuilder { Target = TessellatedShapeBuilderTarget.AnyGeometry, Fallback = TessellatedShapeBuilderFallback.Mesh };
                        b.OpenConnectedFaceSet(false);
                        foreach (var tri in Triangulate(pts, n)) b.AddFace(new TessellatedFace(tri, areaMat));
                        b.CloseConnectedFaceSet();
                        b.Build();
                        Shape(doc, b.GetBuildResult().GetGeometricalObjects(), "Area " + m.label);
                        areas++;
                    }
                }
                catch (Exception e) { report.Notes.Add($"Measurement skipped ({m?.kind} {m?.label}): {e.Message}"); }
            }
            tx.Commit();
            report.Notes.Add($"Measurements: {lengths} lengths, {areas} areas, {volumes} volumes (Generic Models named with their values).");
        }

        // ---------- Pieces ----------

        private static void Line3D(Document doc, XYZ a, XYZ b, GraphicsStyle style)
        {
            if (a.DistanceTo(b) < doc.Application.ShortCurveTolerance) return;
            XYZ d = (b - a).Normalize();
            XYZ helper = Math.Abs(d.Z) < 0.9 ? XYZ.BasisZ : XYZ.BasisX;
            XYZ n = d.CrossProduct(helper).Normalize();
            var sp = SketchPlane.Create(doc, Plane.CreateByNormalAndOrigin(n, a));
            var mc = doc.Create.NewModelCurve(Line.CreateBound(a, b), sp);
            if (style != null) mc.LineStyle = style;
        }

        private static void Shape(Document doc, IList<GeometryObject> geo, string name)
        {
            var ds = DirectShape.CreateElement(doc, new ElementId(BuiltInCategory.OST_GenericModel));
            ds.ApplicationId = "Room2Revit";
            ds.ApplicationDataId = ShapeId;
            ds.SetShape(geo);
            ds.SetName(name);
            ds.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(name);
        }

        private static XYZ Newell(List<XYZ> p)
        {
            double x = 0, y = 0, z = 0;
            for (int i = 0; i < p.Count; i++)
            {
                XYZ a = p[i], b = p[(i + 1) % p.Count];
                x += (a.Y - b.Y) * (a.Z + b.Z); y += (a.Z - b.Z) * (a.X + b.X); z += (a.X - b.X) * (a.Y + b.Y);
            }
            var n = new XYZ(x, y, z);
            return n.GetLength() < 1e-9 ? XYZ.BasisZ : n.Normalize();
        }

        /// <summary>Ear clipping on the polygon's own plane (works for L-shapes and other non-convex outlines).</summary>
        private static IEnumerable<List<XYZ>> Triangulate(List<XYZ> pts, XYZ n)
        {
            XYZ u = (Math.Abs(n.Z) < 0.9 ? XYZ.BasisZ : XYZ.BasisX).CrossProduct(n).Normalize();
            XYZ v = n.CrossProduct(u);
            var idx = Enumerable.Range(0, pts.Count).ToList();
            (double, double) F(int i) => (pts[i].DotProduct(u), pts[i].DotProduct(v));
            double Cross((double, double) a, (double, double) b, (double, double) c) =>
                (b.Item1 - a.Item1) * (c.Item2 - a.Item2) - (b.Item2 - a.Item2) * (c.Item1 - a.Item1);
            int guard = 0;
            while (idx.Count > 3 && guard++ < 1000)
            {
                bool cut = false;
                for (int k = 0; k < idx.Count; k++)
                {
                    int ia = idx[(k + idx.Count - 1) % idx.Count], ib = idx[k], ic = idx[(k + 1) % idx.Count];
                    var a = F(ia); var b = F(ib); var c = F(ic);
                    if (Cross(a, b, c) <= 1e-9) continue; // reflex corner
                    bool inside = false;
                    foreach (int j in idx)
                    {
                        if (j == ia || j == ib || j == ic) continue;
                        var p = F(j);
                        if (Cross(a, b, p) >= 0 && Cross(b, c, p) >= 0 && Cross(c, a, p) >= 0) { inside = true; break; }
                    }
                    if (inside) continue;
                    yield return new List<XYZ> { pts[ia], pts[ib], pts[ic] };
                    idx.RemoveAt(k);
                    cut = true;
                    break;
                }
                if (!cut) break;
            }
            if (idx.Count >= 3)
                for (int k = 1; k + 1 < idx.Count; k++) yield return new List<XYZ> { pts[idx[0]], pts[idx[k]], pts[idx[k + 1]] };
        }

        // ---------- Styles ----------

        private static GraphicsStyle MeasureLineStyle(Document doc)
        {
            try
            {
                var lines = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
                Category sub = lines.SubCategories.Cast<Category>().FirstOrDefault(x => x.Name == LineStyle)
                               ?? doc.Settings.Categories.NewSubcategory(lines, LineStyle);
                sub.LineColor = LineColor;
                sub.SetLineWeight(4, GraphicsStyleType.Projection);
                return sub.GetGraphicsStyle(GraphicsStyleType.Projection);
            }
            catch { return null; }
        }

        private static ElementId HatchMaterial(Document doc, string name, Color color)
        {
            var mat = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().FirstOrDefault(x => x.Name == name)
                      ?? doc.GetElement(Material.Create(doc, name)) as Material;
            mat.Color = color;
            mat.Transparency = 80; // 20% fill, as in the headset
            var hatch = HatchPattern(doc);
            if (hatch != ElementId.InvalidElementId)
            {
                mat.SurfaceForegroundPatternId = hatch;
                mat.SurfaceForegroundPatternColor = color;
            }
            return mat.Id;
        }

        private static ElementId HatchPattern(Document doc)
        {
            const string name = "Room2Revit hatch";
            var existing = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
                .FirstOrDefault(f => f.Name == name);
            if (existing != null) return existing.Id;
            try
            {
                var fp = new FillPattern(name, FillPatternTarget.Drafting, FillPatternHostOrientation.ToView, Math.PI / 4, 3.0 / 304.8);
                return FillPatternElement.Create(doc, fp).Id;
            }
            catch { return ElementId.InvalidElementId; }
        }

        private static void RemovePrevious(Document doc)
        {
            var ids = new List<ElementId>();
            ids.AddRange(new FilteredElementCollector(doc).OfClass(typeof(DirectShape)).Cast<DirectShape>()
                .Where(d => d.ApplicationDataId == ShapeId).Select(d => d.Id));
            ids.AddRange(new FilteredElementCollector(doc).OfClass(typeof(CurveElement)).OfType<ModelCurve>()
                .Where(m => m.LineStyle?.Name == LineStyle).Select(m => m.Id));
            if (ids.Count > 0) doc.Delete(ids);
        }
    }
}
