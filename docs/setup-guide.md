# Setup guide (plain language)

You don't need to write any code. You will copy files, click menus, and press build buttons.
Menu names can be slightly different in your version. If something doesn't match, take a
screenshot and ask.

Do **Part A first**: it tests Revit with a sample room, without the headset.

---

## Part A: Revit add-in (about 15 minutes)

1. On GitHub, open this repository, click the green **Code** button, then **Download ZIP**.
   Unzip it, for example to `Documents\quest-room-to-revit`.
2. Close Revit.
3. Open **Visual Studio 2026**. Choose **Open a project or solution** and pick
   `revit\RoomToRevit\RoomToRevit.csproj`.
4. At the top, choose **Release**, then menu **Build > Build Solution**.
   When the bottom bar says *Build succeeded*, the add-in is installed for Revit 2027 automatically.
5. Start **Revit 2027** and open a new project from a normal template (Architectural).
   Revit asks about an unsigned add-in called *Room to Revit*: choose **Always Load**.
6. A new ribbon tab **Room to Revit** appears. Click **Import Scan File** and choose
   `samples\sample-room.json`.
7. You should get a 4 m x 3 m room with one door and one window, plus a floor and ceiling.
   Open a 3D view to see it.

If step 4 fails, copy the red error text and send it.

---

## Part B: Headset app in Unity (about 45 minutes the first time)

### B1. Create the project
1. **Unity Hub > New project**, template **Universal 3D**, name `RoomToRevitQuest`.
2. In Unity: **File > Build Profiles**, pick **Meta Quest** (or **Android**), click **Switch Platform**.

### B2. Add Meta's tools
1. In your web browser, open the Unity Asset Store and add **Meta XR Core SDK** and
   **Meta MR Utility Kit** to your assets (both free).
2. In Unity: **Window > Package Manager > My Assets**, install both.
3. Menu **Meta > Tools > Project Setup Tool**. Click **Fix All**, then **Apply All**. Repeat until it shows no red items.

### B3. Build the scene
1. Menu **Meta > Tools > Building Blocks**. Drag these into the scene: **Camera Rig**,
   **Passthrough**, **MR Utility Kit**.
2. If there is still an old **Main Camera** in the Hierarchy, delete it.
3. Copy the folder `quest\Assets\RoomToRevit` from the ZIP into your Unity project's `Assets` folder.
4. **GameObject > Create Empty**, name it `Room To Revit`. In the Inspector, **Add Component > Room Scan Sender**.
5. **Edit > Project Settings > Player > Android tab > Other Settings**: set **Internet Access** to **Require**.

### B4. Put it on the headset
1. Headset on USB, Developer Mode on. Put the headset on once and **Allow USB debugging**.
2. **File > Build Profiles > Build And Run**. Save the file anywhere.
3. On the headset, if the room isn't set up: **Settings > Physical space > Space setup**.
   Mark the walls, door and windows.

---

## Part C: First real scan

1. PC and headset on the **same Wi-Fi**.
2. In Revit, open a project and click **Live Link**. If Windows asks about the firewall,
   allow Revit on **Private networks**.
3. On the headset, open **RoomToRevitQuest**. The text in front of you should show your PC's name.
4. A dark floating menu appears in front of you. Point at it with the controller and pull the
   **trigger** to press a button (or tap it with your index fingertip). Buttons are **icons**:
   point at one for a second and its name shows.
   - **Move it**: hold the **grip** anywhere on it (or the trigger on the top bar) and move.
     **Resize**: the round button bottom right, hold the trigger and drag.
     The **≡ menu button** on the left controller brings it in front of you or hides it.
   - **Pin** (round button bottom left) switches how the menu stays, the icon changes each time:
     **Fixed in room** -> **Follows me** (same height and distance as you walk) ->
     **Handheld** (it sits above your left hand or left controller, like a palm menu).
   - **Files** (top right): **Link to Revit** (choose the current room or a file saved on the
     headset; Revit's Live Link builds it), **Save on headset** (type a name on the keyboard;
     saves the model, dots and photos), **Export as Revit** (type a name; makes a `.r2rscan` for
     Revit's **Import Scan File**, plus OBJ mesh and PLY dots, in the exports folder),
     **Open files** (choose a saved file to load back) and **Quit app** (asks first). What
     happened shows at the bottom of the Files menu.
   - **Handheld** menu: hold the **grip** on it (or drag the round resize button) to make it
     bigger or smaller; its size is kept separately from the room menu's.
   - **Mode row**: Point cloud, Mesh, 3D modeling, Measure. The **eye** under each mode shows or
     hides that layer. Anything that deletes a lot asks **Are you sure?** first.
   - Small **tags above the controller buttons** show what A, B and X do in each mode.
   - **Point cloud**: **Auto scan** (or **Y**) captures everything you look at. **Ray gun**
     turns the scanner gun on: a square on the room (green = can measure there, red = can't).
     **A = Spray**, **B = Delete** (the square turns red and erases the dots inside it). Hold
     the **trigger** to fire. Right stick left/right = square size, flick forward/back = density
     (30 cm ... 5 mm). **Delete all points** removes every dot and photo (asks first). The
     density button and the dot-size slider are below. Scan from about 1 to 3 m away.
   - **Mesh**: mesh is never made by itself, only with these buttons:
     **Spray mesh**: the same gun (square, density, distance, size), but holding the trigger
     lays mesh on the dots under the square right away, and a camera photo is taken and pasted
     on. No new dots are added.
     **Point cloud spray meshing**: the gun adds dots and meshes them as they come.
     **Generate from all points**: meshes every dot. **Clear all mesh** removes the mesh (the
     dots stay; asks first).
   - **3D modeling** (this sends the Revit model):
     BUILD: **Walls from point cloud** finds floor, ceiling, walls, doors and windows in the
     dots you already scanned (it never starts scanning) and shows them as grey guesses.
     **Tap walls**: tap the floor, the ceiling (or Next for 2.7 m), each wall in turn going round
     the room, then Next closes the room; then doors and windows corner to corner.
     **AI furniture scan** opens the **AI scan** sub-tab (top right: **Edit | AI scan**). It keeps
     looking while the sub-tab is open (**Scanning** pauses / restarts it). Furniture it has seen a
     few times appears as a glowing guess with its name and size, snapped to the scanned dots.
     Point the laser at anything (guess, wall, door, window, furniture): **A = Keep**, **B = Delete**. Link to Revit and Export send every guess you haven't deleted (they count as kept). **Keep all guesses** /
     **Delete all guesses** do them all; FOUND lists what it found. Doors, windows, sockets,
     switches, radiators etc. only get a blue label (not sent to Revit). The AI knows 103 types
     (see training/README.md). **Start over** empties the room (asks first).
     TOOLS: **Select (A)**: trigger selects an element, hold **grip** to move it (twist to turn),
     stick resizes. **Edit shape (B)**: point at a corner, edge or face and drag with the
     trigger (push/pull, stretch, turn, with snapping). **Y** undoes the last shape change.
     SELECTED: **Keep** (a grey guess becomes real; with nothing selected: Keep all),
     **Change type**, **Copy**, **Delete**. Only kept (coloured) elements go to Revit.
   - **Measure**: TYPE: **Length** (two points), **Area** (tap the corners, then the first corner
     again to close: m²), **Volume** (an area, then tap the top, e.g. the ceiling: m³).
     **A = Measuring**, **B = Editing** (select, drag a corner dot, Delete / Clear all; the list on
     the menu selects too). **Units**: m, cm, mm, ft-in. **X = screenshot**: a camera photo with
     the measurements drawn on, saved on the headset in the exports folder (copy it to the PC
     over USB with the other exported files).
   - **X on the left controller = screenshot, in every mode** (with a shutter sound): a camera photo of the
     room with what you see drawn on (dots, mesh, model or measurements), saved in the exports folder.
   - **3D modeling > Draw box**: tap the corners of an object's base, tap the first corner again, then tap
     its top (like Measure > Volume). It becomes a box object: Change type gives it a Revit type.
   - The first scan asks for camera access: allow it.
   - **Bare hands** work too: point with your hand, pinch thumb + index to press / fire, pinch
     thumb + middle finger to grab. Touch the menu with your fingertip.
   - If the PC is never found, type the PC address shown in Revit into **Pc Address** on the
     `Room To Revit` object in Unity, and build again.
5. Measure 2 or 3 walls with a tape, corner to corner, plus the ceiling height. In Revit
   click **Tape Measure**, type them in millimetres, and click **Apply**.
6. Compare the model with your tape. Note the biggest difference: that is the accuracy result.

Each new scan replaces the previous scan's elements. Elements you drew yourself are never touched.
