// Revit entry point: adds the "Room to Revit" ribbon tab and wires the live link to Revit.
using System;
using System.Collections.Concurrent;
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

            BuildEvent = ExternalEvent.Create(new LiveBuildHandler());
            Link = new LiveLink(room =>
            {
                Incoming.Enqueue(room);
                BuildEvent.Raise();
            });
            return Result.Succeeded;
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
                var report = RoomBuilder.Build(doc, room, App.Calibration);
                if (report.Notes.Count > 0 && report.Walls == 0)
                    TaskDialog.Show("Room to Revit", report.ToString());
            }
            catch (Exception e)
            {
                TaskDialog.Show("Room to Revit", "Could not build the scanned room:\n" + e.Message);
            }
        }
    }
}
