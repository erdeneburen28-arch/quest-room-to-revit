// Lets Revit display our own point cloud files (*.r2rpc) natively, without Autodesk ReCap.
//
// File layout (.r2rpc): "R2RPC1" (6 bytes ASCII), int32 count, then count x
// { float32 x, y, z (feet, Revit internal units); int32 colour (R | G<<8 | B<<16) }.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.PointClouds;

namespace RoomToRevit
{
    public class ScanPointCloudEngine : IPointCloudEngine
    {
        public const string Identifier = "r2rpc";
        public const string Magic = "R2RPC1";

        public IPointCloudAccess CreatePointCloudAccess(string identifier) => new ScanPointCloudAccess(identifier);
        public void Free() { }

        public static void Write(string path, IList<CloudPoint> points)
        {
            using var w = new BinaryWriter(File.Create(path));
            w.Write(System.Text.Encoding.ASCII.GetBytes(Magic));
            w.Write(points.Count);
            foreach (var p in points) { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); w.Write(p.Color); }
        }

        /// <summary>Packs a colour the way GetColorEncoding (ABGR) tells Revit to read it.</summary>
        public static int PackColor(byte r, byte g, byte b) => r | (g << 8) | (b << 16);
    }

    public class ScanPointCloudAccess : IPointCloudAccess
    {

        private readonly string _name;
        private readonly CloudPoint[] _points;            // sorted by chunk
        private readonly List<(int start, int count, XYZ min, XYZ max)> _chunks = new List<(int, int, XYZ, XYZ)>();
        private readonly Outline _extent;

        public ScanPointCloudAccess(string path)
        {
            _name = Path.GetFileNameWithoutExtension(path);
            using var r = new BinaryReader(File.OpenRead(path));
            var magic = new string(r.ReadChars(6));
            if (magic != ScanPointCloudEngine.Magic) throw new InvalidDataException("Not a Room to Revit point cloud.");
            int n = r.ReadInt32();
            var pts = new CloudPoint[n];
            for (int i = 0; i < n; i++)
                pts[i] = new CloudPoint(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadInt32());

            // Group points into chunks so Revit can skip whole chunks outside the view.
            float cs = 3.0f; // 3 ft chunks
            var groups = pts.GroupBy(p => ((int)Math.Floor(p.X / cs), (int)Math.Floor(p.Y / cs), (int)Math.Floor(p.Z / cs))).ToList();
            _points = new CloudPoint[n];
            int o = 0;
            double gx0 = double.MaxValue, gy0 = double.MaxValue, gz0 = double.MaxValue, gx1 = double.MinValue, gy1 = double.MinValue, gz1 = double.MinValue;
            foreach (var g in groups)
            {
                int start = o;
                double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
                foreach (var p in g)
                {
                    _points[o++] = p;
                    x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y); z0 = Math.Min(z0, p.Z);
                    x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y); z1 = Math.Max(z1, p.Z);
                }
                _chunks.Add((start, o - start, new XYZ(x0, y0, z0), new XYZ(x1, y1, z1)));
                gx0 = Math.Min(gx0, x0); gy0 = Math.Min(gy0, y0); gz0 = Math.Min(gz0, z0);
                gx1 = Math.Max(gx1, x1); gy1 = Math.Max(gy1, y1); gz1 = Math.Max(gz1, z1);
            }
            _extent = n == 0 ? new Outline(XYZ.Zero, new XYZ(1, 1, 1)) : new Outline(new XYZ(gx0, gy0, gz0), new XYZ(gx1, gy1, gz1));
        }

        public string GetName() => _name;
        public PointCloudColorEncoding GetColorEncoding() => PointCloudColorEncoding.ABGR;
        public Outline GetExtent() => _extent;
        public XYZ GetOffset() => XYZ.Zero;
        public double GetUnitsToFeetConversionFactor() => 1.0;
        public void Free() { }

        public IPointSetIterator CreatePointSetIterator(PointCloudFilter filter, ElementId viewId) => new Iterator(this, filter);
        public IPointSetIterator CreatePointSetIterator(PointCloudFilter filter, double density, ElementId viewId) => new Iterator(this, filter);

        public int ReadPoints(PointCloudFilter filter, ElementId viewId, IntPtr buffer, int maxPoints)
        {
            var it = new Iterator(this, filter);
            return it.ReadPoints(buffer, maxPoints);
        }

        private class Iterator : IPointSetIterator
        {
            private readonly ScanPointCloudAccess _a;
            private readonly PointCloudFilter _filter;
            private int _chunk, _inChunk, _chunkTest = int.MinValue;

            public Iterator(ScanPointCloudAccess a, PointCloudFilter f) { _a = a; _filter = f; }

            public unsafe int ReadPoints(IntPtr buffer, int bufferSize)
            {
                var dst = (CloudPoint*)buffer.ToPointer();
                int n = 0;
                while (n < bufferSize && _chunk < _a._chunks.Count)
                {
                    var c = _a._chunks[_chunk];
                    if (_chunkTest == int.MinValue)
                    {
                        _chunkTest = _filter == null ? 1 : _filter.TestCell(c.min, c.max);
                        if (_chunkTest == 0) _filter.PrepareForCell(c.min, c.max, c.count);
                    }
                    if (_chunkTest < 0) { NextChunk(); continue; }

                    while (n < bufferSize && _inChunk < c.count)
                    {
                        var p = _a._points[c.start + _inChunk++];
                        if (_chunkTest == 1 || _filter.TestPoint(p)) dst[n++] = p;
                    }
                    if (_inChunk >= c.count) NextChunk();
                }
                return n;
            }

            private void NextChunk() { _chunk++; _inChunk = 0; _chunkTest = int.MinValue; }
            public void Free() { }
        }
    }
}
