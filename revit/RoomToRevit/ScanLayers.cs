// Puts the walk-around scan into Revit as two extra layers, and saves it to files:
//   - Point cloud layer: a native Revit point cloud (our *.r2rpc format, see ScanPointCloudEngine)
//   - Mesh layer: one coloured DirectShape (Generic Models) named "Room2Revit scan mesh"
//   - Files: the raw scan (.r2rscan), a photo-textured OBJ (with .mtl + .jpg), a coloured OBJ and
//     PLY mesh, and a PLY point cloud
// Plus three 3D views, one per layer: point cloud, mesh, Revit model.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.PointClouds;

namespace RoomToRevit
{
    public static class ScanLayers
    {
        public const string MeshName = "Room2Revit scan mesh";
        public const string FilePrefix = "r2r_scan_";
        public const string ViewPointCloud = "Room2Revit - 1 Point cloud";
        public const string ViewMesh = "Room2Revit - 2 Mesh";
        public const string ViewModel = "Room2Revit - 3 Revit model";

        private const double FeetPerMetre = 1.0 / 0.3048;
        private static int _fileCounter;

        /// <summary>Folder for scan files: next to the Revit project if it is saved, else Documents\Room2Revit scans.</summary>
        public static string ScanFolder(Document doc)
        {
            string baseDir = !string.IsNullOrEmpty(doc.PathName) && !doc.IsWorkshared
                ? Path.GetDirectoryName(doc.PathName)
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string dir = Path.Combine(baseDir, "Room2Revit scans");
            Directory.CreateDirectory(dir);
            return dir;
        }

        public static void Build(Document doc, RoomData room, Calibration cal, BuildReport report)
        {
            var scan = room.Scan;
            if (scan == null || scan.Count == 0) return;
            if (scan.RevitMesh == null && scan.Count >= 100) scan.PrepareMeshes();

            // Same correction as the walls: scale around the room centre.
            cal ??= new Calibration();
            V2 c = RoomGeometry.Centroid(room);
            (float, float, float) Xf(float x, float y, float z) =>
                ((float)(c.X + (x - c.X) * cal.ScaleXY), (float)(c.Y + (y - c.Y) * cal.ScaleXY), (float)(z * cal.ScaleZ));

            // ---- Files ----
            string dir = ScanFolder(doc);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + (++_fileCounter);
            string name = FilePrefix + stamp;
            try
            {
                if (room.RawMessage != null) File.WriteAllBytes(Path.Combine(dir, name + ".r2rscan"), room.RawMessage);
                if (scan.ExportMesh != null)
                {
                    if (scan.Textured != null)
                    {
                        // Real photo texture: OBJ + MTL + JPG, opens textured in Blender, 3ds Max, MeshLab, etc.
                        string tex = name + "_texture.jpg";
                        PhotoDecoder.SaveJpeg(Path.Combine(dir, tex), scan.Textured.Atlas, scan.Textured.AtlasSize, scan.Textured.AtlasSize);
                        MeshExport.WriteTexturedObj(Path.Combine(dir, name + "_textured.obj"), scan.ExportMesh, scan.Textured, tex, Xf);
                        report.Notes.Add("Photo-textured mesh: " + name + "_textured.obj");
                    }
                    MeshExport.WriteObj(Path.Combine(dir, name + "_mesh.obj"), scan.ExportMesh, Xf);
                    MeshExport.WritePlyMesh(Path.Combine(dir, name + "_mesh.ply"), scan.ExportMesh, Xf);
                }
                if (!string.IsNullOrEmpty(scan.TextureNote)) report.Notes.Add(scan.TextureNote);
                MeshExport.WritePlyPoints(Path.Combine(dir, name + "_points.ply"), scan, Xf);
                report.Notes.Add("Scan files saved in: " + dir);
            }
            catch (Exception e) { report.Notes.Add("Could not save scan files: " + e.Message); }

            // The photo-textured mesh as a family (made before the transaction: it opens its own family file).
            string rfa = scan.Textured != null ? TexturedFamily.MakeFamily(doc, scan, Xf, dir, name, report) : null;

            Level level = RoomBuilder.PickLevel(doc);
            double z0 = level.Elevation;

            using var tx = new Transaction(doc, "Room to Revit: scan layers");
            tx.Start();
            RemovePrevious(doc);
            TexturedFamily.RemovePrevious(doc);

            // ---- Point cloud layer ----
            try
            {
                var pts = new List<CloudPoint>(scan.Count);
                for (int i = 0; i < scan.Count; i++)
                {
                    var (x, y, z) = Xf(scan.X[i], scan.Y[i], scan.Z[i]);
                    pts.Add(new CloudPoint((float)(x * FeetPerMetre), (float)(y * FeetPerMetre), (float)(z * FeetPerMetre + z0),
                        ScanPointCloudEngine.PackColor(scan.R[i], scan.G[i], scan.B[i])));
                }
                string pcPath = Path.Combine(dir, name + ".r2rpc");
                ScanPointCloudEngine.Write(pcPath, pts);
                var type = PointCloudType.Create(doc, ScanPointCloudEngine.Identifier, pcPath);
                PointCloudInstance.Create(doc, type.Id, Transform.Identity);
                report.Notes.Add($"Point cloud layer: {scan.Count:N0} points.");
            }
            catch (Exception e) { report.Notes.Add("Point cloud layer skipped: " + e.Message); }

            // ---- Mesh layer ----
            try
            {
                var m = scan.RevitMesh;
                if (rfa != null && TexturedFamily.Place(doc, rfa, TexturedFamily.FamilyPrefix + stamp, level, report))
                {
                    // The textured family is the mesh layer; the coloured mesh would only sit on top of it.
                }
                else if (m != null && m.TriangleCount > 0)
                {
                    int faces = BuildMesh(doc, m, Xf, z0);
                    report.Notes.Add($"Mesh layer: {faces:N0} triangles ({m.VoxelSize * 100:0} cm detail). Full detail is in the OBJ file.");
                }
                else report.Notes.Add("Mesh layer skipped: not enough scan points for a surface.");
            }
            catch (Exception e) { report.Notes.Add("Mesh layer skipped: " + e.Message); }

            // ---- Real photos on the Revit walls, floor and ceiling ----
            if (!room.IsPointCloudOnly)
            {
                try
                {
                    double sxy = cal.ScaleXY, sz = cal.ScaleZ;
                    (float, float, float) ToScan(XYZ p)
                    {
                        double x = p.X / FeetPerMetre, y = p.Y / FeetPerMetre, z = (p.Z - z0) / FeetPerMetre;
                        return ((float)(c.X + (x - c.X) / sxy), (float)(c.Y + (y - c.Y) / sxy), (float)(z / sz));
                    }
                    WallPhotos.Apply(doc, scan, ToScan, dir, name, report);
                }
                catch (Exception e) { report.Notes.Add("Wall photos skipped: " + e.Message); }
            }
            scan.Views = null; // free the decoded photos

            try { EnsureLayerViews(doc); }
            catch (Exception e) { report.Notes.Add("Layer views skipped: " + e.Message); }

            tx.Commit();
        }

        // ---------- Mesh ----------

        private static int BuildMesh(Document doc, ScanMesh m, Func<float, float, float, (float, float, float)> xf, double z0)
        {
            var pts = new XYZ[m.VertexCount];
            for (int i = 0; i < m.VertexCount; i++)
            {
                var (x, y, z) = xf(m.V[3 * i], m.V[3 * i + 1], m.V[3 * i + 2]);
                pts[i] = new XYZ(x * FeetPerMetre, y * FeetPerMetre, z * FeetPerMetre + z0);
            }

            // One face set per colour: a Revit mesh carries ONE material, so mixing colours in one set
            // left the whole scan mesh in the default grey.
            var materials = new Dictionary<int, ElementId>();
            var existing = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                .GroupBy(x => x.Name).ToDictionary(gr => gr.Key, gr => gr.First().Id);
            var byColour = new Dictionary<ElementId, List<(XYZ, XYZ, XYZ)>>();
            double minLen2 = Math.Pow(doc.Application.ShortCurveTolerance, 2);
            for (int t = 0; t < m.TriangleCount; t++)
            {
                int a = m.T[3 * t], b = m.T[3 * t + 1], c = m.T[3 * t + 2];
                var pa = pts[a]; var pb = pts[b]; var pc = pts[c];
                if (pa.DistanceTo(pb) < 1e-4 || pb.DistanceTo(pc) < 1e-4 || pc.DistanceTo(pa) < 1e-4) continue;
                if ((pb - pa).CrossProduct(pc - pa).GetLength() < minLen2) continue; // sliver
                int r = (m.C[3 * a] + m.C[3 * b] + m.C[3 * c]) / 3;
                int g = (m.C[3 * a + 1] + m.C[3 * b + 1] + m.C[3 * c + 1]) / 3;
                int bl = (m.C[3 * a + 2] + m.C[3 * b + 2] + m.C[3 * c + 2]) / 3;
                var mat = ColorMaterial(doc, materials, existing, r, g, bl);
                if (!byColour.TryGetValue(mat, out var list)) byColour[mat] = list = new List<(XYZ, XYZ, XYZ)>();
                list.Add((pa, pb, pc));
            }

            var builder = new TessellatedShapeBuilder
            {
                Target = TessellatedShapeBuilderTarget.Mesh,
                Fallback = TessellatedShapeBuilderFallback.Salvage,
                GraphicsStyleId = ElementId.InvalidElementId,
            };
            int added = 0;
            foreach (var kv in byColour)
            {
                builder.OpenConnectedFaceSet(false);
                foreach (var (pa, pb, pc) in kv.Value)
                {
                    builder.AddFace(new TessellatedFace(new List<XYZ> { pa, pb, pc }, kv.Key));
                    added++;
                }
                builder.CloseConnectedFaceSet();
            }
            builder.Build();
            var result = builder.GetBuildResult();

            var ds = DirectShape.CreateElement(doc, new ElementId(BuiltInCategory.OST_GenericModel));
            ds.ApplicationId = "Room2Revit";
            ds.ApplicationDataId = MeshName;
            ds.SetShape(result.GetGeometricalObjects());
            ds.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(RoomBuilder.Marker);
            return added;
        }

        /// <summary>Colours are rounded to 16 levels per channel (only the colours the scan uses become materials).</summary>
        private static ElementId ColorMaterial(Document doc, Dictionary<int, ElementId> cache, Dictionary<string, ElementId> byName, int r, int g, int b)
        {
            int q(int v) => Math.Min(15, Math.Max(0, v) / 16);
            int key = (q(r) << 8) | (q(g) << 4) | q(b);
            if (cache.TryGetValue(key, out var id)) return id;

            byte R = (byte)(q(r) * 16 + 8), G = (byte)(q(g) * 16 + 8), B = (byte)(q(b) * 16 + 8);
            string name = $"Room2Revit scan colour {R:X2}{G:X2}{B:X2}";
            if (!byName.TryGetValue(name, out id))
            {
                var mat = doc.GetElement(Material.Create(doc, name)) as Material;
                mat.Color = new Color(R, G, B);
                mat.UseRenderAppearanceForShading = false;
                id = mat.Id;
                byName[name] = id;
            }
            cache[key] = id;
            return id;
        }

        // ---------- Cleanup ----------

        private static void RemovePrevious(Document doc)
        {
            var ids = new List<ElementId>();
            ids.AddRange(new FilteredElementCollector(doc).OfClass(typeof(DirectShape)).Cast<DirectShape>()
                .Where(d => d.ApplicationDataId == MeshName).Select(d => d.Id));
            ids.AddRange(new FilteredElementCollector(doc).OfClass(typeof(PointCloudType))
                .Where(t => t.Name.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase)).Select(t => t.Id));
            foreach (var id in ids)
            {
                if (doc.GetElement(id) == null) continue;
                try { doc.Delete(id); } catch { }
            }
        }

        // ---------- Layer views ----------

        private static void EnsureLayerViews(Document doc)
        {
            var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(v => v.ViewFamily == ViewFamily.ThreeDimensional);
            if (vft == null) return;

            var pc = new ElementId(BuiltInCategory.OST_PointClouds);
            var gm = new ElementId(BuiltInCategory.OST_GenericModel);

            Setup(doc, vft, ViewPointCloud, id => id != pc);
            Setup(doc, vft, ViewMesh, id => id != gm);
            Setup(doc, vft, ViewModel, id => id == pc || id == gm);
        }

        private static void Setup(Document doc, ViewFamilyType vft, string name, Func<ElementId, bool> hide)
        {
            var view = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .FirstOrDefault(v => !v.IsTemplate && v.Name == name);
            if (view == null)
            {
                view = View3D.CreateIsometric(doc, vft.Id);
                view.Name = name;
                view.DisplayStyle = DisplayStyle.Shading;
            }
            if (view.ViewTemplateId != ElementId.InvalidElementId) return; // a template controls it
            foreach (Category cat in doc.Settings.Categories)
            {
                if (cat.CategoryType != CategoryType.Model) continue;
                if (!view.CanCategoryBeHidden(cat.Id)) continue;
                try { view.SetCategoryHidden(cat.Id, hide(cat.Id)); } catch { }
            }
        }
    }
}
