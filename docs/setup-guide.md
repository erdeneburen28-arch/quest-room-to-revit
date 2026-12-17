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
4. A dark floating menu follows your head. Point at it with the controller and pull the
   **trigger** to press a button. To move it, point at the small bar on top, hold the trigger
   and drag; it stays at that spot in your view. The **≡ menu button** on the left controller
   hides or shows it.
   At the top, pick a mode:
   - Menu buttons are **icons**: point at one for a second and its name shows above it.
   - **3D modeling** (this sends the Revit model): walls, doors, windows and furniture, built
     by the app itself (Meta's room setup is not used). The ROOM row has three ways to build:
     - **Tap walls**: point and pull the trigger at the floor, then the ceiling (or Next to
       use 2.7 m), then each wall in turn going round the room (anywhere on the wall: it
       measures the real surface). **Next** closes the room; corners are worked out where
       walls meet. Then doors and windows: pick **Door** or **Window**, point at one corner,
       then the opposite corner. **Undo** removes the last tap. **Finish** when done.
     - **Auto from scan, then fix**: after scanning dots in Point cloud mode, it finds the
       floor, ceiling, walls, doors and windows in them and shows them as grey guesses.
     - **Fully automatic**: press it and walk round looking at every wall, floor to ceiling,
       and the furniture. It scans dots and runs the AI scan at the same time. **Finish**
       builds the room, keeps everything and sends it to Revit.
     **Start over** empties the room.
     **Object edit** (last button in the ROOM row) reshapes elements right on their boxes, like
     in VR modelling apps: point at a corner and a node appears (bigger after half a second),
     at an edge and it lights up, at a face and it lights up. Hold the **trigger** and move:
     a face is pushed or pulled (it snaps to other elements' faces within 3 cm), a corner or
     level edge stretches the box, an upright edge turns furniture (snaps to right angles).
     Pushing a wall's face moves the wall; joined walls and its doors/windows follow. Sizes
     are in whole centimetres and show next to the laser. **Y** (or the undo icon) undoes the
     last change. **Grip** still moves a whole element.
     Fix the model with the controller: **trigger** on an element selects it, **hold grip**
     to grab and move it (twist your wrist to turn furniture; stick up/down pushes it away or
     pulls it closer), the **stick** resizes the selected element. The EDIT buttons change
     its type (door/window, desk/table/chair...), make it lower or taller, turn it 90°, or
     delete it.
     **Send to Revit** sends only the model: walls, doors, windows, furniture.
   - **Point cloud**: the right controller is a **scanner gun**. It shows a square on the
     room (green = can measure there, red = can't). Hold the **trigger** and only what is
     inside the square is captured. Right stick left/right makes the square smaller/bigger;
     flick it forward/back for more/fewer points (30, 20, 15, 10, 5, 3, 2, 1.5, 1 cm, 5 mm).
     **Delete gun**: click the right stick (or press **Gun: Spray / Gun: Delete** in the menu)
     and the square turns pink; hold the trigger to erase the dots inside it. The gun makes a
     spray-paint sound while you hold the trigger (lower when deleting).
     Turn **Scanner gun** off in the menu to use **Start scan** instead, which captures
     everything you look at. Scan from about 1 to 3 m away. Coloured dots show what is captured, and sharp
     camera photos are kept for the texture. **Send to Revit** sends only the dots and photos:
     Revit adds the point cloud and mesh and saves a photo-textured OBJ, without touching
     the model.
   - The first scan asks for camera access: allow it.
   - **Measure**: a tape measure. In **Measuring**, point at a spot and pull the trigger for
     the first point, then again for the second: the distance shows on the line (ends snap to
     earlier measurements). In **Editing**, point at a line or end dot and pull the trigger to
     select it; hold on an end dot and drag to move it; **Delete** / **Clear all**.
     **Units** switches m, cm, mm, ft-in. The **Measure** layer button shows or hides them.
   - **AI scan** (button at the top of the menu): press it and look slowly round the room for
     20 seconds (press again to finish early). An AI on the headset (offline) recognises
     chairs, sofas, beds, tables, TVs, plants, toilets, sinks, fridges and ovens and places a
     box of the right kind and size for each; Revit uses a matching family. Each find shows
     as a **grey box**: a guess. Select it
     and press **Keep** to make it real furniture (purple), or **Delete** to drop it (the AI
     won't suggest it there again). **Keep all** keeps every guess at once. Only kept
     (coloured) elements are sent to Revit; the automatic room builder's walls, doors and
     windows work the same way.
   - **Bare hands** work too (put the controllers down): point with your hand, pinch thumb +
     index to press / select / capture, pinch thumb + middle finger to grab and move. Hands
     have no stick, so use the menu for density. Use the menu like Quest's own: bring your
     index fingertip to it and **tap** buttons, or slide along a slider. **Pinch** next to the
     menu (not on a button) to grab it and move it with your hand.
   - Next to the controller the scanner gun shows **density, distance and spray size**.
   - Buttons still work: **A** send, **B** save on headset, **X** start/pause scan.
   - If the PC is never found, type the PC address shown in Revit into **Pc Address** on the
     `Room To Revit` object in Unity, and build again.
5. Measure 2 or 3 walls with a tape, corner to corner, plus the ceiling height. In Revit
   click **Tape Measure**, type them in millimetres, and click **Apply**.
6. Compare the model with your tape. Note the biggest difference: that is the accuracy result.

Each new scan replaces the previous scan's elements. Elements you drew yourself are never touched.
