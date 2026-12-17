// Places furniture (desks, tables, chairs, sofas...) from the scan.
// For each piece it uses a Revit family of the right kind: one already in the project, or one
// loaded from Revit's own library. The type is copied and its Width / Depth / Height are set
// to the scanned size when the family allows it. If no family fits, a plain box of the right
// size is placed instead, so nothing is lost.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace RoomToRevit
{
    public static class FurnitureBuilder
    {
        public const string BoxId = "Room2Revit furniture box";
        private const double FeetPerMetre = 1.0 / 0.3048;
        private static double Ft(double m) => m * FeetPerMetre;

        /// <summary>Words to look for in family names, per kind (first match wins).</summary>
        private static readonly Dictionary<string, string[]> Keywords = new Dictionary<string, string[]>
        {
            ["desk"] = new[] { "Desk", "Table" },
            ["table"] = new[] { "Table-Rectangular", "Table", "Desk" },
            ["chair"] = new[] { "Chair" },
            ["sofa"] = new[] { "Sofa", "Couch" },
            ["storage"] = new[] { "Shelving", "Shelf", "Cabinet", "Storage", "Bookcase", "Wardrobe" },
            ["bed"] = new[] { "Bed" },
            ["screen"] = new[] { "Television", "TV", "Monitor" },
            ["plant"] = new[] { "Plant" },
            ["toilet"] = new[] { "Toilet", "Water Closet", "WC" },
            ["sink"] = new[] { "Sink", "Lavatory", "Basin" },
            ["fridge"] = new[] { "Refrigerator", "Fridge" },
            ["appliance"] = new[] { "Range", "Oven", "Microwave", "Appliance" },
        };

        private static readonly BuiltInCategory[] Cats =
        {
            BuiltInCategory.OST_Furniture, BuiltInCategory.OST_FurnitureSystems,
            BuiltInCategory.OST_Casework, BuiltInCategory.OST_Planting, BuiltInCategory.OST_SpecialityEquipment,
            BuiltInCategory.OST_PlumbingFixtures,
        };

        private static readonly HashSet<string> TriedLoading = new HashSet<string>();

        public static void Build(Document doc, RoomData room, Calibration cal, BuildReport report)
        {
            var items = room.furniture ?? new FurnitureData[0];
            cal ??= new Calibration();
            V2 c = RoomGeometry.Centroid(room);

            // Each piece goes in on its own, so one family that can't take a size never blocks the rest
            // (Revit's "Can't make type" error). Undo still sees one step.
            using var group = new TransactionGroup(doc, "Room to Revit: furniture");
            group.Start();
            Level level = null;
            Run(doc, "Remove previous furniture", () => { RemovePrevious(doc); level = RoomBuilder.PickLevel(doc); }, out _);
            if (items.Length == 0 || level == null) { group.Assimilate(); return; }

            foreach (var f in items)
            {
                if (f == null || f.center == null || f.width <= 0.01 || f.depth <= 0.01 || f.height <= 0.01) continue;
                // Same tape-measure correction as the walls.
                double cx = c.X + (f.center.x - c.X) * cal.ScaleXY, cy = c.Y + (f.center.y - c.Y) * cal.ScaleXY;
                double w = f.width * cal.ScaleXY, d = f.depth * cal.ScaleXY, h = f.height * cal.ScaleZ;
                var centre = new XYZ(Ft(cx), Ft(cy), level.Elevation + Ft(f.center.z * cal.ScaleZ));
                double angle = f.angle * Math.PI / 180.0;
                string kind = (f.kind ?? "other").ToLowerInvariant();
                string size = $"{Math.Round(w * 100)}x{Math.Round(d * 100)}x{Math.Round(h * 100)} cm";

                FamilySymbol symbol = null;
                Run(doc, "Find family", () => symbol = FindSymbol(doc, kind, report), out _);

                bool placed = false;
                if (symbol != null)
                {
                    // 1) the family at the scanned size, 2) the family at its own size.
                    placed = Run(doc, "Place " + kind, () => PlaceOrThrow(doc, symbol, level, centre, angle, w, d, h, true), out _);
                    if (!placed && Run(doc, "Place " + kind, () => PlaceOrThrow(doc, symbol, level, centre, angle, w, d, h, false), out _))
                    {
                        placed = true;
                        report.Notes.Add($"{symbol.Family?.Name} can't be made {size}, so its standard size was used for this {kind}.");
                    }
                }
                if (placed) { report.Furniture++; continue; }

                // 3) a plain box of the scanned size.
                if (Run(doc, "Place " + kind + " box", () => PlaceBox(doc, centre, angle, w, d, h, kind), out var err))
                    report.FurnitureBoxes++;
                else
                    report.Notes.Add($"Furniture {f.id} ({kind}) skipped: {err}");
            }
            group.Assimilate();
        }

        private static void PlaceOrThrow(Document doc, FamilySymbol symbol, Level level, XYZ centre, double angle,
            double w, double d, double h, bool sized)
        {
            if (!PlaceFamily(doc, symbol, level, centre, angle, w, d, h, sized))
                throw new InvalidOperationException("Revit could not place the family.");
        }

        /// <summary>
        /// Runs one step in its own transaction. If Revit reports an error (for example a family
        /// that can't be built at that size), the step is quietly undone instead of showing an
        /// error box, and false is returned. Warnings are dismissed.
        /// </summary>
        private static bool Run(Document doc, string name, Action work, out string error)
        {
            error = null;
            var guard = new RollBackOnError();
            using var tx = new Transaction(doc, "Room to Revit: " + name);
            var opts = tx.GetFailureHandlingOptions();
            opts.SetFailuresPreprocessor(guard);
            opts.SetClearAfterRollback(true);
            tx.SetFailureHandlingOptions(opts);
            tx.Start();
            try { work(); }
            catch (Exception e)
            {
                error = e.Message;
                if (tx.GetStatus() == TransactionStatus.Started) tx.RollBack();
                return false;
            }
            var status = tx.Commit();
            if (guard.Failed || status != TransactionStatus.Committed) { error = guard.Message ?? "Revit rejected the change."; return false; }
            return true;
        }

        private sealed class RollBackOnError : IFailuresPreprocessor
        {
            public bool Failed;
            public string Message;

            public FailureProcessingResult PreprocessFailures(FailuresAccessor a)
            {
                foreach (var f in a.GetFailureMessages())
                {
                    if (f.GetSeverity() == FailureSeverity.Warning) { a.DeleteWarning(f); continue; }
                    Failed = true;
                    Message ??= f.GetDescriptionText();
                }
                return Failed ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
            }
        }

        // ---------- Families ----------

        private static FamilySymbol FindSymbol(Document doc, string kind, BuildReport report)
        {
            if (!Keywords.TryGetValue(kind, out var words)) return null;
            var symbol = FindLoaded(doc, words);
            if (symbol != null || TriedLoading.Contains(kind)) return symbol;

            TriedLoading.Add(kind);
            string file = FindInLibrary(doc, words);
            if (file != null && doc.LoadFamily(file, out _))
            {
                report.Notes.Add($"Loaded {Path.GetFileName(file)} from the Revit library for {kind}s.");
                symbol = FindLoaded(doc, words);
            }
            return symbol;
        }

        private static FamilySymbol FindLoaded(Document doc, string[] words)
        {
            var all = new List<FamilySymbol>();
            foreach (var cat in Cats)
                all.AddRange(new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).OfCategory(cat).Cast<FamilySymbol>());
            foreach (var word in words)
            {
                var hit = all.Where(s => s.Family != null && s.Family.Name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0
                                         && !s.Name.StartsWith("Room2Revit "))
                             .OrderBy(s => s.Family.Name.Length).FirstOrDefault();
                if (hit != null) return hit;
            }
            return null;
        }

        private static string FindInLibrary(Document doc, string[] words)
        {
            var roots = new List<string>();
            try { roots.AddRange(doc.Application.GetLibraryPaths().Values); } catch { }
            roots.Add(@"C:\ProgramData\Autodesk\RVT 2027\Libraries");
            var files = new List<string>();
            foreach (var root in roots.Where(Directory.Exists).Distinct())
            {
                try
                {
                    foreach (var f in Directory.EnumerateFiles(root, "*.rfa", SearchOption.AllDirectories))
                    {
                        string dir = f.ToLowerInvariant();
                        if (dir.Contains("furniture") || dir.Contains("casework") || dir.Contains("planting") || dir.Contains("specialty")
                            || dir.Contains("plumbing"))
                            files.Add(f);
                    }
                }
                catch { }
            }
            foreach (var word in words)
            {
                var hit = files.Where(f => Path.GetFileNameWithoutExtension(f).IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)
                               .OrderBy(f => Path.GetFileName(f).Length).FirstOrDefault();
                if (hit != null) return hit;
            }
            return null;
        }

        private static bool PlaceFamily(Document doc, FamilySymbol symbol, Level level, XYZ centre, double angle,
            double w, double d, double h, bool sized)
        {
            if (sized) symbol = SizedType(doc, symbol, w, d, h);
            if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }

            var inst = doc.Create.NewFamilyInstance(new XYZ(centre.X, centre.Y, level.Elevation), symbol, level, StructuralType.NonStructural);
            if (inst == null) return false;
            inst.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM)?.Set(centre.Z - level.Elevation);
            RoomBuilder.Mark(inst);

            var axis = Line.CreateBound(new XYZ(centre.X, centre.Y, 0), new XYZ(centre.X, centre.Y, 1));
            if (Math.Abs(angle) > 1e-6) ElementTransformUtils.RotateElement(doc, inst.Id, axis, angle);

            // Families put their origin in different places (corner, centre...). Move the
            // finished piece so its footprint centre lands on the scanned centre.
            doc.Regenerate();
            var bb = inst.get_BoundingBox(null);
            if (bb != null)
            {
                var mid = (bb.Min + bb.Max) / 2;
                var move = new XYZ(centre.X - mid.X, centre.Y - mid.Y, 0);
                if (move.GetLength() > 1e-4) ElementTransformUtils.MoveElement(doc, inst.Id, move);
            }
            return true;
        }

        /// <summary>A copy of the type with the scanned size, when the family has size parameters.</summary>
        private static FamilySymbol SizedType(Document doc, FamilySymbol symbol, double w, double d, double h)
        {
            string name = $"Room2Revit {Math.Round(w * 100)}x{Math.Round(d * 100)}x{Math.Round(h * 100)} cm";
            var existing = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                .FirstOrDefault(s => s.Family?.Id == symbol.Family?.Id && s.Name == name);
            if (existing != null) return existing;

            bool any = HasDouble(symbol, "Width") || HasDouble(symbol, "Depth") || HasDouble(symbol, "Length") || HasDouble(symbol, "Height");
            if (!any) return symbol;
            FamilySymbol copy;
            try { copy = symbol.Duplicate(name) as FamilySymbol; }
            catch { return symbol; }
            if (copy == null) return symbol;
            Set(copy, "Width", w);
            if (!Set(copy, "Depth", d)) Set(copy, "Length", d);
            Set(copy, "Height", h);
            return copy;
        }

        private static bool HasDouble(Element e, string name)
        {
            var p = e.LookupParameter(name);
            return p != null && !p.IsReadOnly && p.StorageType == StorageType.Double;
        }

        private static bool Set(Element e, string name, double metres)
        {
            if (!HasDouble(e, name)) return false;
            try { return e.LookupParameter(name).Set(Ft(metres)); } catch { return false; }
        }

        // ---------- Plain boxes ----------

        private static void PlaceBox(Document doc, XYZ centre, double angle, double w, double d, double h, string kind)
        {
            double hw = Ft(w) / 2, hd = Ft(d) / 2;
            XYZ ux = new XYZ(Math.Cos(angle), Math.Sin(angle), 0), uy = new XYZ(-Math.Sin(angle), Math.Cos(angle), 0);
            var pts = new[]
            {
                centre - ux * hw - uy * hd, centre + ux * hw - uy * hd,
                centre + ux * hw + uy * hd, centre - ux * hw + uy * hd,
            };
            var loop = new CurveLoop();
            for (int i = 0; i < 4; i++) loop.Append(Line.CreateBound(pts[i], pts[(i + 1) % 4]));
            var solid = GeometryCreationUtilities.CreateExtrusionGeometry(new[] { loop }, XYZ.BasisZ, Ft(h));

            var cat = new ElementId(DirectShape.IsValidCategoryId(new ElementId(BuiltInCategory.OST_Furniture), doc)
                ? BuiltInCategory.OST_Furniture : BuiltInCategory.OST_GenericModel);
            var ds = DirectShape.CreateElement(doc, cat);
            ds.ApplicationId = "Room2Revit";
            ds.ApplicationDataId = BoxId;
            ds.SetShape(new GeometryObject[] { solid });
            ds.SetName(char.ToUpper(kind[0]) + kind.Substring(1) + " (scanned size)");
            RoomBuilder.Mark(ds);
        }

        // ---------- Cleanup ----------

        private static void RemovePrevious(Document doc)
        {
            var ids = new List<ElementId>();
            foreach (var cat in Cats.Append(BuiltInCategory.OST_GenericModel))
            {
                foreach (var e in new FilteredElementCollector(doc).OfCategory(cat).WhereElementIsNotElementType())
                {
                    if (e is DirectShape ds && ds.ApplicationDataId != BoxId) continue; // keep the scan mesh
                    var p = e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                    if (p != null && p.AsString() == RoomBuilder.Marker) ids.Add(e.Id);
                }
            }
            foreach (var id in ids)
            {
                if (doc.GetElement(id) == null) continue;
                try { doc.Delete(id); } catch { }
            }
        }
    }
}
