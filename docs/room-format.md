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
| `walls[]` | `id`, `start`/`end` (bottom edge of the **interior** face), `normal` (points into the room), `baseZ`, `height`, `thickness` (optional, metres; 0 = Revit's default wall type) |
| `openings[]` | `id`, `kind` (`door`/`window`), `wallId` (host wall, may be empty), `center {x,y,z}`, `width`, `height` |

| `mode` | `model` (Revit builds walls, doors, windows, furniture) or `pointcloud` (Revit only adds the scan layers and leaves the model alone). Missing = build everything that came |
| `furniture[]` | `id`, `kind` (`desk`, `table`, `chair`, `sofa`, `storage`, `bed`, `screen`, `lamp`, `plant`, `other`), `center {x,y,z}` (middle of the bottom face), `width`, `depth`, `height`, `angle` (degrees, direction of the width side, counter-clockwise from +x) |
| `scanPoints` | Number of walk-around scan points that follow (0 if none) |
| `keyframes` | Number of camera photos that follow the points (0 if none) |

## Walk-around scan points (milestone 3)

After the JSON object comes a newline, then `scanPoints` records of 28 bytes each
(little-endian): `float x, y, z` (metres, same axes as above), `float nx, ny, nz`
(surface normal, pointing towards where the headset looked from), then bytes
`r, g, b, hits` (colour, and how many samples were merged into the point, max 255).
Points are pre-merged on the headset into 1.5 cm cells.

## Camera photos (photo texture)

After the points come `keyframes` photos. Each is: 12 floats `O, A, B, C` (same axes as
the points; the pixel at `(u, v)`, 0..1 with `v = 0` at the bottom of the photo, looks from
`O` along `A + u*B + v*C`), `int width, height`, a 16 x 12 RGB thumbnail (row 0 = bottom,
used to check which way up the JPEG is), `int jpegLength`, then the JPEG bytes.
The PC lays these photos onto the mesh (see `Texturer.cs`).

Files saved on the headset are exactly this message: `.json` without points,
`.r2rscan` with points. Revit's **Import Scan File** opens both.

## Files the Revit add-in writes

In `Room2Revit scans` next to the saved Revit project (or in Documents):
`r2r_scan_*.r2rscan` (raw), `*_textured.obj` + `.mtl` + `*_texture.jpg` (mesh with the
real photo texture, Y up), `*_mesh.obj` (coloured mesh, Y up), `*_mesh.ply` (Z up),
`*_points.ply` (points with colours and normals) and `*.r2rpc` (the point cloud Revit
links to; keep it next to the project).

## Network

- The Revit add-in announces itself every 2 s by UDP broadcast on port **47801**:
  `ROOM2REVIT|<PC name>|47800`.
- The headset sends the JSON on one line, ending in `\n`, over TCP port **47800**.
- Revit replies `OK ...` or `ERR <reason>`.

Example: `samples/sample-room.json`.

## measurements (optional)

Array of measurements from the headset's Measure mode, Revit axes, metres from the floor:

- `kind`: `"length"`, `"area"` or `"volume"`
- `points`: length = 2 ends; area / volume = the base corners in order
- `up`: volume only, unit vector of the height direction
- `height`: volume only, height along `up` (may be negative)
- `label`: the value as shown in the headset

Revit draws lengths as model lines (line style "Room2Revit measure"), areas as outline + a see-through
yellowish hatched face, volumes as a see-through bluish hatched solid (Generic Models named with the value).

## levelAreas (optional)

Raised or lowered parts of the floor and dropped or raised parts of the ceiling (Tap walls > Levels):

- `kind`: `floor` or `ceiling`
- `points`: outline `{x,y}`, at least 3
- `z`: height of that part above the scanned floor (metres)

Revit makes an extra floor with that height offset, or an extra ceiling at that height.
