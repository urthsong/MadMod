using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRageMath;

namespace MadMod
{
    public class MenuItem
    {
        public string Label;
        public Action OnSelect;
        public List<MenuItem> Children;
        public bool IsSubMenu => Children != null && Children.Count > 0;

        public MenuItem(string label, Action onSelect)
        {
            Label = label;
            OnSelect = onSelect;
        }

        public MenuItem(string label, List<MenuItem> children)
        {
            Label = label;
            Children = children;
        }
    }

    public static class MenuDefinition
    {
        public static MenuItem BuildMenuTreeForGrid(IMyCubeGrid grid, IMyTerminalBlock hostBlock = null, int surfaceIndex = 0)
        {
            var rootItems = new List<MenuItem>();
            if (grid == null) return new MenuItem("MAIN MENU", rootItems);

            rootItems.Add(new MenuItem("Display", BuildDisplaySubMenu(hostBlock, surfaceIndex)));

            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts == null) return new MenuItem("MAIN MENU", rootItems);

            int fleetWpCount = DroneFleetController.Instance?.GetMaxSubordinateWaypointCount(grid.EntityId) ?? 0;
            string fleetPatrolLabel = fleetWpCount > 0 ? $"Patrol ({fleetWpCount} WPs)" : "Patrol";

            // --- NAV & LIDAR MENU ---
            var navState = LidarNavSession.Instance?.GetOrCreateNavState(grid.EntityId);
            var lidarSubMenu = BuildLidarSubMenu(grid, gts, navState);
            string moveLabel = "Move (Forward)";
            if (navState != null)
            {
                string activeTag = navState.IsSelfStopping ? " [STOPPING]"
    : navState.IsCruiseAligning ? " [ALIGNING]"
    : navState.IsAvoidingObstacle ? " [AVOIDING]"
    : navState.IsSelfMoving ? " [ACTIVE]" : "";
                moveLabel = navState.HasMyDestination
                    ? $"Move ({navState.MyDestination.X:F0}, {navState.MyDestination.Y:F0}, {navState.MyDestination.Z:F0}){activeTag}"
                    : $"Move (Forward){activeTag}";
            }
            bool hasStandoffOverride = false;
            double activeStandoff = LidarNavSession.Instance != null
                ? LidarNavSession.Instance.GetEffectiveStandoffForGrid(grid.EntityId, out hasStandoffOverride)
                : 80.0;

            string standoffMenuLabel = hasStandoffOverride
                ? $"Ship Standoff ({activeStandoff:F0} m [SHIP])"
                : $"Ship Standoff ({activeStandoff:F0} m [WORLD])";

            var standoffPresets = new[] { 50.0, 80.0, 120.0, 160.0, 200.0, 300.0 };
            var standoffSubMenu = new List<MenuItem>()
{
    new MenuItem(hasStandoffOverride ? "Use World Default" : "Use World Default [ACTIVE]", () =>
    {
        LidarNavSession.Instance?.SetPlayerShipStandoffOverride(grid.EntityId, 0.0);
    })
};
            foreach (double val in standoffPresets)
            {
                double captured = val;
                string tag = (hasStandoffOverride && Math.Abs(activeStandoff - captured) < 0.5) ? " [ACTIVE]" : "";
                standoffSubMenu.Add(new MenuItem($"{captured:F0} m{tag}", () =>
                {
                    LidarNavSession.Instance?.SetPlayerShipStandoffOverride(grid.EntityId, captured);
                }));
            }

            standoffSubMenu.Add(new MenuItem("Custom: '/madmod shipstandoff <m>'", () =>
            {
                MyAPIGateway.Utilities.ShowMessage("MadMod Nav", "Type '/madmod shipstandoff 175' in chat to save any custom standoff for this ship.");
            }));

            string alignLabel = (navState != null && navState.IsAligningToTarget)
    ? "Align To [ALIGNING]"
    : "Align To";

            string flightModeLabel = (navState != null && navState.FlightMode == SelfFlightMode.SingleAxis)
            ? "Flight Mode: Single-Axis"
            : "Flight Mode: Standard";

            var moveAiLabel = GetMoveAiLabel(grid);
            string interceptLabel = (navState != null && navState.IsRammingStrike) ? "Intercept [ACTIVE]" : "Intercept";

            var navSubMenu = new List<MenuItem>()
            {
                new MenuItem("Lidar", lidarSubMenu),
                new MenuItem(alignLabel,() => SendNavCmd(grid.EntityId, NavCommandType.ToggleAlignTo)),
                new MenuItem(flightModeLabel, () => SendNavCmd(grid.EntityId, NavCommandType.ToggleFlightMode)),
                new MenuItem("Set Target", BuildSetMyDestinSubMenu(grid, navState)),
                new MenuItem(moveLabel, () => SendNavCmd(grid.EntityId, NavCommandType.ToggleSelfMove)),
                new MenuItem(interceptLabel, () => SendNavCmd(grid.EntityId, NavCommandType.ToggleSelfIntercept)),
            };
            if (navState != null && navState.FlightMode == SelfFlightMode.SingleAxis && !navState.HasMyDestination)
            {
                navSubMenu.Add(new MenuItem("Change Direction", () => SendNavCmd(grid.EntityId, NavCommandType.ChangeCruiseDirection)));
            }
            navSubMenu.Add(new MenuItem(standoffMenuLabel, standoffSubMenu));
            rootItems.Add(new MenuItem("Nav", navSubMenu));

            // --- DRONES MENU ---
            var networkShipsMenu = BuildDroneNetworkSubMenu(grid);
            var fleetFormationPresetsMenu = new List<MenuItem>()
{
    new MenuItem("V-Wedge", () => SendFormationPreset(grid, FormationPresetType.VWedge, 0)),
    new MenuItem("Line Abreast", () => SendFormationPreset(grid, FormationPresetType.LineAbreast, 0)),
    new MenuItem("Column", () => SendFormationPreset(grid, FormationPresetType.Column, 0)),
    new MenuItem("Echelon Right", () => SendFormationPreset(grid, FormationPresetType.EchelonRight, 0))
};

            var droneSubMenu = new List<MenuItem>()
            {
                new MenuItem("Drone Network", networkShipsMenu),
                new MenuItem("Assign All Reachable Drones", () => SendFleetOrder(grid, DroneOrderType.AssignLeader, 0)),
                new MenuItem("Follow Leader", () => SendFleetOrder(grid, DroneOrderType.FollowLeader)),
                new MenuItem("Formation Presets", fleetFormationPresetsMenu),
                new MenuItem("Stop Follow", () => SendFleetOrder(grid, DroneOrderType.StopFollow)),
                new MenuItem("Set Formation Offset", () => SendFleetOrder(grid, DroneOrderType.SetFormationOffset)),
                new MenuItem("Set Home Position", () => SendFleetOrder(grid, DroneOrderType.SetHomePosition, grid.EntityId)),
                new MenuItem("Clear Home Position", () => SendFleetOrder(grid, DroneOrderType.ClearHomePosition, grid.EntityId)),
                new MenuItem("Return Home", () => SendFleetOrder(grid, DroneOrderType.ReturnHome)),
                new MenuItem("Return This Ship Home", () => SendFleetOrder(grid, DroneOrderType.ReturnHome, grid.EntityId)),
                new MenuItem("Ship Auto-Return Policy", BuildAutoReturnPolicySubMenu(grid, grid.EntityId,DroneFleetController.Instance?.GetDroneState(grid.EntityId))),
                new MenuItem("Add Patrol Waypoint", () => SendFleetOrder(grid, DroneOrderType.AddPatrolWaypoint)),
                new MenuItem("Clear Patrol Waypoints", () => SendFleetOrder(grid, DroneOrderType.ClearPatrolWaypoints)),
                new MenuItem(fleetPatrolLabel, () => SendFleetOrder(grid, DroneOrderType.Patrol)),
                new MenuItem(moveAiLabel, () => SendFleetOrder(grid, DroneOrderType.ToggleMoveAI)),
                new MenuItem("Intercept", () => SendFleetOrder(grid, DroneOrderType.InterceptTarget)),
            };
            rootItems.Add(new MenuItem("Drones", droneSubMenu));

            return new MenuItem("MAIN MENU", rootItems);
        }
        private static List<MenuItem> BuildDisplaySubMenu(IMyTerminalBlock block, int surfaceIndex)
        {
            string currentScale = ReadCustomDataKey(block, $"MadModFontScale_{surfaceIndex}", "Auto");
            string currentFg = ReadCustomDataKey(block, $"MadModFontColor_{surfaceIndex}", "White");
            string currentBg = ReadCustomDataKey(block, $"MadModBgColor_{surfaceIndex}", "Default");

            // 1. Font Size Submenu
            var sizeItems = new List<MenuItem>()
    {
        new MenuItem(currentScale == "Auto" ? "Auto (Fit Screen) [ACTIVE]" : "Auto (Fit Screen)", () =>
            WriteCustomDataKey(block, $"MadModFontScale_{surfaceIndex}", null))
    };
            var scalePresets = new[]
            {
        new KeyValuePair<string, string>("Extra Small (0.50x)", "0.50"),
        new KeyValuePair<string, string>("Small (0.65x)", "0.65"),
        new KeyValuePair<string, string>("Medium (0.80x)", "0.80"),
        new KeyValuePair<string, string>("Normal (0.95x)", "0.95"),
        new KeyValuePair<string, string>("Large (1.15x)", "1.15")
    };
            foreach (var sp in scalePresets)
            {
                string val = sp.Value;
                string tag = (currentScale == val) ? " [ACTIVE]" : "";
                sizeItems.Add(new MenuItem($"{sp.Key}{tag}", () =>
                    WriteCustomDataKey(block, $"MadModFontScale_{surfaceIndex}", val)));
            }

            // 2. Font Color Submenu
            string[] fgColors = new[] { "White", "Cyan", "Green", "Amber", "Red", "Violet" };
            var fgItems = new List<MenuItem>();
            foreach (string c in fgColors)
            {
                string captured = c;
                string tag = currentFg.Equals(captured, StringComparison.OrdinalIgnoreCase) ? " [ACTIVE]" : "";
                fgItems.Add(new MenuItem($"{captured}{tag}", () =>
                    WriteCustomDataKey(block, $"MadModFontColor_{surfaceIndex}", captured == "White" ? null : captured)));
            }

            // 3. Background Color Submenu
            string[] bgColors = new[] { "Default", "Black", "DarkNavy", "DarkGreen", "DarkRed", "Charcoal" };
            var bgItems = new List<MenuItem>();
            foreach (string c in bgColors)
            {
                string captured = c;
                string tag = currentBg.Equals(captured, StringComparison.OrdinalIgnoreCase) ? " [ACTIVE]" : "";
                bgItems.Add(new MenuItem($"{captured}{tag}", () =>
                    WriteCustomDataKey(block, $"MadModBgColor_{surfaceIndex}", captured == "Default" ? null : captured)));
            }

            return new List<MenuItem>()
    {
        new MenuItem($"Font Size ({currentScale})", sizeItems),
        new MenuItem($"Font Color ({currentFg})", fgItems),
        new MenuItem($"Background ({currentBg})", bgItems)
    };
        }

        public static Color ParseThemeColor(string name, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(name)) return fallback;
            switch (name.Trim().ToLowerInvariant())
            {
                case "white": return Color.White;
                case "cyan": return new Color(0, 225, 255);
                case "green": return new Color(80, 255, 130);
                case "amber": return new Color(255, 195, 50);
                case "red": return new Color(255, 85, 85);
                case "violet": return new Color(205, 140, 255);
                case "black": return new Color(5, 8, 12, 245);
                case "darknavy": return new Color(8, 22, 42, 235);
                case "darkgreen": return new Color(8, 32, 18, 235);
                case "darkred": return new Color(36, 10, 12, 235);
                case "charcoal": return new Color(24, 28, 34, 235);
                default: return fallback;
            }
        }

        private static string ReadCustomDataKey(IMyTerminalBlock block, string key, string defaultValue)
        {
            if (block == null || string.IsNullOrWhiteSpace(block.CustomData)) return defaultValue;
            string prefix = key + "=";
            foreach (var raw in block.CustomData.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return line.Substring(prefix.Length).Trim();
            }
            return defaultValue;
        }

        private static void WriteCustomDataKey(IMyTerminalBlock block, string key, string valueOrNull)
        {
            if (block == null) return;
            string prefix = key + "=";
            var lines = new List<string>();
            if (!string.IsNullOrWhiteSpace(block.CustomData))
            {
                foreach (var raw in block.CustomData.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!raw.Trim().StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        lines.Add(raw);
                }
            }
            if (!string.IsNullOrEmpty(valueOrNull))
                lines.Add($"{key}={valueOrNull}");

            block.CustomData = string.Join("\n", lines);
        }

        private static List<MenuItem> BuildLidarSubMenu(IMyCubeGrid grid, IMyGridTerminalSystem gts, GridNavState navState)
        {
            long gridId = grid.EntityId;
            var items = new List<MenuItem>();

            // 1. Scan Action
            items.Add(new MenuItem("Scan", () => SendNavCmd(gridId, NavCommandType.ExecuteScan)));
            // 1b. Lock / Unlock Target Action
            string lockLabel = (navState != null && navState.IsTargetLocked) ? "UNLOCK TARGET" : "LOCK TARGET";
            items.Add(new MenuItem(lockLabel, () => SendNavCmd(gridId, NavCommandType.ToggleTargetLock)));

            // 2. Live Raycast Readout (displayed directly when scan succeeds until Clear Scan Data)
            if (navState != null && navState.LastScan != null && navState.LastScan.HasData)
            {
                var s = navState.LastScan;
                items.Add(new MenuItem($"[SCAN] {s.EntityName} ({s.EntityType})", DoNothing));
                items.Add(new MenuItem($"  Rel: {s.Relationship} | Dist: {s.DistanceMeters:F0} m", DoNothing));
                items.Add(new MenuItem($"  Vel: {s.Velocity.Length():F1} m/s ({s.Velocity.X:F0},{s.Velocity.Y:F0},{s.Velocity.Z:F0})", DoNothing));
                items.Add(new MenuItem($"  Pos: {s.Position.X:F0}, {s.Position.Y:F0}, {s.Position.Z:F0}", DoNothing));
            }

            // 3. Set Scan Range Submenu
            double currentRange = navState != null ? navState.ScanRangeMeters : 2500.0;
            double[] presetRanges = new[] { 1000.0, 2500.0, 5000.0, 10000.0, 25000.0, 50000.0 };
            var rangeItems = new List<MenuItem>();
            foreach (double r in presetRanges)
            {
                double capturedRange = r;
                string tag = Math.Abs(currentRange - capturedRange) < 1.0 ? " [ACTIVE]" : "";
                rangeItems.Add(new MenuItem($"{capturedRange:N0} m{tag}", () =>
                {
                    LidarNavSession.Instance?.SendNavCommand(new NavCommandPacket
                    {
                        Command = NavCommandType.SetScanRange,
                        GridEntityId = gridId,
                        ScanRangeMeters = capturedRange
                    });
                }));
            }
            items.Add(new MenuItem("Set Scan Range", rangeItems));

            // 4. Clear Scan Data
            items.Add(new MenuItem("Clear Scan Data", () => SendNavCmd(gridId, NavCommandType.ClearScanData)));

            // 5. Select Scan Camera Submenu (lists all functional cameras on grid)
            var cameras = new List<IMyCameraBlock>();
            gts.GetBlocksOfType(cameras, c => c.CubeGrid == grid && c.IsFunctional);
            var camItems = new List<MenuItem>();
            long selectedCamId = navState != null ? navState.SelectedCameraId : 0;
            string selectedCamName = "None";

            if (cameras.Count == 0)
            {
                camItems.Add(new MenuItem("(No Cameras Found)", DoNothing));
            }
            else
            {
                foreach (var cam in cameras)
                {
                    long camId = cam.EntityId;
                    bool isSelected = (camId == selectedCamId);
                    if (isSelected) selectedCamName = cam.CustomName;
                    string label = isSelected ? $"{cam.CustomName} [ACTIVE]" : cam.CustomName;

                    camItems.Add(new MenuItem(label, () =>
                    {
                        LidarNavSession.Instance?.SendNavCommand(new NavCommandPacket
                        {
                            Command = NavCommandType.SelectCamera,
                            GridEntityId = gridId,
                            CameraEntityId = camId
                        });
                    }));
                }
            }
            items.Add(new MenuItem("Select Scan Camera", camItems));

            // 6. Show Scan Camera Status Submenu
            double chargedMeters = navState != null ? navState.AvailableScanRange : 0.0;
            var statusItems = new List<MenuItem>()
            {
                new MenuItem($"Camera: {selectedCamName}", DoNothing),
                new MenuItem($"Charged Range: {chargedMeters:N0} m", DoNothing),
                new MenuItem($"Max Scan Range: {currentRange:N0} m", DoNothing),
                new MenuItem(chargedMeters >= currentRange ? "Status: READY" : "Status: CHARGING", DoNothing)
            };
            items.Add(new MenuItem("Show Scan Camera Status", statusItems));

            // 7. Send Destin / Clear Destin (Fleet Orders)
            items.Add(new MenuItem("Send Destin", () => SendNavCmd(gridId, NavCommandType.SendDestinToFleet)));
            items.Add(new MenuItem("Clear Destin", () => SendNavCmd(gridId, NavCommandType.ClearFleetDestin)));

            // 8. Set My Destin / Clear My Destin (Self-Ship Autopilot)
            items.Add(new MenuItem("Set My Destin", () => SendNavCmd(gridId, NavCommandType.SetMyDestinFromScan)));
            items.Add(new MenuItem("Clear My Destin", () => SendNavCmd(gridId, NavCommandType.ClearMyDestin)));
            return items;
        }

        private static List<MenuItem> BuildSetMyDestinSubMenu(IMyCubeGrid grid, GridNavState navState)
        {
            long gridId = grid.EntityId;
            var destItems = new List<MenuItem>();

            // Option A: Use last Lidar scan coordinate
            if (navState != null && navState.LastScan != null && navState.LastScan.HasData)
            {
                destItems.Add(new MenuItem($"From Last Scan ({navState.LastScan.EntityName})", () =>
                    SendNavCmd(gridId, NavCommandType.SetMyDestinFromScan)));
            }
            else
            {
                destItems.Add(new MenuItem("From Last Scan (No Scan Data)", DoNothing));
            }
            // Option B: Manual Entry hint via chat (/madmod dest X Y Z or GPS string)
            destItems.Add(new MenuItem("Manual Entry: Type '/madmod dest X Y Z' in chat", () =>
            {
                MyAPIGateway.Utilities.ShowMessage("MadMod Nav", "Type '/madmod dest X Y Z' or '/madmod dest GPS:Name:X:Y:Z:#Color:' in chat.");
            }));
            // Option C: Pick directly from the local player's HUD GPS list using Up/Down/Select
            long identityId = MyAPIGateway.Session?.Player?.IdentityId ?? 0;
            if (identityId != 0 && MyAPIGateway.Session?.GPS != null)
            {
                var gpsList = MyAPIGateway.Session.GPS.GetGpsList(identityId);
                for (int i = 0; i < gpsList.Count; i++)
                {
                    var gps = gpsList[i];
                    Vector3D coords = gps.Coords;
                    string gpsName = gps.Name;
                    destItems.Add(new MenuItem($"GPS: {gpsName}", () =>
                    {
                        LidarNavSession.Instance?.SendNavCommand(new NavCommandPacket
                        {
                            Command = NavCommandType.SetMyDestinCoords,
                            GridEntityId = gridId,
                            TargetCoords = coords,
                            TargetLabel = gpsName
                        });
                    }));
                }
            }
            return destItems;
        }
        private static void SendNavCmd(long gridId, NavCommandType cmdType)
        {
            LidarNavSession.Instance?.SendNavCommand(new NavCommandPacket
            {
                Command = cmdType,
                GridEntityId = gridId
            });
        }
        private static List<MenuItem> BuildDroneNetworkSubMenu(IMyCubeGrid commandGrid)
        {
            var shipItems = new List<MenuItem>();
            var reachableGrids = GridCommsSession.Instance?.GetReachableFriendlyGrids(commandGrid);
            var knownIds = new HashSet<long>();
            for (int i = 0; i < reachableGrids.Count; i++)
                knownIds.Add(reachableGrids[i].EntityId);
            // Keep registered fleet drones visible in the menu even when out of antenna range so [NO-COMM] displays
            var registeredIds = DroneFleetController.Instance?.GetAllRegisteredGridIds();
            if (registeredIds != null)
            {
                for (int i = 0; i < registeredIds.Count; i++)
                {
                    long regId = registeredIds[i];
                    if (regId == commandGrid.EntityId || knownIds.Contains(regId))
                        continue;

                    var dState = DroneFleetController.Instance?.GetDroneState(regId);
                    if (dState == null || dState.LeaderGridId == 0)
                        continue;

                    var ent = MyAPIGateway.Entities.GetEntityById(regId) as IMyCubeGrid;
                    if (ent != null && !ent.MarkedForClose && !ent.IsStatic)
                    {
                        reachableGrids.Add(ent);
                        knownIds.Add(regId);
                    }
                }
            }
            if (reachableGrids.Count == 0)
            {
                shipItems.Add(new MenuItem("(No Reachable Ships)", DoNothing));
                return shipItems;
            }
            foreach (var targetGrid in reachableGrids)
            {
                long targetId = targetGrid.EntityId;
                int shipWpCount = DroneFleetController.Instance?.GetPatrolWaypointCount(targetId) ?? 0;
                string shipPatrolLabel = shipWpCount > 0 ? $"Patrol ({shipWpCount} WPs)" : "Patrol";
                string baseName = string.IsNullOrWhiteSpace(targetGrid.DisplayName)
                ? $"Grid {targetId}"
                : targetGrid.DisplayName;
                string badge = DroneFleetController.Instance?.GetStatusBadge(targetId, commandGrid.EntityId) ?? "";
                string displayLabel = string.IsNullOrEmpty(badge) ? baseName : $"{baseName} {badge}";

                var dState = DroneFleetController.Instance?.GetDroneState(targetId);
                bool isSubLeader = DroneFleetController.Instance?.HasSubordinates(targetId) ?? false;
                long presetTargetDroneId = isSubLeader ? 0 : targetId;
                long presetLeaderId = isSubLeader
                    ? targetId
                    : ((dState != null && dState.LeaderGridId != 0) ? dState.LeaderGridId : commandGrid.EntityId);
                string presetMenuLabel = isSubLeader ? "Squad Formation Presets" : "Formation Presets";
                var formationPresetsMenu = new List<MenuItem>()
{
    new MenuItem("V-Wedge", () => SendFormationPreset(commandGrid, FormationPresetType.VWedge, presetTargetDroneId, presetLeaderId)),
    new MenuItem("Line Abreast", () => SendFormationPreset(commandGrid, FormationPresetType.LineAbreast, presetTargetDroneId, presetLeaderId)),
    new MenuItem("Column", () => SendFormationPreset(commandGrid, FormationPresetType.Column, presetTargetDroneId, presetLeaderId)),
    new MenuItem("Echelon Right", () => SendFormationPreset(commandGrid, FormationPresetType.EchelonRight, presetTargetDroneId, presetLeaderId))
};

                double distMeters = Vector3D.Distance(commandGrid.GetPosition(), targetGrid.GetPosition());
                string distStr = distMeters >= 1000.0 ? $"{distMeters / 1000.0:F2} km" : $"{distMeters:F0} m";
                float spd = dState != null ? dState.SyncedSpeed : (targetGrid.Physics != null ? targetGrid.Physics.LinearVelocity.Length() : 0f);
                float pwr = dState != null ? dState.SyncedPowerPercent : 100f;
                float h2 = dState != null ? dState.SyncedHydrogenPercent : -1f;
                float hull = dState != null ? dState.SyncedIntegrityPercent : 100f;

                var navState = LidarNavSession.Instance?.GetOrCreateNavState(targetId);
                string flightModeLabel = (navState != null && navState.FlightMode == SelfFlightMode.SingleAxis)
            ? "Single-Axis"
            : "Standard";

                var telemetrySubMenu = new List<MenuItem>()
{
new MenuItem($"Flight Mode: {flightModeLabel}", DoNothing),
new MenuItem($"Range: {distStr}", DoNothing),
new MenuItem($"Speed: {spd:F1} m/s", DoNothing),
new MenuItem($"Battery: {pwr:F0}%", DoNothing),
new MenuItem(h2 >= 0f ? $"Hydrogen: {h2:F0}%" : "Hydrogen: N/A", DoNothing),
new MenuItem($"Hull Integrity: {hull:F0}%", DoNothing)
};
                var assignLeaderSubMenu = new List<MenuItem>();
                long currentLeaderId = dState != null ? dState.LeaderGridId : 0;

                string thisShipName = string.IsNullOrWhiteSpace(commandGrid.DisplayName) ? "This Ship" : commandGrid.DisplayName;
                string thisShipTag = (currentLeaderId == commandGrid.EntityId) ? " [ACTIVE]" : "";
                assignLeaderSubMenu.Add(new MenuItem($"This Ship ({thisShipName}){thisShipTag}", () =>
                    SendFleetOrder(commandGrid, DroneOrderType.AssignLeader, targetId, commandGrid.EntityId)));

                foreach (var candidateLeader in reachableGrids)
                {
                    if (candidateLeader.EntityId == targetId)
                        continue;

                    long candidateId = candidateLeader.EntityId;
                    string candidateName = string.IsNullOrWhiteSpace(candidateLeader.DisplayName)
                        ? $"Grid {candidateId}"
                        : candidateLeader.DisplayName;
                    string activeTag = (currentLeaderId == candidateId) ? " [ACTIVE]" : "";

                    assignLeaderSubMenu.Add(new MenuItem($"{candidateName}{activeTag}", () =>
                        SendFleetOrder(commandGrid, DroneOrderType.AssignLeader, targetId, candidateId)));
                }

                var moveAiLabel = GetMoveAiLabel(targetGrid);

                var singleShipCommands = new List<MenuItem>()
                {
                    new MenuItem("Telemetry", telemetrySubMenu),
                    new MenuItem($"Toggle Flight Mode ({flightModeLabel})", () => SendFleetOrder(commandGrid, DroneOrderType.ToggleFlightMode, targetId)),
                    new MenuItem("Assign Leader", assignLeaderSubMenu),
                    new MenuItem("Set Formation Offset", () => SendFleetOrder(commandGrid, DroneOrderType.SetFormationOffset, targetId)),
                    new MenuItem("Formation Presets", formationPresetsMenu),
                    new MenuItem("Follow Leader", () => SendFleetOrder(commandGrid, DroneOrderType.FollowLeader, targetId)),
                    new MenuItem("Stop Follow", () => SendFleetOrder(commandGrid, DroneOrderType.StopFollow, targetId)),
                };

                if (currentLeaderId == 0)
                {
                    singleShipCommands.Add(new MenuItem("Set Home Position", () => SendFleetOrder(commandGrid, DroneOrderType.SetHomePosition, targetId)));
                    singleShipCommands.Add(new MenuItem("Clear Home Position", () => SendFleetOrder(commandGrid, DroneOrderType.ClearHomePosition, targetId)));
                }

                singleShipCommands.Add(new MenuItem("Return Home", () => SendFleetOrder(commandGrid, DroneOrderType.ReturnHome, targetId)));
                singleShipCommands.Add(new MenuItem("Auto-Return Policy", BuildAutoReturnPolicySubMenu(commandGrid, targetId, dState)));
                singleShipCommands.Add(new MenuItem("Add Patrol Waypoint", () => SendFleetOrder(commandGrid, DroneOrderType.AddPatrolWaypoint, targetId)));
                singleShipCommands.Add(new MenuItem("Clear Patrol Waypoints", () => SendFleetOrder(commandGrid, DroneOrderType.ClearPatrolWaypoints, targetId)));
                singleShipCommands.Add(new MenuItem(shipPatrolLabel, () => SendFleetOrder(commandGrid, DroneOrderType.Patrol, targetId)));
                singleShipCommands.Add(new MenuItem("Unassign Leader", () => SendFleetOrder(commandGrid, DroneOrderType.UnassignLeader, targetId)));
                singleShipCommands.Add(new MenuItem(moveAiLabel, () => SendFleetOrder(commandGrid, DroneOrderType.ToggleMoveAI, targetId)));
                shipItems.Add(new MenuItem(displayLabel, singleShipCommands));
            }
            return shipItems;
        }

        private static List<MenuItem> BuildAutoReturnPolicySubMenu(IMyCubeGrid cmdGrid, long shipId, DroneState st)
        {
            bool bOn = st == null || st.FailsafeBatteryEnabled;
            float bPct = st != null ? st.FailsafeBatteryPercent : 20f;
            bool hOn = st != null && st.FailsafeHydrogenEnabled;
            float hPct = st != null ? st.FailsafeHydrogenPercent : 30f;
            bool uOn = st == null || st.FailsafeHullEnabled;
            float uPct = st != null ? st.FailsafeHullPercent : 80f;
            bool nOn = st == null || st.FailsafeNoCommEnabled;
            int nSec = st != null ? st.FailsafeNoCommSeconds : 30;
            return new List<MenuItem> {
        new MenuItem($"Battery ({(bOn ? "ON" : "OFF")} @ {bPct:F0}%)", BuildRuleMenu(cmdGrid, shipId, 1, bOn, bPct, new[] { 10f, 20f, 30f, 50f }, "%")),
        new MenuItem($"Hydrogen ({(hOn ? "ON" : "OFF")} @ {hPct:F0}%)", BuildRuleMenu(cmdGrid, shipId, 2, hOn, hPct, new[] { 15f, 30f, 40f, 50f }, "%")),
        new MenuItem($"Hull ({(uOn ? "ON" : "OFF")} @ {uPct:F0}%)", BuildRuleMenu(cmdGrid, shipId, 3, uOn, uPct, new[] { 50f, 70f, 80f, 90f }, "%")),
        new MenuItem($"No-Comm ({(nOn ? "ON" : "OFF")} @ {nSec}s)", BuildRuleMenu(cmdGrid, shipId, 4, nOn, nSec, new[] { 15f, 30f, 60f, 120f }, "s"))
    };
        }
        private static List<MenuItem> BuildRuleMenu(IMyCubeGrid cmdGrid, long shipId, int idx, bool isOn, float cur, float[] presets, string unit)
        {
            var list = new List<MenuItem> { new MenuItem(isOn ? "Disable Rule" : "Enable Rule", () => SendFleetOrder(cmdGrid, DroneOrderType.SetFailsafePolicy, shipId, 0, idx, true, 0f)) };
            foreach (float p in presets)
            {
                float v = p;
                list.Add(new MenuItem($"{v:F0}{unit}{(Math.Abs(cur - v) < 0.5f ? " [ACTIVE]" : "")}", () => SendFleetOrder(cmdGrid, DroneOrderType.SetFailsafePolicy, shipId, 0, idx, false, v)));
            }
            return list;
        }
        private static void SendFormationPreset(IMyCubeGrid commandGrid, FormationPresetType preset, long targetDroneId = 0, long overrideLeaderId = 0)
        {
            if (!MyAPIGateway.Session.IsServer || GridCommsSession.Instance == null)
                return;
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(commandGrid);
            var antennas = new List<IMyRadioAntenna>();
            gts?.GetBlocksOfType(antennas, a => a.IsWorking && a.IsBroadcasting);
            if (antennas.Count == 0) return;

            long effectiveLeaderId = overrideLeaderId != 0 ? overrideLeaderId : commandGrid.EntityId;

            var cmdPayload = new DroneCommandPayload
            {
                Order = DroneOrderType.ApplyFormationPreset,
                TargetDroneGridId = targetDroneId,
                LeaderGridId = effectiveLeaderId,
                Preset = preset
            };
            var netWrapper = new CommsNetPacket
            {
                Channel = DroneFleetController.DroneCommandChannel,
                StringPayload = $"Preset:{preset}",
                BinaryPayload = MyAPIGateway.Utilities.SerializeToBinary(cmdPayload)
            };
            GridCommsSession.Instance.TrySendMessage(antennas[0], DroneFleetController.DroneCommandChannel, netWrapper);
        }

        private static string GetMoveAiLabel(IMyCubeGrid grid)
        {
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            var moveAis = new List<IMyFlightMovementBlock>();
            gts.GetBlocksOfType(moveAis, b => b.CubeGrid == grid && b.IsFunctional);
            if (moveAis.Count > 0)
            {
                if (moveAis[0].Enabled)
                    return "Toggle Move AI [ENABLED]";
                else
                    return "Toggle Move AI [DISABLED]";
            }
            return "Toggle Move AI [NO MOVE AI BLOCK]";
        }

        private static void SendFleetOrder(IMyCubeGrid commandGrid, DroneOrderType order, long targetDroneId = 0, long overrideLeaderId = 0, int failsafeRuleIndex = 0, bool failsafeToggleOnly = false, float failsafeValue = 0f)
        {
            if (!MyAPIGateway.Session.IsServer || GridCommsSession.Instance == null)
                return;

            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(commandGrid);
            var antennas = new List<IMyRadioAntenna>();
            gts?.GetBlocksOfType(antennas, a => a.IsWorking && a.IsBroadcasting);
            if (antennas.Count == 0) return;

            if (order == DroneOrderType.InterceptTarget)
            {
                var navState = LidarNavSession.Instance?.GetOrCreateNavState(commandGrid.EntityId);
                if (navState == null || !navState.IsTargetLocked)
                {
                    MyAPIGateway.Utilities.ShowMessage("MadMod Nav", "Cannot Intercept: Lock a target in Lidar first.");
                    return;
                }
            }

            bool useOwnPosition = (order == DroneOrderType.AddPatrolWaypoint && targetDroneId != 0)
                    || (order == DroneOrderType.SetHomePosition);
            Vector3D refPos = useOwnPosition
                ? Vector3D.Zero
                : commandGrid.GetPosition() + (commandGrid.WorldMatrix.Up * 50.0);

            var cmdPayload = new DroneCommandPayload
            {
                Order = order,
                TargetDroneGridId = targetDroneId,
                LeaderGridId = overrideLeaderId != 0 ? overrideLeaderId : commandGrid.EntityId,
                FailsafeRuleIndex = failsafeRuleIndex,
                FailsafeToggleOnly = failsafeToggleOnly,
                FailsafeValue = failsafeValue,
                HomePosition = refPos
            };
            var netWrapper = new CommsNetPacket
            {
                Channel = DroneFleetController.DroneCommandChannel,
                StringPayload = order.ToString(),
                BinaryPayload = MyAPIGateway.Utilities.SerializeToBinary(cmdPayload)
            };
            if (targetDroneId == commandGrid.EntityId)
            {
                DroneFleetController.Instance?.ExecuteDroneOrder(commandGrid, cmdPayload);
                return;
            }
            GridCommsSession.Instance.TrySendMessage(antennas[0], DroneFleetController.DroneCommandChannel, netWrapper);
        }
        private static void DoNothing() { }
    }
}