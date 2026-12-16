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
   **trigger** to press a button. The **≡ menu button** on the left controller brings the menu
   back in front of you (or hides it). Buttons: Start/Pause scan, Clear scan, Reload room,
   **Send to Revit**, Save on headset, Export files, and three layer switches:
   **Revit model** (blue walls, orange doors, cyan windows), **Mesh**, **Point cloud**.
   Press **Send to Revit** (or **A**). The room appears in Revit.
   - **B** saves a copy on the headset only. **Y** reloads the room after a new Space Setup.
   - **X** starts or pauses the walk-around scan. Look slowly at every wall, the floor, the
     ceiling and furniture, from about 1 to 3 m away. Coloured dots show what is captured.
     Clicking the **left thumbstick** clears the scan. Then press **A** to send everything.
   - The first time you press X the headset asks for camera access: allow it.
   - If the PC is never found, type the PC address shown in Revit into **Pc Address** on the
     `Room To Revit` object in Unity, and build again.
5. Measure 2 or 3 walls with a tape, corner to corner, plus the ceiling height. In Revit
   click **Tape Measure**, type them in millimetres, and click **Apply**.
6. Compare the model with your tape. Note the biggest difference: that is the accuracy result.

Each new scan replaces the previous scan's elements. Elements you drew yourself are never touched.
