# **MADMOD**
## Master Attack Drones
### MadMod — Fleet Command, Lidar Navigation & Dual-Mode Autopilot
#### Space Engineers Game Programming Modification

**To clone project: git clone https://github.com/urthsong/MadMod**

Use chat command ***/madmod help*** for quick summary of commands.<br>
Use ***/madmod show*** for value of configuration properties.

#### **Detailed Description**
MadMod brings interactive LCD/Cockpit menus, long-range Lidar raycast targeting, dual-mode autopilot (6-Axis Standard & Single-Axis Flip-and-Burn), and autonomous drone squadron management to Space Engineers.

**Key Features**

- Cockpit & LCD Menu System: Navigate hierarchical menus directly on any LCD panel or cockpit screen without leaving your seat.
- Lidar Raycast Targeting: Use onboard cameras to scan distant asteroids, ships, and stations—retrieving live contact names, faction relationships, distance, velocity, and coordinates.
- Dual-Mode Self-Ship Autopilot:<br>
1. ***Standard Mode*** (6-Axis): Smoothly accelerates and brakes using all directional thrusters while automatically compensating for planetary gravity.
2. ***Single-Axis Mode*** (Flip-and-Burn): Automatically detects your ship's strongest thrust axis, turns off inertial dampeners, accelerates prograde, and flips retrograde to brake—ideal for large capital ships or main-drive vessels.
- Proportional Derivative (PD) Damped Align To: Rotates your ship's nose smoothly onto your destination coordinate without overshoot, then resets all gyro overrides cleanly to zero.
- Wide-Arc Obstacle Avoidance: Uses staggered 5-ray forward/lateral scanning to steer around asteroids and non-escort grids while en route.
- Per-Ship Standoff Persistence: Configure custom parking standoff distances per ship (e.g., 200 m for large capital ships, 50 m for small fighters) saved automatically to your local player settings across sessions.
- Autonomous Drone Squadrons: Command friendly ships over radio antenna networks with formations (V-Wedge, Line Abreast, Column, Echelon Right), zero-G coasting, multi-waypoint patrols, radial home parking, live telemetry, and automatic combat AI handoff.

**Ship Requirements**

*Command / Player Ship*

- Display: At least one LCD panel or cockpit screen running the MadMod Custom Menu script.
- Flight Control: At least one functional Cockpit or Remote Control block (optional: set Speed Limit on the Remote Control to cap autopilot top speed), directional Thrusters, and Gyroscopes.
- Lidar Scanning (Optional): One or more functional Camera blocks.
- Drone Command (Optional): A working, broadcasting Radio Antenna to issue orders to subordinate drones.

*Subordinate Drones*

- Comms: A working Radio Antenna owned by you or your faction within broadcast range of the command ship.
- Propulsion: Functional Thrusters and Gyroscopes (no vanilla AI Flight blocks required for standard squadron navigation).
- Combat Auto-Override (Optional): Functional AI Flight (Move) plus AI Offensive or AI Defensive blocks if you want drones to automatically engage hostiles within 2.5 km and resume squadron orders once clear.

#### ***Quick Start Guide***

**Setting Up the Menu Screen**

1. Open the terminal of a cockpit or LCD panel and select Scripts under Content.
2. Choose MadMod Custom Menu from the script list.
3. Bind your cockpit toolbar actions (Up, Down, Select, Back, Reset) to navigate the menu tree.
- **Up** *Moves up one menu item*
- **Down** *Moves down one menu item*
- **Select** *Selects menu item action*
- **Back** *Moves to previous menu*
- **Reset** *Moves to MAIN MENU*

**Lidar Scanning & Self-Ship Autopilot**

1. Open Nav -> Lidar -> **Select Scan Camera** and pick a camera on your ship.  Make sure camera is not behind a window.
2. Choose **Set Scan Range** (1,000 m up to 50,000 m) and select **Scan**.
3. Once a contact appears in the menu readout, select **Set My Destin** -> From Last Scan (or choose any HUD GPS marker under Nav -> **Set Target**).
4. (Optional) Open Nav -> **Ship Standoff** to save a custom stopping distance for your current ship.

**Nav** for ship navigation options:<br>
- **Align To** to point your nose at the target without moving.
- **Toggle Flight Mode** to switch between Flight Mode: ***Standard*** and Flight Mode: ***Single-Axis***.
- **Move** to engage autopilot (select **Move** again at any time to cancel and release overrides).

**Commanding a Drone Squadron**

1. Open **Drones** -> **Drone Network** to view all reachable friendly ships and inspect their Telemetry (Range, Speed, Battery %, Hydrogen %, Hull Integrity %).
2. Select a ship and choose **Assign Leader**, then select the ship to assign as leader.
3. Use Formation Presets (V-Wedge, Line Abreast, Column, Echelon Right) or position drones manually and choose **Set Formation Offset**.
4. Issue fleet-wide or per-ship orders from the Drones menu:<br>
 - **Follow Leader** / **Stop Follow**
 - **Set Home Position** / **Return Home**: Parks drones in a collision-free radial ring around your home coordinate.
 - **Add Patrol Waypoint** / **Patrol**: Cycles drones continuously through recorded GPS waypoints.
 - Lidar -> **Send Destin** / **Clear Destin**: Dispatches your scanned Lidar target directly to all assigned drones.
5. In the Drones menu you can also select **Assign All  Reachable** to assign all drones to your main ship.
6. Whenever a leader turns dampners off the followers will too.  This allows coasting.  Drones will still make adjustments when they stray too far off the path.
7. Other Drone Commands:
- **Enable Offensive AI**
- **Disable Offensive AI**
- **Enable Defensive AI**
- **Disable Defensive AI**
- **Enable Move AI**
- **Disable Move AI**
8. **Important Notes** 
- If a player enters a cockpit, all orders for the drone are canceled and complete control is returned to the player.
- If a drone antenna is turned off, all orders for the drone are canceled.  The drone will be marked as ***offline*** and will not respond to orders.
- If a drone with a behavior enabled Move and Offensive/Defensive (powered on) block enters combat, ***MadMod*** will hand over control to the AI until drone leaves combat, so be sure to either power off those blocks or disable the AI Move block if you do not want that behavior.

**Chat Commands**

**/madmod dest \<GPS\>** Example: **/madmod dest GPS:Asteroid Base:1200:-450:8900:#FF75C9F1:** *Sets your ship's autopilot destination from a pasted GPS string.*<br>
**/madmod dest \<X Y Z\>** Example: **/madmod dest 1200 -450 8900** *Sets your ship's autopilot destination using raw coordinates.*<br>
**/madmod shipstandoff \<m\>** Example: **/madmod shipstandoff 200** *Saves a custom parking standoff distance (in meters) for your current ship in local player storage.*<br>
**/madmod shipstandoff default** *Clears your ship's custom override and reverts to the world configuration default.*<br>

#### **Server & World Configuration (MadModConfig.xml)**

Server admins and singleplayer hosts can customize world-wide defaults in ***MadModConfig.xml*** inside the world's Storage folder:<br>

##### **Setting Default Description**<br>
**ParkingStandoffRadiusMeters     80.0**    Default stopping radius (in meters) around destinations and home positions when no per-ship player override is set.<br>
**ObstacleClearanceMeters 160.0**   Minimum lateral clearance buffer maintained around asteroids and obstacles during evasion.<br>
**ObstacleLookAheadSeconds        8.0**     Forward raycast look-ahead horizon (speed * seconds, clamped up to 900 m).<br>
**AvoidFriendlyGrids      true**    Enables obstacle avoidance around non-subordinate grids in addition to asteroids and planets.<br>
#### **MADMOD Technical**
```mermaid
sequenceDiagram
    autonumber
    actor Player
    participant TSS as CustomMenuTSS (Client)
    participant Nav as LidarNavSession (Server)
    participant Comms as GridCommsSession (Server)
    participant Fleet as DroneFleetController (Server)

    Note over Player,Fleet: Scenario A: Lidar Scan & Self-Ship Move
    Player->>TSS: Select Lidar -> Scan
    TSS->>Nav: SendNavCommand(ExecuteScan) [Ch 49283]
    Nav->>Nav: IMyCameraBlock.Raycast(range)
    Nav-->>TSS: BroadcastNavSync(GridNavSyncPacket) [Ch 49283]
    Nav-->>TSS: Invoke OnNavStateUpdated (_isDirty = true)
    TSS->>Player: Renders [SCAN] Contact, Dist, Vel, Pos

    Player->>TSS: Select Set My Destin -> From Last Scan
    TSS->>Nav: SendNavCommand(SetMyDestinFromScan) [Ch 49283]
    Player->>TSS: Select Nav -> Move
    TSS->>Nav: SendNavCommand(ToggleSelfMove) [Ch 49283]
    loop Every Tick (60 Hz) until Arrival
        Nav->>Nav: 5-Ray Obstacle Check + PD Gyro + Thrust Override
    end
    Nav->>Nav: Arrived within Ship Standoff -> Release Overrides
    Nav-->>TSS: BroadcastNavSync(IsSelfMoving = false)

    Note over Player,Fleet: Scenario B: Dispatch Scanned Target to Drone Fleet
    Player->>TSS: Select Lidar -> Send Destin
    TSS->>Nav: SendNavCommand(SendDestinToFleet) [Ch 49283]
    Nav->>Comms: TrySendMessage("DRONE_CMD", MoveToDestination)
    Comms-->>Fleet: OnPacketDelivered(receivingGrid, cmd)
    Fleet->>Fleet: SaveDroneStatesToWorldStorage()
    Fleet-->>TSS: BroadcastFleetSync(DroneFleetSyncPacket) [Ch 49282]
    Fleet-->>TSS: Invoke OnFleetStateUpdated (_isDirty = true)
```
