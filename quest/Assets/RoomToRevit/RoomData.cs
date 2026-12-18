// Room data sent from the Quest to the Revit add-in.
// All values are in METRES, already in Revit's axes:
//   x = east, y = north (Unity's z), z = up (Unity's y), measured from the scanned floor.
// The matching C# classes live in revit/RoomToRevit/RoomData.cs. Keep the two in sync.
// Format description: docs/room-format.md
using System;

namespace RoomToRevit
{
    [Serializable]
    public class Pt2
    {
        public float x;
        public float y;
        public Pt2(float x, float y) { this.x = x; this.y = y; }
    }

    [Serializable]
    public class Pt3
    {
        public float x;
        public float y;
        public float z;
        public Pt3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
    }

    [Serializable]
    public class WallData
    {
        public string id;
        public Pt2 start;      // interior face, bottom-left as seen from inside the room
        public Pt2 end;        // interior face, bottom-right
        public Pt2 normal;     // horizontal unit vector pointing INTO the room
        public float baseZ;
        public float height;
        public bool suggested; // built automatically and not kept yet: stays on the headset
        public float thickness; // metres; 0 = Revit's default wall type
    }

    [Serializable]
    public class OpeningData
    {
        public string id;
        public string kind;    // "door" or "window"
        public string wallId;  // host wall, empty if unknown
        public Pt3 center;
        public float width;
        public float height;
        public bool suggested; // found automatically and not kept yet: stays on the headset
    }

    [Serializable]
    public class FurnitureData
    {
        public string id;
        public string kind;    // desk, table, chair, sofa, storage, bed, screen, lamp, plant, other
        public Pt3 center;     // centre of the bottom face
        public float width;    // along the angle direction
        public float depth;
        public float height;
        public float angle;    // degrees, direction of the width side, counter-clockwise from Revit +x
        public bool suggested; // found by the AI and not confirmed yet: stays on the headset, not sent to Revit
    }

    /// <summary>A raised or lowered part of the floor or ceiling (Tap walls > Levels).</summary>
    [Serializable]
    public class LevelAreaData
    {
        public string kind;    // "floor" or "ceiling"
        public Pt2[] points;   // outline, Revit x/y
        public float z;        // height of that part above the scanned floor
    }

    /// <summary>A measurement from Measure mode (Revit axes, metres): drawn in Revit as lines, a hatched area or a see-through solid.</summary>
    [Serializable]
    public class MeasureData
    {
        public string kind;    // "length", "area" or "volume"
        public Pt3[] points;   // length: 2 ends; area / volume: the corners of the base
        public Pt3 up;         // volume: which way the height goes (unit vector)
        public float height;   // volume: height along "up" (can be negative)
        public string label;   // the value as shown in the headset, e.g. "2.45 m"
    }

    [Serializable]
    public class RoomData
    {
        public string format = "room2revit/1";
        public string mode;    // "model" or "pointcloud": what Revit should build from this message
        public string units = "meters";
        public string capturedAt;
        public string device;
        public float ceilingHeight;
        public Pt2[] floorOutline;
        public WallData[] walls;
        public OpeningData[] openings;
        public FurnitureData[] furniture;
        // Number of scan points that follow the JSON line as binary data (see docs/room-format.md).
        public int scanPoints;
        public int keyframes; // camera photos after the scan points
        public float headsetFloorY; // headset only: floor height in the headset's own space (for loading a saved file back)
        public MeasureData[] measurements; // from Measure mode (may be empty)
        public LevelAreaData[] levelAreas; // stepped floor / ceiling parts (may be empty)
    }
}
