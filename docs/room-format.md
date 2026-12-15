# Room file format (`room2revit/1`)

The headset sends one JSON message per scan, and also saves it as
`room_YYYYMMDD_HHMMSS.json` on the headset (`Android/data/<app>/files/scans/`).

- Units: **metres**.
- Axes are **Revit's**: `x`, `y` horizontal, `z` up. The headset converts from Unity
  (Unity x -> x, Unity z -> y, Unity y -> z), which also switches left-handed to right-handed.
- `z = 0` is the scanned floor.

| Field | Meaning |
| --- | --- |
| `ceilingHeight` | Floor to ceiling |
| `floorOutline[]` | Floor polygon, `{x, y}` points in order |
| `walls[]` | `id`, `start`/`end` (bottom edge of the **interior** face), `normal` (points into the room), `baseZ`, `height` |
| `openings[]` | `id`, `kind` (`door`/`window`), `wallId` (host wall, may be empty), `center {x,y,z}`, `width`, `height` |

## Network

- The Revit add-in announces itself every 2 s by UDP broadcast on port **47801**:
  `ROOM2REVIT|<PC name>|47800`.
- The headset sends the JSON on one line, ending in `\n`, over TCP port **47800**.
- Revit replies `OK ...` or `ERR <reason>`.

Example: `samples/sample-room.json`.
