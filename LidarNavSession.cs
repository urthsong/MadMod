using VRage.ModAPI;
using System;
using System.Collections.Generic;
using System.Globalization;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.Utils;
using VRageMath;

namespace MadMod
{
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class LidarNavSession : MySessionComponentBase
    {
        public static LidarNavSession Instance { get; private set; }
        private const ushort NavChannelId = 49283;
        private const string PlayerShipSaveFileName = "MadModPlayerShipSettings.xml";
        private readonly Dictionary<long, double> _playerShipStandoffs = new Dictionary<long, double>();
        public static event Action OnNavStateUpdated;
        private readonly Dictionary<long, GridNavState> _navStates = new Dictionary<long, GridNavState>();
        private int _tickCounter;

        public override void LoadData()
        {
            Instance = this;
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(NavChannelId, OnNavMessageReceived);
            MyAPIGateway.Utilities.MessageEntered += OnChatMessageEntered;
            LoadPlayerShipSettingsFromLocalStorage();
        }

        public override void BeforeStart()
        {
            // Push any saved per-ship standoff overrides from player's local storage to the server
            foreach (var kvp in _playerShipStandoffs)
            {
                var st = GetOrCreateNavState(kvp.Key);
                st.StandoffOverrideMeters = kvp.Value;
                SendNavCommand(new NavCommandPacket
                {
                    Command = NavCommandType.SetGridStandoffOverride,
                    GridEntityId = kvp.Key,
                    StandoffOverrideMeters = kvp.Value
                });
            }
            if (!MyAPIGateway.Session.IsServer)
            {
                SendNavCommand(new NavCommandPacket { Command = NavCommandType.RequestNavSync });
            }
        }

        protected override void UnloadData()
        {
            MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(NavChannelId, OnNavMessageReceived);
            MyAPIGateway.Utilities.MessageEntered -= OnChatMessageEntered;
            _navStates.Clear();
            OnNavStateUpdated = null;
            Instance = null;
        }

        public GridNavState GetOrCreateNavState(long gridId)
        {
            GridNavState state;
            if (!_navStates.TryGetValue(gridId, out state))
            {
                state = new GridNavState { GridEntityId = gridId };
                _navStates[gridId] = state;
            }
            return state;
        }

        public void SendNavCommand(NavCommandPacket cmd)
        {
            if (cmd == null) return;
            if (MyAPIGateway.Session.IsServer)
            {
                ProcessNavCommandOnServer(cmd, MyAPIGateway.Multiplayer.MyId);
            }
            else
            {
                byte[] bytes = MyAPIGateway.Utilities.SerializeToBinary(cmd);
                MyAPIGateway.Multiplayer.SendMessageToServer(NavChannelId, bytes, reliable: true);
            }
        }

        // --- Manual Destination Entry via Chat: /madmod dest <GPS string OR X Y Z> ---
        private void OnChatMessageEntered(string messageText, ref bool sendToOthers)
        {
            if (string.IsNullOrWhiteSpace(messageText)) return;
            string trimmed = messageText.Trim();
            sendToOthers = false;

            bool isStandoffCmd = trimmed.StartsWith("/madmod shipstandoff ", StringComparison.OrdinalIgnoreCase);
            bool isDestCmd = trimmed.StartsWith("/madmod dest ", StringComparison.OrdinalIgnoreCase);
            if (!isStandoffCmd && !isDestCmd)
                return;

            var controlledBlock = MyAPIGateway.Session?.ControlledObject as IMyTerminalBlock;
            var grid = controlledBlock?.CubeGrid;
            if (grid == null)
            {
                MyAPIGateway.Utilities.ShowMessage("MadMod Nav", "You must be seated in a ship to set its standoff.");
                return;
            }

            if (trimmed.StartsWith("/madmod shipstandoff ", StringComparison.OrdinalIgnoreCase))
            {

                string arg = trimmed.Substring("/madmod shipstandoff ".Length).Trim();
                double meters;
                if (arg.Equals("default", StringComparison.OrdinalIgnoreCase) || arg.Equals("clear", StringComparison.OrdinalIgnoreCase))
                {
                    SetPlayerShipStandoffOverride(grid.EntityId, 0.0);
                    MyAPIGateway.Utilities.ShowMessage("MadMod Nav", $"Cleared ship standoff override for {grid.DisplayName} (using World Default).");
                }
                else if (double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out meters) && meters >= 10.0)
                {
                    SetPlayerShipStandoffOverride(grid.EntityId, meters);
                    MyAPIGateway.Utilities.ShowMessage("MadMod Nav", $"Saved {meters:F0} m standoff for {grid.DisplayName} in Player Storage.");
                }
                else
                {
                    MyAPIGateway.Utilities.ShowMessage("MadMod Nav", "Usage: /madmod shipstandoff <meters>  OR  /madmod shipstandoff default");
                }
            }
            else if (trimmed.StartsWith("/madmod dest ", StringComparison.OrdinalIgnoreCase))
            {
                string rawArgs = trimmed.Substring("/madmod dest ".Length).Trim();
                Vector3D coords;
                string label;
                if (TryParseGpsOrCoords(rawArgs, out coords, out label))
                {
                    SendNavCommand(new NavCommandPacket
                    {
                        Command = NavCommandType.SetMyDestinCoords,
                        GridEntityId = grid.EntityId,
                        TargetCoords = coords,
                        TargetLabel = label
                    });
                    MyAPIGateway.Utilities.ShowMessage("MadMod Nav", $"Destination set: {label} ({coords.X:F0}, {coords.Y:F0}, {coords.Z:F0})");
                }
                else
                {
                    MyAPIGateway.Utilities.ShowMessage("MadMod Nav", "Usage: /madmod dest GPS:Name:X:Y:Z:#Color:  OR  /madmod dest X Y Z");
                }
            }
        }

        private bool TryParseGpsOrCoords(string input, out Vector3D coords, out string label)
        {
            coords = Vector3D.Zero;
            label = "Manual GPS";

            if (input.IndexOf("GPS:", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                int idx = input.IndexOf("GPS:", StringComparison.OrdinalIgnoreCase);
                string[] parts = input.Substring(idx).Split(':');
                double x, y, z;
                if (parts.Length >= 5 &&
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                    double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out y) &&
                    double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out z))
                {
                    label = string.IsNullOrWhiteSpace(parts[1]) ? "Custom GPS" : parts[1].Trim();
                    coords = new Vector3D(x, y, z);
                    return true;
                }
            }

            string[] nums = input.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (nums.Length >= 3)
            {
                double x, y, z;
                if (double.TryParse(nums[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                    double.TryParse(nums[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y) &&
                    double.TryParse(nums[2], NumberStyles.Float, CultureInfo.InvariantCulture, out z))
                {
                    coords = new Vector3D(x, y, z);
                    label = $"{x:F0}, {y:F0}, {z:F0}";
                    return true;
                }
            }
            return false;
        }

        // --- Network Sync ---
        private void OnNavMessageReceived(ushort handlerId, byte[] rawBytes, ulong senderSteamId, bool isFromServer)
        {
            if (rawBytes == null || rawBytes.Length == 0) return;

            if (MyAPIGateway.Session.IsServer && !isFromServer)
            {
                try
                {
                    var cmd = MyAPIGateway.Utilities.SerializeFromBinary<NavCommandPacket>(rawBytes);
                    ProcessNavCommandOnServer(cmd, senderSteamId);
                }
                catch { }
                return;
            }

            if (isFromServer && !MyAPIGateway.Session.IsServer)
            {
                try
                {
                    var sync = MyAPIGateway.Utilities.SerializeFromBinary<GridNavSyncPacket>(rawBytes);
                    if (sync?.Entries != null)
                    {
                        foreach (var e in sync.Entries)
                        {
                            var st = GetOrCreateNavState(e.GridEntityId);
                            st.SelectedCameraId = e.SelectedCameraId;
                            st.ScanRangeMeters = e.ScanRangeMeters;
                            st.AvailableScanRange = e.AvailableScanRange;
                            st.LastScan = e.LastScan ?? new LidarScanRecord();
                            st.HasMyDestination = e.HasMyDestination;
                            st.MyDestination = e.MyDestination;
                            st.MyDestinationLabel = e.MyDestinationLabel;
                            st.IsSelfMoving = e.IsSelfMoving;
                            st.StandoffOverrideMeters = e.StandoffOverrideMeters;
                        }
                    }
                    OnNavStateUpdated?.Invoke();
                }
                catch { }
            }
        }

        private void BroadcastNavSync()
        {
            if (!MyAPIGateway.Session.IsServer) return;

            var sync = new GridNavSyncPacket();
            foreach (var kvp in _navStates)
            {
                var s = kvp.Value;
                UpdateCameraChargeCache(s);
                sync.Entries.Add(new GridNavSyncEntry
                {
                    GridEntityId = s.GridEntityId,
                    SelectedCameraId = s.SelectedCameraId,
                    ScanRangeMeters = s.ScanRangeMeters,
                    AvailableScanRange = s.AvailableScanRange,
                    LastScan = s.LastScan,
                    HasMyDestination = s.HasMyDestination,
                    MyDestination = s.MyDestination,
                    MyDestinationLabel = s.MyDestinationLabel,
                    IsSelfMoving = s.IsSelfMoving,
                    StandoffOverrideMeters = s.StandoffOverrideMeters
                });
            }

            byte[] bytes = MyAPIGateway.Utilities.SerializeToBinary(sync);
            var players = new List<IMyPlayer>();
            MyAPIGateway.Players.GetPlayers(players);

            foreach (var p in players)
            {
                if (!p.IsBot && p.SteamUserId != MyAPIGateway.Multiplayer.MyId)
                {
                    MyAPIGateway.Multiplayer.SendMessageTo(NavChannelId, bytes, p.SteamUserId, reliable: true);
                }
            }
            OnNavStateUpdated?.Invoke();
        }

        private void UpdateCameraChargeCache(GridNavState state)
        {
            if (state.SelectedCameraId == 0)
            {
                state.AvailableScanRange = 0;
                return;
            }
            var cam = MyAPIGateway.Entities.GetEntityById(state.SelectedCameraId) as IMyCameraBlock;
            if (cam != null && !cam.MarkedForClose && cam.IsWorking)
            {
                if (!cam.EnableRaycast)
                    cam.EnableRaycast = true;
                state.AvailableScanRange = cam.AvailableScanRange;
            }
            else
            {
                state.AvailableScanRange = 0;
            }
        }

        // --- Server Command Execution ---
        private void ProcessNavCommandOnServer(NavCommandPacket cmd, ulong senderSteamId)
        {
            if (cmd == null) return;
            if (cmd.Command == NavCommandType.RequestNavSync)
            {
                BroadcastNavSync();
                return;
            }

            var grid = MyAPIGateway.Entities.GetEntityById(cmd.GridEntityId) as IMyCubeGrid;
            if (grid == null || grid.MarkedForClose) return;
            long playerId = MyAPIGateway.Players.TryGetIdentityId(senderSteamId);
            if (playerId != 0)
            {
                var rel = DroneFleetController.GetGridRelationToPlayer(grid, playerId);
                if (rel == MyRelationsBetweenPlayerAndBlock.Enemies || rel == MyRelationsBetweenPlayerAndBlock.Neutral)
                    return;
            }
            var state = GetOrCreateNavState(grid.EntityId);
            switch (cmd.Command)
            {
                case NavCommandType.SelectCamera:
                    var cam = MyAPIGateway.Entities.GetEntityById(cmd.CameraEntityId) as IMyCameraBlock;
                    if (cam != null && cam.CubeGrid == grid && cam.IsFunctional)
                    {
                        cam.EnableRaycast = true;
                        state.SelectedCameraId = cam.EntityId;
                        state.AvailableScanRange = cam.AvailableScanRange;
                    }
                    break;
                case NavCommandType.SetScanRange:
                    if (cmd.ScanRangeMeters >= 100.0)
                    {
                        state.ScanRangeMeters = cmd.ScanRangeMeters;
                    }
                    break;
                case NavCommandType.ExecuteScan:
                    ExecuteLidarRaycast(grid, state, senderSteamId);
                    break;
                case NavCommandType.ClearScanData:
                    state.LastScan = new LidarScanRecord();
                    break;
                case NavCommandType.SendDestinToFleet:
                    if (state.LastScan != null && state.LastScan.HasData)
                    {
                        SendFleetDestinationOrder(grid, DroneOrderType.MoveToDestination, state.LastScan.Position);
                    }
                    break;
                case NavCommandType.ClearFleetDestin:
                    SendFleetDestinationOrder(grid, DroneOrderType.ClearDestination, Vector3D.Zero);
                    break;
                case NavCommandType.SetMyDestinFromScan:
                    if (state.LastScan != null && state.LastScan.HasData && (state.LastScan.HitPosition != Vector3D.Zero || state.LastScan.Position != Vector3D.Zero))
                    {
                        state.HasMyDestination = true;
                        state.MyDestination = state.LastScan.HitPosition != Vector3D.Zero ? state.LastScan.HitPosition : state.LastScan.Position;
                        state.MyDestinationLabel = state.LastScan.EntityName;
                    }
                    else
                    {
                        SendChatToPlayer(senderSteamId, "Cannot set destination: Last scan had no valid target position.");
                    }
                    break;
                case NavCommandType.SetMyDestinCoords:
                    state.HasMyDestination = true;
                    state.MyDestination = cmd.TargetCoords;
                    state.MyDestinationLabel = string.IsNullOrWhiteSpace(cmd.TargetLabel)
                    ? $"{cmd.TargetCoords.X:F0},{cmd.TargetCoords.Y:F0},{cmd.TargetCoords.Z:F0}"
                    : cmd.TargetLabel;
                    break;
                case NavCommandType.ClearMyDestin:
                    state.HasMyDestination = false;
                    state.MyDestination = Vector3D.Zero;
                    state.MyDestinationLabel = "";
                    if (state.IsSelfMoving)
                    {
                        state.IsSelfMoving = false;
                        ReleaseSelfShipOverrides(grid);
                    }
                    break;
                case NavCommandType.ToggleSelfMove:
                    if (!state.IsSelfMoving)
                    {
                        if (!state.HasMyDestination)
                        {
                            SendChatToPlayer(senderSteamId, "Cannot Move: No destination set (use Set My Destin).");
                            return;
                        }
                        state.IsSelfMoving = true;
                    }
                    else
                    {
                        state.IsSelfMoving = false;
                        ReleaseSelfShipOverrides(grid);
                    }
                    break;
                case NavCommandType.SetGridStandoffOverride:
                    state.StandoffOverrideMeters = cmd.StandoffOverrideMeters > 0.0 ? cmd.StandoffOverrideMeters : 0.0;
                    break;

            }
            BroadcastNavSync();
        }
        private void ExecuteLidarRaycast(IMyCubeGrid grid, GridNavState state, ulong senderSteamId)
        {
            var cam = MyAPIGateway.Entities.GetEntityById(state.SelectedCameraId) as IMyCameraBlock;
            if (cam == null || cam.MarkedForClose || !cam.IsWorking)
            {
                SendChatToPlayer(senderSteamId, "Lidar Scan failed: Select a working Scan Camera first.");
                return;
            }
            if (!cam.EnableRaycast)
                cam.EnableRaycast = true;
            double range = state.ScanRangeMeters;
            if (cam.RaycastDistanceLimit > 0 && range > cam.RaycastDistanceLimit)
                range = cam.RaycastDistanceLimit;
            state.AvailableScanRange = cam.AvailableScanRange;
            if (!cam.CanScan(range))
            {
                SendChatToPlayer(senderSteamId, $"Camera charging: {cam.AvailableScanRange:F0}m / {range:F0}m ready.");
                return;
            }
            Sandbox.ModAPI.Ingame.MyDetectedEntityInfo info = cam.Raycast(range);
            if (info.IsEmpty())
            {
                state.LastScan = new LidarScanRecord
                {
                    HasData = true,
                    EntityName = "No Contact",
                    EntityType = "None",
                    Relationship = "N/A",
                    DistanceMeters = range
                };
                return;
            }
            Vector3D hitPos = info.HitPosition ?? info.Position;
            state.LastScan = new LidarScanRecord
            {
                HasData = true,
                EntityId = info.EntityId,
                EntityName = string.IsNullOrWhiteSpace(info.Name) ? info.Type.ToString() : info.Name,
                EntityType = info.Type.ToString(),
                Relationship = info.Relationship.ToString(),
                Position = info.Position,
                HitPosition = hitPos,
                Velocity = info.Velocity,
                DistanceMeters = Vector3D.Distance(cam.GetPosition(), hitPos)
            };
        }
        private void SendFleetDestinationOrder(IMyCubeGrid commandGrid, DroneOrderType order, Vector3D targetCoords)
        {
            if (GridCommsSession.Instance == null) return;
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(commandGrid);
            var antennas = new List<IMyRadioAntenna>();
            gts?.GetBlocksOfType(antennas, a => a.IsWorking && a.IsBroadcasting);
            if (antennas.Count == 0) return;
            var cmdPayload = new DroneCommandPayload
            {
                Order = order,
                TargetDroneGridId = 0, // Broadcast to all subordinate drones under commandGrid
                LeaderGridId = commandGrid.EntityId,
                HomePosition = targetCoords
            };
            var netWrapper = new CommsNetPacket
            {
                Channel = DroneFleetController.DroneCommandChannel,
                StringPayload = order.ToString(),
                BinaryPayload = MyAPIGateway.Utilities.SerializeToBinary(cmdPayload)
            };
            GridCommsSession.Instance.TrySendMessage(antennas[0], DroneFleetController.DroneCommandChannel, netWrapper);
        }
        // --- 60 Hz Self-Ship Autopilot Loop & Periodic Camera Charge Sync ---
        public override void UpdateAfterSimulation()
        {
            if (!MyAPIGateway.Session.IsServer || _navStates.Count == 0)
                return;
            _tickCounter++;
            bool syncTick = (_tickCounter % 120 == 0);
            foreach (var kvp in _navStates)
            {
                var state = kvp.Value;
                if (!state.IsSelfMoving) continue;
                var grid = MyAPIGateway.Entities.GetEntityById(state.GridEntityId) as IMyCubeGrid;
                if (grid == null || grid.MarkedForClose || grid.Physics == null || grid.IsStatic)
                {
                    state.IsSelfMoving = false;
                    continue;
                }
                UpdateSelfShipAutopilot(grid, state);
            }
            if (syncTick)
            {
                BroadcastNavSync();
            }
        }

        private void UpdateSelfShipAutopilot(IMyCubeGrid grid, GridNavState state)
        {
            if (!state.HasMyDestination)
            {
                state.IsSelfMoving = false;
                state.CachedAvoidanceDir = Vector3D.Zero;
                ReleaseSelfShipOverrides(grid);
                BroadcastNavSync();
                return;
            }

            Vector3D target = state.MyDestination;
            bool isOverridden;
            double standoff = GetEffectiveStandoffForGrid(grid.EntityId, out isOverridden);
            double arrivalRadius = Math.Max(25.0, standoff);

            double distSq = Vector3D.DistanceSquared(grid.GetPosition(), target);
            float speedSq = grid.Physics.LinearVelocity.LengthSquared();

            // Arrived within standoff radius of target and slowed below 1.5 m/s -> stop cleanly
            if (distSq <= (arrivalRadius * arrivalRadius) && speedSq <= 2.25f)
            {
                state.IsSelfMoving = false;
                state.CachedAvoidanceDir = Vector3D.Zero;
                ReleaseSelfShipOverrides(grid);
                BroadcastNavSync();
                return;
            }

            double maxSpeed = 100.0;
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts != null)
            {
                var remotes = new List<IMyRemoteControl>();
                gts.GetBlocksOfType(remotes, r => r.CubeGrid == grid && r.IsFunctional);
                if (remotes.Count > 0 && remotes[0].SpeedLimit > 0f)
                    maxSpeed = remotes[0].SpeedLimit;
            }

            if (distSq <= (arrivalRadius + 60.0) * (arrivalRadius + 60.0))
                maxSpeed = Math.Min(maxSpeed, 8.0);
            else if (distSq <= 90000.0)
                maxSpeed = Math.Min(maxSpeed, 25.0);

            // Compute obstacle-free navigation waypoint (wide-arc staggered raycast)
            Vector3D navTarget = GetSelfNavigationTarget(grid, state, target);

            // Kinematic braking curve + directional thrust toward navTarget
            Vector3D posError = navTarget - grid.GetPosition();
            double distance = posError.Length();

            // Only brake to zero when approaching the final destination (not an intermediate evasion arc point)
            double effectiveStopOffset = (navTarget == target) ? arrivalRadius : 1.0;
            double brakingSpeed = Math.Sqrt(2.0 * 5.0 * Math.Max(0.0, distance - effectiveStopOffset));
            double desiredSpeed = Math.Min(maxSpeed, brakingSpeed);
            Vector3D desiredVel = distance > 0.25 ? (posError / distance) * desiredSpeed : Vector3D.Zero;

            Vector3D velError = desiredVel - (Vector3D)grid.Physics.LinearVelocity;
            Vector3D desiredAccel = (velError * 2.5) - (Vector3D)grid.Physics.Gravity;
            Vector3D localForce = Vector3D.TransformNormal(desiredAccel * grid.Physics.Mass, MatrixD.Transpose(grid.WorldMatrix.GetOrientation()));

            ApplySelfLocalThrust(grid, localForce);
            if (distSq > (arrivalRadius * arrivalRadius))
                AlignSelfNoseToDirection(grid, posError);
        }

        private Vector3D GetSelfNavigationTarget(IMyCubeGrid grid, GridNavState state, Vector3D originalTargetPos)
        {
            if (grid?.Physics == null)
                return originalTargetPos;

            Vector3D vel = (Vector3D)grid.Physics.LinearVelocity;
            double speed = vel.Length();

            if (speed < 2.5)
            {
                state.CachedAvoidanceDir = Vector3D.Zero;
                return originalTargetPos;
            }

            var settings = GridCommsNetworkManager.Settings;
            double clearance = (settings != null && settings.ObstacleClearanceMeters >= 10.0)
                ? settings.ObstacleClearanceMeters
                : 160.0;

            // Stagger scans across 10 ticks (~6x/sec)
            bool isScanTick = ((_tickCounter + (int)(Math.Abs(grid.EntityId) % 10)) % 10) == 0;

            if (isScanTick)
            {
                Vector3D avoidDir = ComputeSelfObstacleAvoidanceDirection(grid, vel, speed, clearance);
                if (avoidDir != Vector3D.Zero)
                {
                    state.CachedAvoidanceDir = avoidDir;
                    state.AvoidanceExpireTick = _tickCounter + 90; // Hold evasion arc ~1.5s
                }
                else if (_tickCounter >= state.AvoidanceExpireTick)
                {
                    state.CachedAvoidanceDir = Vector3D.Zero;
                }
            }

            if (state.CachedAvoidanceDir != Vector3D.Zero)
            {
                double shipRadius = Math.Max(5.0, grid.WorldVolume.Radius);
                return grid.GetPosition() + (state.CachedAvoidanceDir * (shipRadius + clearance));
            }

            return originalTargetPos;
        }

        private Vector3D ComputeSelfObstacleAvoidanceDirection(IMyCubeGrid grid, Vector3D vel, double speed, double clearance)
        {
            var settings = GridCommsNetworkManager.Settings;
            double lookAheadSec = (settings != null && settings.ObstacleLookAheadSeconds >= 1.0)
                ? settings.ObstacleLookAheadSeconds
                : 8.0;
            bool avoidGrids = settings != null && settings.AvoidFriendlyGrids;

            double shipRadius = Math.Max(5.0, grid.WorldVolume.Radius);
            double lookAhead = MathHelper.Clamp(speed * lookAheadSec, shipRadius + clearance + 120.0, 900.0);

            Vector3D fwdDir = vel / speed;
            Vector3D upDir = grid.WorldMatrix.Up;
            Vector3D rightDir = Vector3D.Cross(fwdDir, upDir);
            if (rightDir.LengthSquared() < 0.01)
                rightDir = grid.WorldMatrix.Right;
            else
                rightDir = Vector3D.Normalize(rightDir);

            Vector3D[] rayDirs = new Vector3D[]
            {
                fwdDir,
                Vector3D.Normalize(fwdDir + rightDir * 0.35),
                Vector3D.Normalize(fwdDir - rightDir * 0.35),
                Vector3D.Normalize(fwdDir + upDir * 0.35),
                Vector3D.Normalize(fwdDir - upDir * 0.35)
            };

            double closestDistSq = double.MaxValue;
            IHitInfo closestHit = null;

            foreach (var dir in rayDirs)
            {
                Vector3D start = grid.GetPosition() + (dir * (shipRadius + 3.0));
                Vector3D end = start + (dir * lookAhead);

                IHitInfo hit;
                if (!MyAPIGateway.Physics.CastRay(start, end, out hit) || hit.HitEntity == null)
                    continue;

                bool isAsteroid = hit.HitEntity is IMyVoxelBase;
                bool isGridObstacle = false;

                if (!isAsteroid && avoidGrids)
                {
                    var hitGrid = hit.HitEntity.GetTopMostParent() as IMyCubeGrid;
                    if (hitGrid != null && !hitGrid.MarkedForClose && !hitGrid.IsSameConstructAs(grid))
                    {
                        // Ignore our own subordinate drones so escort ships don't trigger collision evasion
                        var hitDroneState = DroneFleetController.Instance?.GetDroneState(hitGrid.EntityId);
                        if (hitDroneState == null || hitDroneState.LeaderGridId != grid.EntityId)
                        {
                            isGridObstacle = true;
                        }
                    }
                }

                if (isAsteroid || isGridObstacle)
                {
                    double dSq = Vector3D.DistanceSquared(start, hit.Position);
                    if (dSq < closestDistSq)
                    {
                        closestDistSq = dSq;
                        closestHit = hit;
                    }
                }
            }

            if (closestHit == null)
                return Vector3D.Zero;

            Vector3D normal = closestHit.Normal;
            if (normal.LengthSquared() < 0.01)
                normal = upDir;

            Vector3D lateralNormal = normal - (fwdDir * Vector3D.Dot(normal, fwdDir));
            if (lateralNormal.LengthSquared() < 0.04)
                lateralNormal = Vector3D.Normalize(upDir * 0.8 + rightDir * 0.6);
            else
                lateralNormal = Vector3D.Normalize(lateralNormal);

            return Vector3D.Normalize(lateralNormal * 0.85 + fwdDir * 0.35);
        }

        private void ApplySelfLocalThrust(IMyCubeGrid grid, Vector3D localForce)
        {
            var thrusters = new List<IMyThrust>();
            var blocks = new List<IMySlimBlock>();
            grid.GetBlocks(blocks, b => b.FatBlock is IMyThrust && b.FatBlock.IsFunctional);
            double maxR = 0, maxL = 0, maxU = 0, maxD = 0, maxB = 0, maxF = 0;
            foreach (var slim in blocks)
            {
                var t = slim.FatBlock as IMyThrust;
                if (t == null || !t.Enabled) continue;
                thrusters.Add(t);
                Vector3D push = Base6Directions.GetVector(Base6Directions.GetOppositeDirection(t.Orientation.Forward));
                double eff = t.MaxEffectiveThrust;
                if (push.X > 0.5) maxR += eff;
                else if (push.X < -0.5) maxL += eff;
                else if (push.Y > 0.5) maxU += eff;
                else if (push.Y < -0.5) maxD += eff;
                else if (push.Z > 0.5) maxB += eff; else if (push.Z < -0.5) maxF += eff;
            }
            foreach (var t in thrusters)
            {
                Vector3D push = Base6Directions.GetVector(Base6Directions.GetOppositeDirection(t.Orientation.Forward));
                float pct = 0f;
                if (push.X > 0.5 && localForce.X > 0 && maxR > 0) pct = MathHelper.Clamp((float)(localForce.X / maxR), 0f, 1f);
                else if (push.X < -0.5 && localForce.X < 0 && maxL > 0) pct = MathHelper.Clamp((float)(-localForce.X / maxL), 0f, 1f);
                else if (push.Y > 0.5 && localForce.Y > 0 && maxU > 0) pct = MathHelper.Clamp((float)(localForce.Y / maxU), 0f, 1f);
                else if (push.Y < -0.5 && localForce.Y < 0 && maxD > 0) pct = MathHelper.Clamp((float)(-localForce.Y / maxD), 0f, 1f);
                else if (push.Z > 0.5 && localForce.Z > 0 && maxB > 0) pct = MathHelper.Clamp((float)(localForce.Z / maxB), 0f, 1f);
                else if (push.Z < -0.5 && localForce.Z < 0 && maxF > 0) pct = MathHelper.Clamp((float)(-localForce.Z / maxF), 0f, 1f);
                t.ThrustOverridePercentage = pct;
            }
        }
        private void AlignSelfNoseToDirection(IMyCubeGrid grid, Vector3D worldDir)
        {
            if (worldDir.LengthSquared() < 1.0) return;
            var blocks = new List<IMySlimBlock>();
            grid.GetBlocks(blocks, b => b.FatBlock is IMyGyro && b.FatBlock.IsFunctional);
            if (blocks.Count == 0) return;
            MatrixD shipMatrix = grid.WorldMatrix;
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts != null)
            {
                var ctrls = new List<IMyShipController>();
                gts.GetBlocksOfType(ctrls, c => c.CubeGrid == grid && c.IsFunctional);
                if (ctrls.Count > 0) shipMatrix = ctrls[0].WorldMatrix;
            }
            Vector3D localFwd = Vector3D.TransformNormal(Vector3D.Normalize(worldDir), MatrixD.Transpose(shipMatrix.GetOrientation()));
            double pitchErr = Math.Atan2(localFwd.Y, -localFwd.Z);
            double yawErr = Math.Atan2(-localFwd.X, -localFwd.Z);
            if ((pitchErr * pitchErr + yawErr * yawErr) < 0.0007)
            {
                foreach (var b in blocks)
                {
                    var g = b.FatBlock as IMyGyro;
                    if (g != null && g.GyroOverride) { g.GyroOverride = false; g.Pitch = 0f; g.Yaw = 0f; g.Roll = 0f; }
                }
                return;
            }
            Vector3D worldCmd = Vector3D.TransformNormal(new Vector3D(pitchErr, yawErr, 0), shipMatrix.GetOrientation());
            foreach (var b in blocks)
            {
                var g = b.FatBlock as IMyGyro;
                if (g == null || !g.Enabled) continue;
                Vector3D gl = Vector3D.TransformNormal(worldCmd, MatrixD.Transpose(g.WorldMatrix.GetOrientation()));
                g.GyroOverride = true;
                g.Pitch = MathHelper.Clamp((float)(-gl.X), -1.5f, 1.5f);
                g.Yaw = MathHelper.Clamp((float)(-gl.Y), -1.5f, 1.5f);
                g.Roll = MathHelper.Clamp((float)(-gl.Z), -1.5f, 1.5f);
            }
        }
        private void ReleaseSelfShipOverrides(IMyCubeGrid grid)
        {
            var blocks = new List<IMySlimBlock>();
            grid.GetBlocks(blocks, b => b.FatBlock is IMyThrust || b.FatBlock is IMyGyro);
            foreach (var b in blocks)
            {
                var t = b.FatBlock as IMyThrust;
                if (t != null && t.ThrustOverridePercentage > 0f) t.ThrustOverridePercentage = 0f;
                var g = b.FatBlock as IMyGyro;
                if (g != null && g.GyroOverride) { g.GyroOverride = false; g.Pitch = 0f; g.Yaw = 0f; g.Roll = 0f; }
            }
        }
        private void SendChatToPlayer(ulong steamId, string msg)
        {
            if (steamId == MyAPIGateway.Multiplayer.MyId)
                MyAPIGateway.Utilities.ShowMessage("MadMod Nav", msg);
        }
        public double GetEffectiveStandoffForGrid(long gridId, out bool isOverridden)
        {
            GridNavState state;
            if (_navStates.TryGetValue(gridId, out state) && state.StandoffOverrideMeters > 0.0)
            {
                isOverridden = true;
                return state.StandoffOverrideMeters;
            }

            isOverridden = false;
            return (GridCommsNetworkManager.Settings != null && GridCommsNetworkManager.Settings.ParkingStandoffRadiusMeters >= 10.0)
                ? GridCommsNetworkManager.Settings.ParkingStandoffRadiusMeters
                : 80.0;
        }

        public void SetPlayerShipStandoffOverride(long gridId, double meters)
        {
            if (meters <= 0.0)
            {
                _playerShipStandoffs.Remove(gridId);
            }
            else
            {
                _playerShipStandoffs[gridId] = meters;
            }

            var state = GetOrCreateNavState(gridId);
            state.StandoffOverrideMeters = meters > 0.0 ? meters : 0.0;

            SavePlayerShipSettingsToLocalStorage();

            SendNavCommand(new NavCommandPacket
            {
                Command = NavCommandType.SetGridStandoffOverride,
                GridEntityId = gridId,
                StandoffOverrideMeters = state.StandoffOverrideMeters
            });
        }

        private void LoadPlayerShipSettingsFromLocalStorage()
        {
            try
            {
                if (!MyAPIGateway.Utilities.FileExistsInLocalStorage(PlayerShipSaveFileName, typeof(LidarNavSession)))
                    return;

                using (var reader = MyAPIGateway.Utilities.ReadFileInLocalStorage(PlayerShipSaveFileName, typeof(LidarNavSession)))
                {
                    var data = MyAPIGateway.Utilities.SerializeFromXML<PlayerShipSettingsSaveData>(reader.ReadToEnd());
                    _playerShipStandoffs.Clear();
                    if (data?.ShipStandoffs != null)
                    {
                        foreach (var entry in data.ShipStandoffs)
                        {
                            if (entry.GridEntityId != 0 && entry.StandoffMeters > 0.0)
                            {
                                _playerShipStandoffs[entry.GridEntityId] = entry.StandoffMeters;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Failed to load {PlayerShipSaveFileName}: {ex}");
            }
        }

        private void SavePlayerShipSettingsToLocalStorage()
        {
            try
            {
                var data = new PlayerShipSettingsSaveData();
                foreach (var kvp in _playerShipStandoffs)
                {
                    data.ShipStandoffs.Add(new PlayerShipStandoffEntry
                    {
                        GridEntityId = kvp.Key,
                        StandoffMeters = kvp.Value
                    });
                }

                string xml = MyAPIGateway.Utilities.SerializeToXML(data);
                using (var writer = MyAPIGateway.Utilities.WriteFileInLocalStorage(PlayerShipSaveFileName, typeof(LidarNavSession)))
                {
                    writer.Write(xml);
                }
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Failed to save {PlayerShipSaveFileName}: {ex}");
            }
        }
    }
}
