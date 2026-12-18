// Creates native Revit elements (walls, floor, ceiling, doors, windows) from a scanned room.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace RoomToRevit
{
    public class BuildReport
    {
        public int Walls, Floors, Ceilings, Doors, Windows, PlainOpenings, Removed, Furniture, FurnitureBoxes;
        public List<string> Notes = new List<string>();

        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Walls: {Walls}");
            sb.AppendLine($"Floor: {Floors}   Ceiling: {Ceilings}");
            sb.AppendLine($"Doors: {Doors}   Windows: {Windows}");
            if (PlainOpenings > 0) sb.AppendLine($"Plain openings (no matching family found): {PlainOpenings}");
            if (Furniture + FurnitureBoxes > 0)
                sb.AppendLine($"Furniture: {Furniture} families" + (FurnitureBoxes > 0 ? $", {FurnitureBoxes} plain boxes (no matching family found)" : ""));
            if (Removed > 0) sb.AppendLine($"Replaced {Removed} elements from the previous scan.");
            foreach (var n in Notes) sb.AppendLine("- " + n);
            return sb.ToString().TrimEnd();
        }
    }

    public static class RoomBuilder
    {
        /// <summary>Text written into the Comments of every element we create, so a new scan can replace it.</summary>
        public const string Marker = "Room2Revit scan";

        private const double FeetPerMetre = 1.0 / 0.3048;
        private static double Ft(double metres) => metres * FeetPerMetre;
        private static XYZ Xyz(V2 p, double zFt) => new XYZ(Ft(p.X), Ft(p.Y), zFt);

        public static BuildReport Build(Document doc, RoomData room, Calibration cal)
        {
            var report = new BuildReport();
            var plan = RoomGeometry.Plan(room, cal);
            if (plan.Walls.Count == 0)
            {
                report.Notes.Add("The scan has no walls. Run Space Setup on the headset and try again.");
                return report;
            }

            using var tx = new Transaction(doc, "Room to Revit: build scanned room");
            tx.Start();

            report.Removed = RemovePrevious(doc);
            Level level = PickLevel(doc);
            double levelZ = level.Elevation;

            // ---- Walls ----
            ElementId wallTypeId = DefaultType(doc, ElementTypeGroup.WallType, typeof(WallType));
            var wallType = doc.GetElement(wallTypeId) as WallType;
            double defaultHalfM = wallType != null ? wallType.Width / FeetPerMetre / 2 : 0.1;
            double Half(PlannedWall w) => w.Thickness > 0 ? w.Thickness / 2 : defaultHalfM;

            // Interior face -> wall centreline (push half the wall thickness outwards), then re-join corners.
            var centre = plan.Walls.Select(w => new PlannedWall
            {
                Id = w.Id,
                Start = w.Start - w.Inward * Half(w),
                End = w.End - w.Inward * Half(w),
                Inward = w.Inward,
                BaseZ = w.BaseZ,
                Height = w.Height,
                Thickness = w.Thickness,
            }).ToList();
            double maxHalf = centre.Count > 0 ? centre.Max(w => Half(w)) : defaultHalfM;
            RoomGeometry.CleanCorners(centre, RoomGeometry.CornerSearch + maxHalf * 2);

            var walls = new Dictionary<string, Wall>();
            var wallLines = new Dictionary<string, PlannedWall>();
            foreach (var w in centre)
            {
                try
                {
                    // Revit puts a wall's exterior side on the LEFT of its drawing direction.
                    // Draw each wall so that left points away from the room (no Flip needed,
                    // which would fail before Revit has generated the wall's geometry).
                    V2 a = w.Start, b = w.End;
                    V2 dir = (b - a).Normalized();
                    V2 left = new V2(-dir.Y, dir.X);
                    if (left.Dot(w.Inward) > 0) { var t = a; a = b; b = t; }
                    var line = Line.CreateBound(Xyz(a, levelZ), Xyz(b, levelZ));
                    double height = Ft(Math.Max(w.Height, plan.CeilingHeight > 0.5 ? plan.CeilingHeight : 0.5));
                    ElementId typeId = w.Thickness > 0 ? WallTypeFor(doc, wallType, w.Thickness, report) ?? wallTypeId : wallTypeId;
                    var wall = Wall.Create(doc, line, typeId, level.Id, height, Ft(w.BaseZ), false, false);
                    Mark(wall);
                    walls[w.Id] = wall;
                    wallLines[w.Id] = w;
                    report.Walls++;
                }
                catch (Exception e)
                {
                    report.Notes.Add($"Wall {w.Id} skipped: {e.Message}");
                }
            }

            // ---- Floor and ceiling ----
            var loop = MakeLoop(plan.FloorOutline, levelZ, report);
            if (loop != null)
            {
                try
                {
                    var floor = Floor.Create(doc, new List<CurveLoop> { loop },
                        DefaultType(doc, ElementTypeGroup.FloorType, typeof(FloorType)), level.Id);
                    Mark(floor);
                    report.Floors++;
                }
                catch (Exception e) { report.Notes.Add("Floor skipped: " + e.Message); }

                if (plan.CeilingHeight > 0.5)
                {
                    try
                    {
                        var ceiling = Ceiling.Create(doc, new List<CurveLoop> { loop },
                            DefaultType(doc, ElementTypeGroup.CeilingType, typeof(CeilingType)), level.Id);
                        ceiling.get_Parameter(BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM)?.Set(Ft(plan.CeilingHeight));
                        Mark(ceiling);
                        report.Ceilings++;
                    }
                    catch (Exception e) { report.Notes.Add("Ceiling skipped: " + e.Message); }
                }
            }

            // ---- Raised / lowered floor parts, dropped / raised ceiling parts ----
            foreach (var lv in plan.Levels)
            {
                var lvLoop = MakeLoop(lv.Outline, levelZ, report);
                if (lvLoop == null) continue;
                try
                {
                    if (lv.IsCeiling)
                    {
                        var c = Ceiling.Create(doc, new List<CurveLoop> { lvLoop },
                            DefaultType(doc, ElementTypeGroup.CeilingType, typeof(CeilingType)), level.Id);
                        c.get_Parameter(BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM)?.Set(Ft(lv.Z));
                        Mark(c);
                        report.Ceilings++;
                    }
                    else
                    {
                        var f = Floor.Create(doc, new List<CurveLoop> { lvLoop },
                            DefaultType(doc, ElementTypeGroup.FloorType, typeof(FloorType)), level.Id);
                        f.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)?.Set(Ft(lv.Z));
                        Mark(f);
                        report.Floors++;
                    }
                }
                catch (Exception e) { report.Notes.Add((lv.IsCeiling ? "Ceiling" : "Floor") + " part skipped: " + e.Message); }
            }

            // ---- Doors and windows ----
            doc.Regenerate();
            foreach (var o in plan.Openings)
            {
                try { PlaceOpening(doc, o, walls, wallLines, level, report); }
                catch (Exception e) { report.Notes.Add($"{(o.IsDoor ? "Door" : "Window")} {o.Id} skipped: {e.Message}"); }
            }

            tx.Commit();
            if (cal != null && !cal.IsIdentity)
                report.Notes.Add($"Tape-measure correction applied: x{cal.ScaleXY:0.000} across, x{cal.ScaleZ:0.000} up.");
            return report;
        }

        // ---------- Doors / windows ----------

        private static void PlaceOpening(Document doc, PlannedOpening o, Dictionary<string, Wall> walls,
            Dictionary<string, PlannedWall> lines, Level level, BuildReport report)
        {
            // Host wall: the one the headset said, otherwise the nearest one.
            string hostId = !string.IsNullOrEmpty(o.WallId) && walls.ContainsKey(o.WallId) ? o.WallId : null;
            if (hostId == null)
            {
                double best = double.MaxValue;
                foreach (var kv in lines)
                {
                    var p = RoomGeometry.ClosestPointOnSegment(o.Center, kv.Value.Start, kv.Value.End, out _);
                    double d = p.DistanceTo(o.Center);
                    if (d < best) { best = d; hostId = kv.Key; }
                }
                if (hostId == null || best > 0.6) throw new InvalidOperationException("no wall close enough");
            }

            var host = walls[hostId];
            var hl = lines[hostId];
            V2 onWall = RoomGeometry.ClosestPointOnSegment(o.Center, hl.Start, hl.End, out _);

            var category = o.IsDoor ? BuiltInCategory.OST_Doors : BuiltInCategory.OST_Windows;
            var symbol = BestSymbol(doc, category, o.Width, o.Height, report);

            if (symbol == null)
            {
                // No family available: cut a plain rectangular hole so the opening is still there.
                V2 d = hl.Dir * (o.Width / 2);
                double zBottom = level.Elevation + Ft(o.IsDoor ? 0 : o.SillZ);
                doc.Create.NewOpening(host, Xyz(onWall - d, zBottom), Xyz(onWall + d, zBottom + Ft(o.Height)));
                report.PlainOpenings++;
                return;
            }

            if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
            double z = level.Elevation + Ft(o.IsDoor ? 0 : o.SillZ);
            var inst = doc.Create.NewFamilyInstance(Xyz(onWall, z), symbol, host, level, StructuralType.NonStructural);
            if (!o.IsDoor) inst.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM)?.Set(Ft(o.SillZ));
            Mark(inst);
            if (o.IsDoor) report.Doors++; else report.Windows++;
        }

        private static readonly Dictionary<BuiltInCategory, bool> TriedLoading = new Dictionary<BuiltInCategory, bool>();

        /// <summary>Picks the loaded door/window type whose width and height are closest to the scan.</summary>
        private static FamilySymbol BestSymbol(Document doc, BuiltInCategory cat, double widthM, double heightM, BuildReport report)
        {
            var symbols = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).OfCategory(cat)
                .Cast<FamilySymbol>().ToList();

            if (symbols.Count == 0 && !TriedLoading.ContainsKey(cat))
            {
                TriedLoading[cat] = true;
                if (TryLoadDefaultFamily(doc, cat, report))
                    symbols = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).OfCategory(cat)
                        .Cast<FamilySymbol>().ToList();
            }
            if (symbols.Count == 0) return null;

            FamilySymbol best = null; double bestScore = double.MaxValue;
            foreach (var s in symbols)
            {
                double? w = TypeSize(s, BuiltInParameter.DOOR_WIDTH, BuiltInParameter.WINDOW_WIDTH, BuiltInParameter.FAMILY_WIDTH_PARAM);
                double? h = TypeSize(s, BuiltInParameter.DOOR_HEIGHT, BuiltInParameter.WINDOW_HEIGHT, BuiltInParameter.FAMILY_HEIGHT_PARAM);
                double score = (w.HasValue ? Math.Abs(w.Value / FeetPerMetre - widthM) : 1.0)
                             + (h.HasValue ? Math.Abs(h.Value / FeetPerMetre - heightM) : 1.0);
                if (score < bestScore) { bestScore = score; best = s; }
            }
            return best;
        }

        private static double? TypeSize(FamilySymbol s, params BuiltInParameter[] candidates)
        {
            foreach (var bip in candidates)
            {
                var p = s.get_Parameter(bip);
                if (p != null && p.StorageType == StorageType.Double && p.AsDouble() > 0) return p.AsDouble();
            }
            return null;
        }

        private static bool TryLoadDefaultFamily(Document doc, BuiltInCategory cat, BuildReport report)
        {
            string[] names = cat == BuiltInCategory.OST_Doors
                ? new[] { "Single-Flush.rfa", "M_Single-Flush.rfa" }
                : new[] { "Fixed.rfa", "M_Fixed.rfa", "Window-Fixed.rfa" };

            var roots = new List<string>();
            try { roots.AddRange(doc.Application.GetLibraryPaths().Values); } catch { }
            roots.Add(@"C:\ProgramData\Autodesk\RVT 2027\Libraries");

            foreach (var root in roots.Where(Directory.Exists).Distinct())
            {
                foreach (var name in names)
                {
                    string found = null;
                    try { found = Directory.EnumerateFiles(root, name, SearchOption.AllDirectories).FirstOrDefault(); }
                    catch { }
                    if (found != null && doc.LoadFamily(found, out _))
                    {
                        report.Notes.Add($"Loaded {Path.GetFileName(found)} from the Revit library.");
                        return true;
                    }
                }
            }
            return false;
        }

        // ---------- Helpers ----------

        private static CurveLoop MakeLoop(List<V2> pts, double z, BuildReport report)
        {
            if (pts.Count < 3)
            {
                report.Notes.Add("No floor outline in the scan, so no floor or ceiling was made.");
                return null;
            }
            try
            {
                var loop = new CurveLoop();
                for (int i = 0; i < pts.Count; i++)
                    loop.Append(Line.CreateBound(Xyz(pts[i], z), Xyz(pts[(i + 1) % pts.Count], z)));
                return loop;
            }
            catch (Exception e)
            {
                report.Notes.Add("Floor outline could not be used: " + e.Message);
                return null;
            }
        }

        private static int RemovePrevious(Document doc)
        {
            var cats = new[]
            {
                BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows, BuiltInCategory.OST_Walls,
                BuiltInCategory.OST_Floors, BuiltInCategory.OST_Ceilings,
            };
            var ids = new List<ElementId>();
            foreach (var c in cats)
            {
                foreach (var e in new FilteredElementCollector(doc).OfCategory(c).WhereElementIsNotElementType())
                {
                    var p = e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                    if (p != null && p.AsString() == Marker) ids.Add(e.Id);
                }
            }
            if (ids.Count == 0) return 0;
            // Deleting a wall also deletes its doors and windows, so delete one by one and skip the gone ones.
            int removed = 0;
            foreach (var id in ids)
            {
                if (doc.GetElement(id) == null) { removed++; continue; }
                try { doc.Delete(id); removed++; } catch { }
            }
            return removed;
        }

        internal static void Mark(Element e) => e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(Marker);

        public static Level PickLevel(Document doc)
        {
            if (doc.ActiveView?.GenLevel is Level l) return l;
            var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
                .OrderBy(x => Math.Abs(x.Elevation)).ToList();
            if (levels.Count > 0) return levels[0];
            return Level.Create(doc, 0);
        }

        /// <summary>A wall type as thick as the headset said: "Room2Revit wall 15 cm", made once from the default type
        /// by changing its thickest layer. Null if the default type can't be changed (curtain or stacked walls).</summary>
        private static ElementId WallTypeFor(Document doc, WallType baseType, double thicknessM, BuildReport report)
        {
            if (baseType == null || baseType.Kind != WallKind.Basic) return null;
            double mm = Math.Round(thicknessM * 1000);
            string name = $"Room2Revit wall {mm / 10:0.#} cm";
            var existing = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().FirstOrDefault(t => t.Name == name);
            if (existing != null) return existing.Id;
            try
            {
                var t = (WallType)baseType.Duplicate(name);
                var cs = t.GetCompoundStructure();
                if (cs == null) return null;
                var layers = cs.GetLayers();
                int thickest = 0;
                for (int i = 1; i < layers.Count; i++) if (layers[i].Width > layers[thickest].Width) thickest = i;
                double others = 0;
                for (int i = 0; i < layers.Count; i++) if (i != thickest) others += layers[i].Width;
                double core = Ft(mm / 1000) - others;
                if (core < Ft(0.01)) { report.Notes.Add($"{name}: the default wall's other layers are too thick; used the default type."); return null; }
                cs.SetLayerWidth(thickest, core);
                t.SetCompoundStructure(cs);
                return t.Id;
            }
            catch (Exception e)
            {
                report.Notes.Add($"{name} could not be made ({e.Message}); used the default wall type.");
                return null;
            }
        }

        private static ElementId DefaultType(Document doc, ElementTypeGroup group, Type cls)
        {
            var id = doc.GetDefaultElementTypeId(group);
            if (id != null && id != ElementId.InvalidElementId) return id;
            var any = new FilteredElementCollector(doc).OfClass(cls).FirstElementId();
            if (any == null || any == ElementId.InvalidElementId)
                throw new InvalidOperationException($"This project has no {cls.Name}. Start from a Revit project template.");
            return any;
        }
    }
}
