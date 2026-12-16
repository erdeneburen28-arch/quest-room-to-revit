// The three ribbon buttons.
using System;
using System.Linq;
using System.Net.Sockets;
using System.Windows.Forms;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RoomToRevit
{
    [Transaction(TransactionMode.Manual)]
    public class LiveLinkCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            if (App.Link.IsRunning)
            {
                App.Link.Stop();
                TaskDialog.Show("Room to Revit", "Live Link stopped.");
                return Result.Succeeded;
            }
            try { App.Link.Start(); }
            catch (SocketException e)
            {
                TaskDialog.Show("Room to Revit", "Could not start Live Link:\n" + e.Message +
                    "\n\nIs another Revit window already running Live Link?");
                return Result.Failed;
            }
            string ips = string.Join(", ", LiveLink.LocalAddresses().Select(a => a.ip.ToString()));
            TaskDialog.Show("Room to Revit",
                "Live Link is on.\n\n" +
                $"PC name: {Environment.MachineName}\nPC address: {ips}\n\n" +
                "Put on the headset, open the Room to Revit app and press A.\n" +
                "If Windows asks about the firewall, allow Revit on Private networks.");
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class ImportFileCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var doc = data.Application.ActiveUIDocument?.Document;
            if (doc == null || doc.IsFamilyDocument) { message = "Open a Revit project first."; return Result.Failed; }

            using var dlg = new OpenFileDialog
            {
                Title = "Choose a room scan from the headset",
                Filter = "Room scan (*.r2rscan;*.json)|*.r2rscan;*.json",
            };
            if (dlg.ShowDialog() != DialogResult.OK) return Result.Cancelled;

            try
            {
                var room = RoomMessage.Load(dlg.FileName);
                room.RawMessage = null; // already a file, no need to save another copy
                room.Scan?.PrepareMeshes();
                App.LastRoom = room;
                var report = App.BuildAll(doc, room);
                TaskDialog.Show("Room to Revit", report.ToString());
                return Result.Succeeded;
            }
            catch (Exception e)
            {
                message = "Could not import the scan: " + e.Message;
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public class CalibrateCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var doc = data.Application.ActiveUIDocument?.Document;
            if (doc == null || doc.IsFamilyDocument) { message = "Open a Revit project first."; return Result.Failed; }
            if (App.LastRoom == null)
            {
                TaskDialog.Show("Room to Revit", "Send or import a scan first, then measure.");
                return Result.Cancelled;
            }

            // Show lengths WITHOUT the current correction, so the user always compares against the raw scan.
            var raw = RoomGeometry.Plan(App.LastRoom, new Calibration());
            using var form = new CalibrateForm(raw, App.Calibration);
            if (form.ShowDialog() != DialogResult.OK) return Result.Cancelled;

            App.Calibration = form.Result;
            App.LastRoom.RawMessage = null; // the raw scan was saved when it arrived
            var report = App.BuildAll(doc, App.LastRoom);
            TaskDialog.Show("Room to Revit", report.ToString());
            return Result.Succeeded;
        }
    }
}
