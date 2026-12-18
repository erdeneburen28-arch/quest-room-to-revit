// Revit entry point: adds the "Room to Revit" ribbon tab and wires the live link to Revit.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.UI;

namespace RoomToRevit
{
    public class App : IExternalApplication
    {
        public static LiveLink Link;
        public static ExternalEvent BuildEvent;
        public static RoomData LastRoom;
        public static Calibration Calibration = new Calibration();
        internal static readonly ConcurrentQueue<RoomData> Incoming = new ConcurrentQueue<RoomData>();

        public Result OnStartup(UIControlledApplication app)
        {
            const string tab = "Room to Revit";
            try { app.CreateRibbonTab(tab); } catch { /* tab already exists */ }
            var panel = app.CreateRibbonPanel(tab, "Quest scan");
            string dll = Assembly.GetExecutingAssembly().Location;

            panel.AddItem(new PushButtonData("R2R_Live", "Live\nLink", dll, typeof(LiveLinkCommand).FullName)
            { ToolTip = "Start or stop receiving rooms from the Quest app over Wi-Fi." });
            panel.AddItem(new PushButtonData("R2R_Import", "Import\nScan File", dll, typeof(ImportFileCommand).FullName)
            { ToolTip = "Build the model from a room_*.json file copied from the headset." });
            panel.AddItem(new PushButtonData("R2R_Calibrate", "Tape\nMeasure", dll, typeof(CalibrateCommand).FullName)
            { ToolTip = "Type in a few measured lengths and the model snaps to them." });

            // Lets Revit show our scan point clouds (*.r2rpc) without Autodesk ReCap.
            try
            {
                Autodesk.Revit.DB.PointClouds.PointCloudEngineRegistry.RegisterPointCloudEngine(
                    ScanPointCloudEngine.Identifier, new ScanPointCloudEngine(), true);
            }
            catch (Exception) { /* already registered */ }

            BuildEvent = ExternalEvent.Create(new LiveBuildHandler());
            Link = new LiveLink(room =>
            {
                // Runs on the network thread: do the slow meshing here, not on Revit's thread.
                try { room.Scan?.PrepareMeshes(); } catch (Exception) { }
                Incoming.Enqueue(room);
                BuildEvent.Raise();
            });
            return Result.Succeeded;
        }

        /// <summary>Builds the Revit model, then the scan layers (if the scan has points).</summary>
        public static BuildReport BuildAll(Autodesk.Revit.DB.Document doc, RoomData room)
        {
            var report = new BuildReport();
            if (!room.IsPointCloudOnly)
            {
                report = RoomBuilder.Build(doc, room, Calibration);
                FurnitureBuilder.Build(doc, room, Calibration, report);
            }
            if (room.Scan != null) ScanLayers.Build(doc, room, Calibration, report);
            MeasureBuilder.Build(doc, room, Calibration, report);
            return report;
        }

        public Result OnShutdown(UIControlledApplication app)
        {
            Link?.Stop();
            return Result.Succeeded;
        }
    }

    /// <summary>Runs on Revit's own thread when a room arrives from the headset.</summary>
    public class LiveBuildHandler : IExternalEventHandler
    {
        public string GetName() => "Room to Revit live build";

        public void Execute(UIApplication app)
        {
            RoomData room = null;
            while (App.Incoming.TryDequeue(out var r)) room = r; // only the newest scan matters
            if (room == null) return;
            App.LastRoom = room;

            var doc = app.ActiveUIDocument?.Document;
            if (doc == null || doc.IsFamilyDocument)
            {
                TaskDialog.Show("Room to Revit", "A scan arrived, but no Revit project is open. Open a project and send it again.");
                return;
            }
            try
            {
                var report = App.BuildAll(doc, room);
                if ((report.Walls == 0 && !room.IsPointCloudOnly) || room.Scan != null || report.Notes.Any(n => n.Contains("skipped")))
                    TaskDialog.Show("Room to Revit", report.ToString());
            }
            catch (Exception e)
            {
                TaskDialog.Show("Room to Revit", "Could not build the scanned room:\n" + e.Message);
            }
        }
    }
}
