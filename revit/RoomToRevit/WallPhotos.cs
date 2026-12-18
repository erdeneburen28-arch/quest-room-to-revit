// Real photos on the Revit walls, floor and ceiling.
//
// Revit can't stretch a photo over a scanned mesh, but it can show an image material on a flat face.
// For every wall (room side), the floor (top) and the ceiling (underside) built by RoomBuilder we:
//   1. make a straight-on picture of that face from the headset's camera photos (PlanePhotos, ~1 cm a pixel),
//   2. save it as a JPG next to the other scan files,
//   3. make a material whose appearance uses that JPG at real-world size, and
//   4. paint the face with it (like Revit's Paint tool), so only that face changes.
// The photos show in Realistic views and renders; Shaded views show the photo's average colour.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Visual;

namespace RoomToRevit
{
    public static class WallPhotos
    {
        public const string MaterialPrefix = "Room2Revit photo ";
        private const double FeetPerMetre = 1.0 / 0.3048;
        private const double PixelMetres = 0.01; // 1 cm a pixel
        private const int MaxPixels = 2048;      // longest side of one picture
        /// <summary>
        /// Revit lines a painted face's image up with the project's origin (world mapping), so the image
        /// is shifted by the face's position. If pictures ever look shifted on the walls, flip this.
        /// </summary>
        private const bool WorldAligned = true;

        /// <param name="toScan">Revit feet -> scan metres (undoes the tape-measure correction and level height).</param>
        public static void Apply(Document doc, ScanCloud scan, Func<XYZ, (float, float, float)> toScan,
            string dir, string baseName, BuildReport report)
        {
            if (scan.Views == null || scan.Views.Count == 0) { report.Notes.Add("Wall photos skipped: no camera photos in this scan."); return; }
            var photos = new PlanePhotos(scan.Views, scan.RevitMesh);
            if (photos.PhotoCount == 0) { report.Notes.Add("Wall photos skipped: no usable camera photos."); return; }

            RemoveOldMaterials(doc);
            Asset generic = GenericAsset(doc);
            if (generic == null) { report.Notes.Add("Wall photos skipped: Revit's Generic appearance is missing."); return; }

            var faces = new List<(Element el, Reference r, string label)>();
            foreach (var e in Marked<Wall>(doc))
                foreach (var r in HostObjectUtils.GetSideFaces(e, ShellLayerType.Interior)) faces.Add((e, r, "wall"));
            foreach (var e in Marked<Floor>(doc))
                foreach (var r in HostObjectUtils.GetTopFaces(e)) faces.Add((e, r, "floor"));
            foreach (var e in Marked<Ceiling>(doc))
                foreach (var r in HostObjectUtils.GetBottomFaces(e)) faces.Add((e, r, "ceiling"));

            int done = 0, n = 0;
            float coverSum = 0;
            foreach (var (el, r, label) in faces)
            {
                n++;
                try
                {
                    if (!(el.GetGeometryObjectFromReference(r) is PlanarFace face)) continue;
                    if (!Rectangle(face, out XYZ o, out XYZ uDir, out XYZ vDir, out double uLen, out double vLen)) continue;
                    double wM = uLen / FeetPerMetre, hM = vLen / FeetPerMetre;
                    double px = Math.Max(PixelMetres, Math.Max(wM, hM) / MaxPixels);
                    int w = Math.Max(16, (int)Math.Round(wM / px)), h = Math.Max(16, (int)Math.Round(hM / px));

                    // The rectangle in scan axes.
                    var so = toScan(o); var su = toScan(o + uDir * uLen); var sv = toScan(o + vDir * vLen);
                    float[] O = { so.Item1, so.Item2, so.Item3 };
                    float[] U = { su.Item1 - O[0], su.Item2 - O[1], su.Item3 - O[2] };
                    float[] V = { sv.Item1 - O[0], sv.Item2 - O[1], sv.Item3 - O[2] };
                    var rgb = photos.Render(O, U, V, w, h, out float coverage);
                    if (rgb == null || coverage < 0.05f) continue;

                    string file = Path.Combine(dir, $"{baseName}_photo_{label}{n}.jpg");
                    PhotoDecoder.SaveJpeg(file, rgb, w, h, 88);
                    var mat = PhotoMaterial(doc, generic, $"{MaterialPrefix}{label} {n}", file, Average(rgb),
                        uLen, vLen, WorldAligned ? -o.DotProduct(uDir) : 0, WorldAligned ? -o.DotProduct(vDir) : 0);
                    doc.Paint(el.Id, face, mat);
                    done++;
                    coverSum += coverage;
                }
                catch (Exception ex) { report.Notes.Add($"Photo for {label} {n} skipped: {ex.Message}"); }
            }
            if (done > 0)
                report.Notes.Add($"Wall photos: {done} of {faces.Count} faces ({100 * coverSum / done:0}% seen by the camera). Use a Realistic view to see them.");
            else report.Notes.Add("Wall photos: the camera photos didn't cover the walls.");
        }

        private static IEnumerable<T> Marked<T>(Document doc) where T : Element =>
            new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>().Where(e =>
                e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() == RoomBuilder.Marker);

        /// <summary>Smallest rectangle on the face around its edges: right and up as you look at it.</summary>
        private static bool Rectangle(PlanarFace f, out XYZ o, out XYZ u, out XYZ v, out double uLen, out double vLen)
        {
            o = u = v = null; uLen = vLen = 0;
            XYZ n = f.FaceNormal;
            if (Math.Abs(n.Z) < 0.5) { u = XYZ.BasisZ.CrossProduct(n).Normalize(); v = XYZ.BasisZ; }      // wall: seen from the room
            else if (n.Z > 0) { u = XYZ.BasisX; v = XYZ.BasisY; }                                     // floor: seen from above
            else { u = XYZ.BasisX; v = -XYZ.BasisY; }                                                 // ceiling: seen from below
            double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
            foreach (EdgeArray loop in f.EdgeLoops)
                foreach (Edge e in loop)
                    foreach (XYZ p in e.Tessellate())
                    {
                        double a = p.DotProduct(u), b = p.DotProduct(v);
                        u0 = Math.Min(u0, a); u1 = Math.Max(u1, a); v0 = Math.Min(v0, b); v1 = Math.Max(v1, b);
                    }
            uLen = u1 - u0; vLen = v1 - v0;
            if (uLen < 0.3 || vLen < 0.3) return false;
            double depth = f.Origin.DotProduct(n);
            o = u * u0 + v * v0 + n * depth;
            return true;
        }

        private static Color Average(byte[] rgb)
        {
            long r = 0, g = 0, b = 0; int n = rgb.Length / 3;
            for (int i = 0; i < rgb.Length; i += 3) { r += rgb[i]; g += rgb[i + 1]; b += rgb[i + 2]; }
            return new Color((byte)(r / n), (byte)(g / n), (byte)(b / n));
        }

        private static Asset GenericAsset(Document doc)
        {
            try
            {
                return doc.Application.GetAssets(AssetType.Appearance)
                    .FirstOrDefault(a => a.FindByName(Generic.GenericDiffuse) != null && a.Name.IndexOf("Generic", StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? doc.Application.GetAssets(AssetType.Appearance).FirstOrDefault(a => a.FindByName(Generic.GenericDiffuse) != null);
            }
            catch { return null; }
        }

        private static ElementId PhotoMaterial(Document doc, Asset generic, string name, string jpg, Color avg,
            double widthFt, double heightFt, double offXFt, double offYFt)
        {
            var mat = doc.GetElement(Material.Create(doc, name)) as Material;
            var app = AppearanceAssetElement.Create(doc, name, generic);
            mat.AppearanceAssetId = app.Id;
            mat.Color = avg;
            using (var scope = new AppearanceAssetEditScope(doc))
            {
                Asset a = scope.Start(app.Id);
                AssetProperty diffuse = a.FindByName(Generic.GenericDiffuse);
                if (diffuse.NumberOfConnectedProperties == 0) diffuse.AddConnectedAsset("UnifiedBitmapSchema");
                Asset bmp = diffuse.GetSingleConnectedAsset();
                if (bmp.FindByName(UnifiedBitmap.UnifiedbitmapBitmap) is AssetPropertyString path && path.IsValidValue(jpg)) path.Value = jpg;
                SetFeet(bmp, UnifiedBitmap.TextureRealWorldScaleX, widthFt);
                SetFeet(bmp, UnifiedBitmap.TextureRealWorldScaleY, heightFt);
                SetFeet(bmp, UnifiedBitmap.TextureRealWorldOffsetX, offXFt);
                SetFeet(bmp, UnifiedBitmap.TextureRealWorldOffsetY, offYFt);
                if (bmp.FindByName(UnifiedBitmap.TextureURepeat) is AssetPropertyBoolean ur) ur.Value = false;
                if (bmp.FindByName(UnifiedBitmap.TextureVRepeat) is AssetPropertyBoolean vr) vr.Value = false;
                scope.Commit(true);
            }
            return mat.Id;
        }

        private static void SetFeet(Asset a, string prop, double feet)
        {
            if (!(a.FindByName(prop) is AssetPropertyDistance d)) return;
            double v = UnitUtils.Convert(feet, UnitTypeId.Feet, d.GetUnitTypeId());
            if (d.IsValidValue(v)) d.Value = v;
        }

        private static void RemoveOldMaterials(Document doc)
        {
            var old = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                .Where(m => m.Name.StartsWith(MaterialPrefix)).ToList();
            var ids = new List<ElementId>();
            foreach (var m in old)
            {
                ids.Add(m.Id);
                if (m.AppearanceAssetId != ElementId.InvalidElementId) ids.Add(m.AppearanceAssetId);
            }
            if (ids.Count > 0) try { doc.Delete(ids); } catch { /* still in use: leave them */ }
        }
    }
}
