# **MADMOD**
## Master Attack Drones is a software modification (MOD) for Space Engineers

***To clone project:*** **git clone git@github.com:urthsong/madmod.git**

Use chat command ***/madmod help*** for quick summary of commands.<br>
Use ***/madmod show*** to get values of configuration properties.

***Special thanks to Keen Software House for the incredible game, Malware for the Visual Studio Code support, Steam GE contributors for making everything work in my Linux environment, and Gemini, for its ever patient consulting advice and expertise ;p***

# MadMod — Fleet Command, Lidar Navigation & Dual-Mode Autopilot

**MadMod** brings interactive, themeable LCD/Cockpit menus, long-range Lidar raycast targeting with moving-target tracking, dual-mode self-ship autopilot (`Standard` 6-Axis & `Single-Axis` Flip-and-Burn), Remote Control drone hotbar actions, and hierarchical autonomous drone squadron management to Space Engineers.  The mod simulates the intergrid communication (IGC) system used by the programmable block with delays (from a configurable speed of light limit).

---

## Key Features

* **Responsive & Themeable Cockpit / LCD Menus (`MAD Menu`):**
  * Automatically adapts font size, row height, padding, and pixel-measured text truncation (`..`) to fit everything from tiny irregular cockpit screens to wide LCD panels.
  * Per-screen customization under **Display -> Font Size / Font Color / Background**, persisted automatically in the block's `CustomData` (`MadModFontScale_<idx>`, `MadModFontColor_<idx>`, `MadModBgColor_<idx>`).
  * Live top-bar fleet telemetry readout (`ACT`, `CMBT`, lowest `PWR %`, lowest `HULL %`).
* **Lidar Raycast Targeting & Live Moving-Target Tracking:**
  * Scan distant asteroids, ships, and stations using any onboard camera (`1,000 m` up to `50,000 m`), including camera pan/tilt angle support, live charge status, contact name, relationship, distance, velocity, and coordinates.
  * **Moving-Target Intercept & Velocity Matching:** Locking onto a moving ship via **Lidar -> Set My Destin** (or **Send Destin** for your squadron) tracks the target's live geometric center and velocity vector, pacing the target continuously at a safe hull-to-hull standoff distance without colliding.
  * **PD-Damped Align To:** Rotates your ship's nose smoothly onto static GPS markers or continuously tracks moving Lidar contacts without overshoot.
* **Dual-Mode Self-Ship Autopilot:**
  * **Standard Mode (6-Axis):** Smoothly accelerates, brakes, and matches moving-target velocity using all directional thrusters while automatically compensating for planetary gravity.
  * **Single-Axis Mode (Flip-and-Burn):** Automatically detects your ship's strongest thrust axis, disables dampeners, accelerates prograde, and flips retrograde to brake or match speed—ideal for large capital ships or main-drive vessels.
  * **Wide-Arc Obstacle Avoidance:** Staggered 5-ray forward/lateral scanning steers around asteroids and non-fleet grids while en route.
  * **Per-Ship Standoff Persistence:** Configure custom hull-to-hull stopping distances per ship (e.g., `200 m` for capital ships, `50 m` for fighters) saved automatically to your local player settings across sessions.
* **Hierarchical Drone Squadrons & Remote Control Hotbar Commands:**
  * Command drones directly from your mothership's display—no LCDs or cameras required on subordinate drones.
  * **Remote Control Hotbar Actions (`IMyRemoteControl`):** Bind `Drone: Add Patrol Waypoint`, `Drone: Clear Patrol Waypoints`, `Drone: Toggle Patrol`, `Drone: Follow Leader`, `Drone: Return Home`, and `Drone: Stop / Hold` directly to any display-less drone's Remote Control toolbar while remoting into it.
  * **Multi-Tier Hierarchies:** Assign drones to your mothership or assign wingmen to subordinate squad leaders (`[LEAD|FOLLOW]`), with topological updates and fleet-wide collision exclusions.
  * **Dynamic Radius-Scaled Formations & Proximity Repulsion:** Apply `V-Wedge`, `Line Abreast`, `Column`, or `Echelon Right` across your entire fleet (**Drones -> Formation Presets**), to a squad leader's wingmen (**Squad Formation Presets**), or capture custom relative positions (**Set Formation Offset**), while two-zone proximity repulsion prevents drones from colliding with your mothership or each other during transitions and patrols.
  * **Automatic Zero-G Fleet Coasting (`[COAST]`):** Whenever the root command ship disables inertial dampeners (`Z`) in zero-G space, every tier of the fleet matches velocity, aligns orientation, and cuts its own dampeners to drift with zero fuel/power burn—automatically resuming powered tracking as soon as dampeners are re-enabled.
  * **Physics-Based Braking & Safety Overrides:** Drones calculate real reverse-thrust deceleration to stop cleanly without overshooting, automatically pause orders when their antenna is off (`[NO-COMM]`) or landing gear is locked, yield manual control immediately if a player sits in a cockpit (`Pilot != null`), and allow remote observation via Remote Control without interrupting orders.
  * **Power-Gated Automaton AI Combat Handoff (`[COMBAT]`):** MadMod keeps Offensive, Defensive, and Basic Mission blocks powered on with AI Behavior armed, using **Toggle Move AI** (`IMyFlightMovementBlock` power state) as the master combat-arming switch. When Move AI is enabled and hostiles enter `2.5 km`, MadMod hands flight control over to vanilla AI Flight (`ActivateBehavior`) and automatically resumes squadron orders once clear beyond `2.7 km`.

---

## Ship Requirements

### Command / Player Ship
* **Display:** At least one LCD panel or cockpit screen set to **Content: Script -> MAD Menu**.
* **Flight Control:** At least one functional **Cockpit** or **Remote Control** block (optional: set `Speed Limit` on the Remote Control to cap autopilot top speed), directional **Thrusters**, and **Gyroscopes**.
* **Lidar Scanning (Optional):** One or more functional **Camera** blocks.
* **Drone Command (Optional):** A working, broadcasting **Radio Antenna** (or connected **Laser Antenna** relay) to command subordinate drones.

### Subordinate Drones
* **Comms:** A working, broadcasting **Radio Antenna** owned by you or your faction within relay range of the command ship.
* **Propulsion:** Functional **Thrusters** and **Gyroscopes** (plus an optional **Remote Control** block for hotbar waypoint/patrol commands and speed limit caps).
* **Combat Auto-Override (Optional):** Functional **AI Flight (Move)** plus **AI Offensive**, **AI Defensive**, or **AI Basic** blocks. Use **Toggle Move AI** in the menu to arm or disarm automatic combat handoff.

---

## Quick Start Guide

### 1. Setting Up & Customizing the Menu Screen
1. Open the terminal of a cockpit or LCD panel, select the target screen, set **Content** to **Script**, and choose **MAD Menu**.
2. Bind your cockpit toolbar actions (`Menu: Up`, `Menu: Down`, `Menu: Select`, `Menu: Reset`) to navigate the menu tree.
3. *(Optional)* Open **Display** in the menu to customize **Font Size**, **Font Color**, and **Background** per screen.

### 2. Lidar Scanning, Moving-Target Tracking & Self-Ship Autopilot
1. Open **Nav -> Lidar -> Select Scan Camera** and pick a camera on your ship.
2. Choose **Set Scan Range** (`1,000 m` up to `50,000 m`), aim (or pan inside the camera view, exit camera, and scan), and select **Scan**.
3. Once a contact appears in the readout, select **Set My Destin** (or pick any HUD GPS marker under **Nav -> Set Target**).
4. *(Optional)* Open **Nav -> Ship Standoff** to save a custom hull-to-hull stopping distance for your current ship.
5. Open **Nav** and select:
   * **Align To** to point your nose at a static target or continuously track a moving ship.
   * **Toggle Flight Mode** to switch between **Flight Mode: Standard** and **Flight Mode: Single-Axis**.
   * **Move** to engage autopilot (select **Move** again at any time to cancel and release overrides).
6. When using the camera, if you use the the panning feature, don't scan until you exit the camera view or you will not get scanning output.

### 3. Commanding a Drone Squadron & Remote Patrol Setup
1. Open **Drones -> Assign All Reachable Drones** to adopt all friendly ships in antenna range, or open **Drones -> Drone Network -> [Ship Name]** to inspect **Telemetry**, assign a specific leader (`This Ship` or a subordinate squad leader), toggle **Toggle Move AI**, or manage an individual drone.
2. Open **Drones -> Formation Presets** (or **Squad Formation Presets** on a sub-leader) to arrange your fleet into `V-Wedge`, `Line Abreast`, `Column`, or `Echelon Right`—or position drones manually and select **Set Formation Offset**.
3. **Setting Up Patrols via Remote Control Hotbar:**
   * Remote into a drone (or squad leader), press **`G`**, and bind **`Drone: Add Patrol Waypoint`** and **`Drone: Toggle Patrol`** from its Remote Control block onto your toolbar.
   * Fly to each patrol point and tap **`Drone: Add Patrol Waypoint`**, then tap **`Drone: Toggle Patrol`** (and exit remote control) to launch the patrol route.
4. Issue fleet-wide or per-ship orders:
   * **Follow Leader / Stop Follow** (toggle `Z` dampeners off in space to coast automatically with `[COAST]`).
   * **Set Home Position / Return Home:** Parks drones in a collision-free radial ring around your home coordinate.
   * **Nav -> Lidar -> Send Destin / Clear Destin:** Dispatches your active destination or last Lidar scan (including live moving-target tracking) directly to all assigned drones.
5. This MOD provides basic collision detection, but underpowered drones are problematic.  For best results, plenty of thrust in all six directions is ideal.

---

## Chat Commands

| Command | Example | Description |
| :--- | :--- | :--- |
| **`/madmod dest <GPS>`** | `/madmod dest GPS:Asteroid Base:1200:-450:8900:#FF75C9F1:` | Sets your ship's autopilot destination from a pasted GPS string. |
| **`/madmod dest <X Y Z>`** | `/madmod dest 1200 -450 8900` | Sets your ship's autopilot destination using raw coordinates. |
| **`/madmod shipstandoff <m>`** | `/madmod shipstandoff 200` | Saves a custom hull-to-hull parking standoff distance (in meters) for your current ship in local player storage. |
| **`/madmod shipstandoff default`** | `/madmod shipstandoff default` | Clears your ship's custom override and reverts to the world configuration default. |

---

## Server & World Configuration (`MadModConfig.xml`)

Server admins and singleplayer hosts can customize world-wide defaults in `MadModConfig.xml` inside the world's `Storage` folder:

| Setting | Default | Description |
| :--- | :--- | :--- |
| **`ParkingStandoffRadiusMeters`** | `80.0` | Default stopping radius (in meters) around destinations and home positions when no per-ship player override is set. |
| **`ObstacleClearanceMeters`** | `160.0` | Minimum lateral clearance buffer maintained around asteroids and obstacles during evasion. |
| **`ObstacleLookAheadSeconds`** | `8.0` | Forward raycast look-ahead horizon (speed * seconds, clamped up to 900 m). |
| **`AvoidFriendlyGrids `**| `true` | Enables obstacle avoidance around non-fleet grids in addition to asteroids and planets. |
| **`MinTicksBetweenSends `**| `15` | Throttles communication packets. |
| **`MaxQueSize `**| `500` | Upper limit to pending messages.  |
| **`SpeedOfLightMetersPerTick `**| `5000000.0` | Controls how long it takes for a message to transmit over a distance. |
| **`ClientDeliveryRadius `**| `500` | How near a player needs to be to a terminal |
| **`ThrustMultiplier`**| `1.0f` | NOT USED ... TODO remove |
---

### `ARCHITECTURE`

# MadMod — System Architecture

## Overview

**MadMod** is a Space Engineers ModAPI session- and Text Surface Script (TSS)-driven mod built on a **server-authoritative, deterministic state-sync architecture**. All flight physics, raycast Lidar scans, moving-target tracking, antenna relay routing, and menu/remote action executions run on the server/host, while lightweight ProtoBuf packets keep multiplayer clients and cockpit/LCD displays synchronized in real time.

---

## Core Subsystems & File Map

```text
MadMod/
├── Menu, Display & Terminal Actions Layer (Client + Server Synced Tree)
│   ├── CustomMenuTSS.cs                # Responsive MyTSSCommon renderer (auto-scale, pixel truncation, per-surface themes)
│   ├── MenuDefinition.cs               # Deterministic hierarchical menu builder (Nav, Drones, Display)
│   ├── MenuNavigationState.cs          # Cursor stack, selection index, and page traversal state
│   ├── MenuCommandBus.cs               # Client-side event bus forwarding Up/Down/Select/Reset to TSS instances
│   ├── MenuTerminalControlsSession.cs  # Registers custom toolbar actions on IMyTextPanel, IMyCockpit, and IMyRemoteControl
│   └── ServerMenuExecutor.cs           # Server-side mirror of MenuNavigationState that executes OnSelect actions
│
├── Lidar & Self-Ship Autopilot Layer
│   ├── LidarNavSession.cs              # Camera raycasting (with pan caching), moving-target tracking, dual-mode autopilot
│   └── LidarNavModels.cs               # GridNavState, LidarScanRecord, SelfFlightMode, NavCommandPacket, local storage models
│
├── Grid Comms & Relay Network Layer
│   ├── GridCommsSession.cs             # Dijkstra shortest-path relay solver across Radio & Laser Antennas with latency queue
│   └── GridCommsNetworkManager.cs      # World configuration loader (MadModConfig.xml) & client packet delivery bridge
│
└── Autonomous Drone Fleet Layer
    ├── DroneFleetController.cs         # Hierarchical topology solver, 6-DOF physics, fleet proximity repulsion, combat AI handoff
    └── DroneCommandModels.cs           # DroneState, DroneOrderType, FormationPresetType, DroneRemoteActionPacket, sync packets
```
## Subsystem Details

### 1. Menu, Responsive TSS & Terminal Controls (`CustomMenuTSS`, `MenuDefinition`, `MenuTerminalControlsSession`, `ServerMenuExecutor`)
* **Deterministic Dual-Execution Model:**
  * Both the client TSS (`CustomMenuTSS`) and the server (`ServerMenuExecutor`) construct the exact same `MenuItem` tree via `MenuDefinition.BuildMenuTreeForGrid(grid, block, surfaceIndex)`.
  * When a player triggers a toolbar command (`Up`, `Down`, `Select`, `Reset`), the server advances its per-block `MenuNavigationState` and invokes `OnSelect` (`executeBlockAction: true`), while the client advances its visual cursor (`executeBlockAction: false`).
  * `ServerMenuExecutor.ResolveMadMenuSurfaceIndex` scans `IMyTextSurfaceProvider` for the surface running `"MadMod_CustomMenu"` so multi-screen cockpits always target the active screen index.
* **Responsive Layout & Per-Screen Themes:**
  * `CustomMenuTSS` recalculates `_viewport` each update and scales padding, header height, telemetry strip, and row height proportionally to `baseScale`.
  * `FitTextToWidth` measures text width in pixels (`MeasureStringInPixels`) and truncates overflowing labels with `".."` so text never wraps or collides with right-aligned status badges (`[FOLLOW]`, `[COAST]`, `[LEAD|LINKED]`, `[NO-COMM]`, `[COMBAT]`).
  * Per-screen display settings (`MadModFontScale_<idx>`, `MadModFontColor_<idx>`, `MadModBgColor_<idx>`) are stored directly in the host block's `CustomData` and automatically replicated to clients by Space Engineers.
* **Remote Control Hotbar Actions (`MenuTerminalControlsSession`):**
  * Registers 6 custom terminal actions onto `IMyRemoteControl` (`Add Patrol Waypoint`, `Clear Patrol Waypoints`, `Toggle Patrol`, `Follow Leader`, `Return Home`, `Stop / Hold`), dispatching `DroneRemoteActionPacket` over channel `49284` so players can record waypoints and control display-less drones directly from their hotbar while remoting.

---

### 2. Lidar Raycast, Moving-Target Tracking & Dual-Mode Autopilot (`LidarNavSession`)
* **Raycast Lidar with Pan Caching (`ExecuteLidarRaycast`):**
  * Uses `IMyCameraBlock.EnableRaycast` and `Raycast(range, pitchDeg, yawDeg)` to detect asteroids (`IMyVoxelBase`), grids (`IMyCubeGrid`), and characters.
  * Caches the player's local camera view angles (`_lastPannedPitchDeg`, `_lastPannedYawDeg`) while viewing through a camera so panned aim directions remain valid even after exiting camera view to trigger **Scan**.
  * Automatically checks `GetGridRelationToPlayer` across all `BigOwners` to classify contacts (`Owner`, `Faction`, `Allied`, `Neutral`, `Enemy`).
* **Live Moving-Target Tracking & Hull-Safe Standoff (`ResolveLiveDestination`):**
  * Stores `TrackedEntityId` when locking onto dynamic entities (`SmallGrid`, `LargeGrid`, `Character`, `FloatingObject`).
  * Every tick, resolves `rootEnt.WorldVolume.Center` and `rootEnt.Physics.LinearVelocity` (with dead-reckoning fallback if out of sync range), holding a hull-to-hull `standoffAnchor` at `myRadius + targetRadius + standoff` so neither `Standard` nor `SingleAxis` autopilot ever collides with a tracked target.
* **Two Flight Modes (`SelfFlightMode`):**
  * **Standard (`SelfFlightMode.Standard`):** 6-axis velocity-vector control with gravity compensation (`desiredAccel = (velError * gain) - gravity`) distributed across all functional thrusters via `ThrustOverridePercentage`.
  * **Single-Axis (`SelfFlightMode.SingleAxis`):** Identifies the grid's highest-thrust local axis (`GetSelfDominantAxisThrusters`), disables inertial dampeners, aligns that thrust axis prograde during acceleration, and flips retrograde to brake or match velocity along the single main drive.
* **Orientation Control (`AlignSelfNoseToDirection`):**
  * PD controller (`kp` proportional angle error + `kd` angular velocity damping) transformed into each gyroscope's local orientation matrix, releasing all gyro overrides cleanly once settled on static targets or tracking continuously on moving targets.
* **Per-Ship Standoff Persistence:**
  * Saves per-grid standoff overrides (`PlayerShipSettingsSaveData`) in `MyAPIGateway.Utilities.WriteFileInLocalStorage` (`MadModPlayerShipSettings.xml`), falling back to `GridCommsNetworkManager.Settings.ParkingStandoffRadiusMeters`.

---

### 3. Antenna Relay Network (`GridCommsSession`)
* **Multi-Hop Dijkstra Routing (`ResolveReachableGridsWithDistance`):**
  * Indexes all working, broadcasting `IMyRadioAntenna` blocks and connected `IMyLaserAntenna` pairs owned by the sender or their faction.
  * Computes shortest-path signal distances across multi-hop relays and schedules `NetworkPacket` deliveries with configurable speed-of-light tick latency (`SpeedOfLightMetersPerTick`).
* **Construct Deduplication (`GetReachableFriendlyGrids`):**
  * Groups mechanically connected subgrids (rotors, hinges, pistons) via `MyAPIGateway.GridGroups.GetGroup(..., GridLinkTypeEnum.Mechanical)` and selects only the primary/largest grid per construct so subgrids never appear as duplicate ships.

---

### 4. Hierarchical Drone Fleet Controller (`DroneFleetController`)
* **Topological Execution Order (`GetHierarchyDepth`):**
  * Every simulation tick, `_droneStates` keys are sorted ascending by hierarchy depth (`Mothership -> Squad Leader -> Wingman`), ensuring parent leaders compute updated positions and velocities before subordinate wingmen evaluate formation targets.
* **Two-Zone Fleet Collision Avoidance (`ApplyFleetProximityAvoidance`):**
  * Long-range obstacle raycasting (`ComputeObstacleAvoidanceDirection`) ignores same-fleet grids so tight formations never twitch or wander, while `ApplyFleetProximityAvoidance` checks nearby same-fleet grids within `myRadius + otherRadius + 30 m` and deflects intersecting paths tangentially around the mothership or wingmen during formation changes, patrols, and returns.
* **Custom 6-DOF Flight & Physical Braking (`FlyGridToTarget`):**
  * Queries actual directional reverse thrust (`GetMaxDecelAlongDirection`) with a `0.70` safety margin to compute exact kinematic braking curves (`Math.Sqrt(2 * safeDecel * distance)`), preventing high-speed overshoot regardless of drone mass or thruster layout.
  * Supports both static waypoints and moving-target tracking (`TargetEntityId`) around radial standoff slots.
* **Automatic Zero-G Fleet Coasting (`IsRootLeaderCoasting`):**
  * Walks up `GetRootLeaderId` to inspect the root command ship's `DampenersOverride` state. When disabled in zero-G (`Gravity.LengthSquared() <= 0.01f`), every tier settles into its formation slot, matches velocity, aligns orientation, cuts its own dampeners (`DampenersOverride = false`), and transitions to `[COAST]`.
* **Safety Overrides & Power-Gated Automaton AI Combat Handoff:**
  * **Manual Cockpits (`IsGridControlledByPlayer`):** Checks `IMyCockpit.Pilot != null` to immediately cancel active drone orders when a player enters a physical cockpit, while allowing remote observation via `IMyRemoteControl`.
  * **Comms Loss & Docking:** Pauses overrides (`[NO-COMM]`) without erasing saved orders when a drone's antenna is turned off or out of broadcast mode, and holds overrides while landing gear/magnetic plates are locked.
  * **Power-Gated Combat Override (`CheckCombatOverrideAndAutoResume`):** Ensures `IMyOffensiveCombatBlock`, `IMyDefensiveCombatBlock`, and `IMyBasicMissionBlock` remain powered on with `ActivateBehavior = true`, and uses `IMyFlightMovementBlock.IsWorking` (toggled via **Toggle Move AI**) as the master combat-arming switch. When Move AI is powered on and hostiles enter `2,500 m` (`2,700 m` hysteresis to exit), MadMod activates vanilla AI Flight (`ActivateBehavior = true`) and automatically resumes the drone's prior squadron order once hostiles clear.

---

## Network & Persistence Channels

| Identifier | Type | Direction | Purpose |
| :--- | :--- | :--- | :--- |
| **`49282`** | Secure Multiplayer Message | Server <-> Client | Syncs `DroneFleetSyncPacket` (badges, orders, coast/no-comm flags, telemetry) |
| **`49283`** | Secure Multiplayer Message | Server <-> Client | Syncs `NavCommandPacket` & `GridNavSyncPacket` (Lidar scans, tracked targets, autopilot state) |
| **`49284`** | Secure Multiplayer Message | Client -> Server | Delivers `DroneRemoteActionPacket` triggered from `IMyRemoteControl` toolbar actions |
| **`DRONE_CMD`** | `GridCommsSession` Channel | Leader -> Drone(s) | Delivers `DroneCommandPayload` across antenna relays |
| **`MadModDroneStates.xml`** | World Storage XML | Server | Persists drone leader links, formation offsets, home coords, and patrol waypoints |
| **`MadModConfig.xml`** | World Storage XML | Server | Stores global standoff radius, obstacle clearance, look-ahead horizon, and grid avoidance |
| **`MadModPlayerShipSettings.xml`** | Local Storage XML | Client | Persists per-ship player parking standoff distance overrides |
| **`Block.CustomData`** | Entity Terminal Property | Server -> All Clients | Stores per-surface TSS display themes (`MadModFontScale_<idx>`, `MadModFontColor_<idx>`, `MadModBgColor_<idx>`) |