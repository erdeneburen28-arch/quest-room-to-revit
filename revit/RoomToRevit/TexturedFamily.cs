// The photo-textured scan mesh inside Revit, done the way it works by hand with a SketchUp OBJ:
//   1. write an OBJ + MTL with the texture JPG in a materials folder (Z up, metres, Revit axes),
//   2. make a new Generic Model family and import the OBJ into it (Revit wraps the texture itself),
//   3. save the family (.rfa) next to the scan files, load it into the project and place it at the origin.
// The texture shows in Realistic views. If any step fails, the caller keeps the coloured mesh instead.
using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace RoomToRevit
{
    public static class TexturedFamily
    {
        public const string FamilyPrefix = "Room2Revit scan mesh ";

        /// <summary>Writes the files, builds the family and loads it (call OUTSIDE a transaction on doc). Returns the family file, or null.</summary>
        public static string MakeFamily(Document doc, ScanCloud scan, Func<float, float, float, (float, float, float)> xf,
            string dir, string name, BuildReport report)
        {
            if (scan.ExportMesh == null || scan.Textured == null) return null;
            try
            {
                // SketchUp-style: OBJ + MTL, textures in their own folder.
                string texDir = name + "_textures";
                Directory.CreateDirectory(Path.Combine(dir, texDir));
                string tex = texDir + "/scan_texture.jpg";
                PhotoDecoder.SaveJpeg(Path.Combine(dir, texDir, "scan_texture.jpg"), scan.Textured.Atlas, scan.Textured.AtlasSize, scan.Textured.AtlasSize);
                string obj = Path.Combine(dir, name + "_for_revit.obj");
                MeshExport.WriteTexturedObj(obj, scan.ExportMesh, scan.Textured, tex, xf, zUp: true);

                string template = FindTemplate(doc.Application);
                if (template == null) { report.Notes.Add("Textured mesh family skipped: Revit's Generic Model family template wasn't found."); return null; }

                Document fam = doc.Application.NewFamilyDocument(template);
                try
                {
                    using (var t = new Transaction(fam, "Import scan OBJ"))
                    {
                        t.Start();
                        View view = new FilteredElementCollector(fam).OfClass(typeof(View3D)).Cast<View3D>().FirstOrDefault(v => !v.IsTemplate)
                                    ?? (View)new FilteredElementCollector(fam).OfClass(typeof(ViewPlan)).Cast<ViewPlan>().FirstOrDefault(v => !v.IsTemplate);
                        var opt = new OBJImportOptions { Placement = ImportPlacement.Origin, Unit = ImportUnit.Meter, ThisViewOnly = false };
                        fam.Import(obj, opt, view);
                        t.Commit();
                    }
                    string rfa = Path.Combine(dir, FamilyPrefix.Trim().Replace(' ', '_') + "_" + name + ".rfa");
                    fam.SaveAs(rfa, new SaveAsOptions { OverwriteExistingFile = true });
                    return rfa;
                }
                finally { fam.Close(false); }
            }
            catch (Exception e)
            {
                report.Notes.Add("Textured mesh family skipped: " + e.Message);
                return null;
            }
        }

        /// <summary>Loads the family and places it at the project origin on the level (inside a transaction on doc).</summary>
        public static bool Place(Document doc, string rfa, string familyName, Level level, BuildReport report)
        {
            try
            {
                if (!doc.LoadFamily(rfa, out Family family) || family == null) { report.Notes.Add("Textured mesh family didn't load."); return false; }
                try { family.Name = familyName; } catch { /* name taken: keep the file name */ }
                var symbolId = family.GetFamilySymbolIds().FirstOrDefault();
                if (symbolId == null) return false;
                var symbol = (FamilySymbol)doc.GetElement(symbolId);
                if (!symbol.IsActive) symbol.Activate();
                var inst = doc.Create.NewFamilyInstance(new XYZ(0, 0, level.Elevation), symbol, level, StructuralType.NonStructural);
                inst.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM)?.Set(0);
                inst.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(ScanLayers.MeshName);
                report.Notes.Add("Photo-textured mesh: family \"" + family.Name + "\" (see it in a Realistic view).");
                return true;
            }
            catch (Exception e)
            {
                report.Notes.Add("Textured mesh family not placed: " + e.Message);
                return false;
            }
        }

        public static void RemovePrevious(Document doc)
        {
            var ids = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                .Where(f => f.Name.StartsWith(FamilyPrefix) || f.Name.StartsWith(FamilyPrefix.Trim().Replace(' ', '_'))).Select(f => f.Id).ToList();
            foreach (var id in ids) try { doc.Delete(id); } catch { }
        }

        private static string FindTemplate(Autodesk.Revit.ApplicationServices.Application app)
        {
            string root = app.FamilyTemplatePath;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return null;
            foreach (var dirToSearch in new[] { root, Path.GetDirectoryName(root) })
            {
                if (string.IsNullOrEmpty(dirToSearch) || !Directory.Exists(dirToSearch)) continue;
                var files = Directory.GetFiles(dirToSearch, "*Generic Model.rft", SearchOption.AllDirectories);
                var pick = files.FirstOrDefault(f => Path.GetFileName(f).Equals("Metric Generic Model.rft", StringComparison.OrdinalIgnoreCase))
                           ?? files.FirstOrDefault(f => !Path.GetFileName(f).Contains("based", StringComparison.OrdinalIgnoreCase))
                           ?? files.FirstOrDefault();
                if (pick != null) return pick;
            }
            return null;
        }
    }
}
