// Room data received from the Quest. Mirrors quest/Assets/RoomToRevit/RoomData.cs.
// Values are metres, in Revit axes (z up, measured from the scanned floor). See docs/room-format.md.
using System.IO;
using System.Text.Json;

namespace RoomToRevit
{
    public class Pt2 { public double x; public double y; }
    public class Pt3 { public double x; public double y; public double z; }

    public class WallData
    {
        public string id;
        public Pt2 start;
        public Pt2 end;
        public Pt2 normal;
        public double baseZ;
        public double height;
        /// <summary>Wall thickness chosen on the headset (Tap walls > Corners), metres; 0 = the default wall type.</summary>
        public double thickness;
    }

    /// <summary>A raised or lowered part of the floor or ceiling (Tap walls > Levels).</summary>
    public class LevelAreaData
    {
        public string kind;     // "floor" or "ceiling"
        public Pt2[] points;    // outline
        public double z;        // height of that part above the scanned floor
    }

    public class OpeningData
    {
        public string id;
        public string kind;
        public string wallId;
        public Pt3 center;
        public double width;
        public double height;
    }

    /// <summary>A piece of furniture: a box standing on the floor.</summary>
    public class FurnitureData
    {
        public string id;
        public string kind;     // desk, table, chair, sofa, storage, bed, screen, lamp, plant, toilet, sink, fridge, appliance, other
        public Pt3 center;      // centre of the bottom face
        public double width;    // along the angle direction
        public double depth;
        public double height;
        public double angle;    // degrees, direction of the width side, counter-clockwise from +x
    }

    /// <summary>A measurement from the headset's Measure mode.</summary>
    public class MeasureData
    {
        public string kind;     // "length", "area" or "volume"
        public Pt3[] points;    // length: 2 ends; area / volume: base corners
        public Pt3 up;          // volume: height direction (unit)
        public double height;   // volume: height along up (may be negative)
        public string label;    // value as shown in the headset
    }

    public class RoomData
    {
        /// <summary>"model" = build walls, doors, windows, furniture; "pointcloud" = only the scan layers.
        /// Empty (older headset app) = build everything that came.</summary>
        public string mode;
        public string format;
        public string units;
        public string capturedAt;
        public string device;
        public double ceilingHeight;
        public Pt2[] floorOutline;
        public WallData[] walls;
        public OpeningData[] openings;
        public FurnitureData[] furniture;
        public int scanPoints;
        /// <summary>Number of camera photos sent after the scan points (for the photo texture).</summary>
        public int keyframes;
        /// <summary>Measurements from the headset (lines, hatched areas, see-through volumes).</summary>
        public MeasureData[] measurements;
        /// <summary>Raised / lowered floor parts and dropped / raised ceiling parts.</summary>
        public LevelAreaData[] levelAreas;

        /// <summary>Walk-around scan points, if the message carried any. Not part of the JSON.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public ScanCloud Scan;

        /// <summary>The message exactly as received, so it can be saved as a .r2rscan file.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public byte[] RawMessage;

        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            IncludeFields = true,
            PropertyNameCaseInsensitive = true,
        };

        public static RoomData Parse(string json)
        {
            var room = JsonSerializer.Deserialize<RoomData>(json, Options);
            if (room == null) throw new InvalidDataException("Empty room file.");
            if (room.format == null || !room.format.StartsWith("room2revit/"))
                throw new InvalidDataException("This is not a room scan file.");
            room.floorOutline ??= new Pt2[0];
            room.walls ??= new WallData[0];
            room.openings ??= new OpeningData[0];
            room.furniture ??= new FurnitureData[0];
            room.measurements ??= new MeasureData[0];
            return room;
        }

        public bool IsPointCloudOnly => mode == "pointcloud";

        public static RoomData Load(string path) => Parse(File.ReadAllText(path));
    }
}
