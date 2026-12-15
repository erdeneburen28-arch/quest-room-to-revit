# Quest Room to Revit

Scan a room with a **Meta Quest 3S** and get a **Revit 2027** model with real walls, floor,
ceiling, doors and windows. Everything stays on your own Wi-Fi. No internet, no cloud.

**Status: milestone 1 (room box to Revit).** Not yet tested on a real headset.

## How it works

1. On the headset, run Meta's **Space Setup** once for the room (headset Settings > Physical space).
2. The **Quest app** reads that room: walls, floor, ceiling, door and window frames.
3. Press **A**. The room is sent over Wi-Fi to your PC.
4. The **Revit add-in** builds native Revit elements using Revit's built-in families,
   picking the door/window type closest to the scanned size.
5. Use **Tape Measure** in Revit to type a few real lengths. The model snaps to them.

## What is in this repository

| Folder | What it is |
| --- | --- |
| `quest/Assets/RoomToRevit/` | Scripts for the Unity headset app |
| `revit/RoomToRevit/` | The Revit 2027 add-in (C#, .NET 10) |
| `samples/sample-room.json` | A hand-made 4 m x 3 m room, to test Revit without the headset |
| `docs/setup-guide.md` | Step-by-step setup in plain language |
| `docs/room-format.md` | The file format the headset sends |

## Roadmap

1. **Room box to Revit** (this milestone) + tape-measure snapping
2. Furniture, automatic family types, manual pick when unsure
3. Live point cloud and textured mesh layers
4. On-device recognition for unlabeled objects
5. PC texture refinement
6. Optional: Gaussian splat layer

Full plan: https://claude.ai/artifact/E8Ad7dEYUim8T9APNJRkVB
