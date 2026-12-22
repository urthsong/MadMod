using VRage.ModAPI;
using Sandbox.ModAPI.Interfaces;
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
        private readonly Dictionary<long, SelfFlightMode> _playerShipFlightModes = new Dictionary<long, SelfFlightMode>();

        public static event Action OnNavStateUpdated;
        private readonly Dictionary<long, GridNavState> _navStates = new Dictionary<long, GridNavState>();
        private int _tickCounter;
        private long _lastPannedCameraId;
        private float _lastPannedPitchDeg;
        private float _lastPannedYawDeg;
        private int _lastPannedTick;

        public override void LoadData()
        {
            try
            {
                Instance = this;
                LoadPlayerShipSettingsFromLocalStorage();
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(NavChannelId, OnNavMessageReceived);
                MyAPIGateway.Utilities.MessageEntered += OnChatMessageEntered;
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Error loading LidarNavSession: {ex.Message}");
                MyAPIGateway.Utilities.ShowMessage("MadMod", $"Error loading LidarNavSession: {ex.Message}");
            }
        }

        public override void BeforeStart()
        {
            var standoffs = new List<KeyValuePair<long, double>>(_playerShipStandoffs);
            for (int i = 0; i < standoffs.Count; i++)
            {
                var kvp = standoffs[i];
                var st = GetOrCreateNavState(kvp.Key);
                st.StandoffOverrideMeters = kvp.Value;
                if (!MyAPIGateway.Session.IsServer)
                {
                    SendNavCommand(new NavCommandPacket
                    {
                        Command = NavCommandType.SetGridStandoffOverride,
                        GridEntityId = kvp.Key,
                        StandoffOverrideMeters = kvp.Value
                    });
                }
            }

            var flightModes = new List<KeyValuePair<long, SelfFlightMode>>(_playerShipFlightModes);
            for (int i = 0; i < flightModes.Count; i++)
            {
                var kvp = flightModes[i];
                var st = GetOrCreateNavState(kvp.Key);
                st.FlightMode = kvp.Value;
                if (!MyAPIGateway.Session.IsServer && st.FlightMode != SelfFlightMode.Standard)
                {
                    SendNavCommand(new NavCommandPacket
                    {
                        Command = NavCommandType.SetGridFlightMode,
                        GridEntityId = kvp.Key,
                        FlightMode = kvp.Value
                    });
                }
            }

            if (!MyAPIGateway.Session.IsServer)
            {
                SendNavCommand(new NavCommandPacket { Command = NavCommandType.RequestNavSync });
            }
        }

        protected override void UnloadData()
        {
            try
            {
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(NavChannelId, OnNavMessageReceived);
                MyAPIGateway.Utilities.MessageEntered -= OnChatMessageEntered;
                _navStates.Clear();
                OnNavStateUpdated = null;
                Instance = null;
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Error unloading LidarNavSession: {ex.Message}");
                MyAPIGateway.Utilities.ShowMessage("MadMod", $"Error unloading LidarNavSession: {ex.Message}");
            }
            finally
            {
                OnNavStateUpdated = null;
                Instance = null;
            }
        }

        public GridNavState GetOrCreateNavState(long gridId)
        {
            GridNavState state;
            if (!_navStates.TryGetValue(gridId, out state))
            {
                SelfFlightMode savedMode;
                if (!_playerShipFlightModes.TryGetValue(gridId, out savedMode))
                    savedMode = SelfFlightMode.Standard;
                state = new GridNavState { GridEntityId = gridId, FlightMode = savedMode };
                _navStates[gridId] = state;
            }
            return state;
        }

        public void SendNavCommand(NavCommandPacket cmd)
        {
            if (cmd == null) return;
            if (cmd.HeadingOverride == Vector3D.Zero && (cmd.Command == NavCommandType.ToggleSelfMove || cmd.Command == NavCommandType.ChangeCruiseDirection))
            {
                var cam = MyAPIGateway.Session?.CameraController as IMyCameraBlock;
                var ctrl = MyAPIGateway.Session?.ControlledObject as IMyShipController;
                if (cam != null && cam.CubeGrid?.EntityId == cmd.GridEntityId) cmd.HeadingOverride = cam.WorldMatrix.Forward;
                else if (ctrl != null && ctrl.CubeGrid?.EntityId == cmd.GridEntityId) cmd.HeadingOverride = ctrl.WorldMatrix.Forward;
            }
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

        // --- Manual Destination & Standoff Entry via Chat ---
        private void OnChatMessageEntered(string messageText, ref bool sendToOthers)
        {
            if (string.IsNullOrWhiteSpace(messageText)) return;
            string trimmed = messageText.Trim();

            bool isStandoffCmd = trimmed.StartsWith("/madmod shipstandoff ", StringComparison.OrdinalIgnoreCase);
            bool isDestCmd = trimmed.StartsWith("/madmod dest ", StringComparison.OrdinalIgnoreCase);
            if (!isStandoffCmd && !isDestCmd)
                return;

            sendToOthers = false;

            var controlledBlock = MyAPIGateway.Session?.ControlledObject as IMyTerminalBlock;
            var grid = controlledBlock?.CubeGrid;
            if (grid == null)
            {
                MyAPIGateway.Utilities.ShowMessage("MadMod Nav", "You must be seated in a ship to set its standoff or destination.");
                return;
            }

            if (isStandoffCmd)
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
            else if (isDestCmd)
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
                        bool flightModeChanged = false;
                        long controlledGridId = (MyAPIGateway.Session?.ControlledObject?.Entity as IMyCubeBlock)?.CubeGrid?.EntityId ?? 0;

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
                            st.IsAligningToTarget = e.IsAligningToTarget;
                            st.FlightMode = e.FlightMode;
                            st.TrackedEntityId = e.TrackedEntityId;
                            st.IsSelfStopping = e.IsSelfStopping;
                            st.IsCruiseAligning = e.IsCruiseAligning;
                            st.IsTargetLocked = e.IsTargetLocked;
                            st.LockedEntityId = e.LockedEntityId;
                            st.IsRammingStrike = e.IsRammingStrike;

                            // Persist flight mode locally if this is a ship we already track or are currently piloting
                            SelfFlightMode prevSavedMode;
                            bool isTrackedLocally = _playerShipFlightModes.TryGetValue(e.GridEntityId, out prevSavedMode);
                            if (isTrackedLocally || (controlledGridId != 0 && e.GridEntityId == controlledGridId))
                            {
                                if (!isTrackedLocally || prevSavedMode != e.FlightMode)
                                {
                                    _playerShipFlightModes[e.GridEntityId] = e.FlightMode;
                                    flightModeChanged = true;
                                }
                            }
                        }

                        if (flightModeChanged)
                            SavePlayerShipSettingsToLocalStorage();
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
                    StandoffOverrideMeters = s.StandoffOverrideMeters,
                    IsAligningToTarget = s.IsAligningToTarget,
                    FlightMode = s.FlightMode,
                    TrackedEntityId = s.TrackedEntityId,
                    IsCruiseAligning = s.IsCruiseAligning,
                    IsSelfStopping = s.IsSelfStopping,
                    IsTargetLocked = s.IsTargetLocked,
                    LockedEntityId = s.LockedEntityId,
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
            Vector3D heading = cmd.HeadingOverride.LengthSquared() > 0.1
? Vector3D.Normalize(cmd.HeadingOverride)
: GetSelfReferenceMatrix(grid).Forward;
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
                case NavCommandType.ClearFleetDestin:
                    state.IsStreamingDestinToDrones = false;
                    SendFleetDestinationOrder(grid, DroneOrderType.ClearDestination, Vector3D.Zero, 0);
                    break;
                case NavCommandType.SetMyDestinCoords:
                    state.IsCruiseAligning = false;
                    state.HasMyDestination = true;
                    state.MyDestination = cmd.TargetCoords;
                    state.MyDestinationLabel = string.IsNullOrWhiteSpace(cmd.TargetLabel)
                    ? $"{cmd.TargetCoords.X:F0},{cmd.TargetCoords.Y:F0},{cmd.TargetCoords.Z:F0}"
                    : cmd.TargetLabel;
                    state.TrackedEntityId = 0;
                    state.LastKnownTargetVelocity = Vector3D.Zero;
                    break;
                case NavCommandType.ClearMyDestin:
                    state.HasMyDestination = false;
                    state.MyDestination = Vector3D.Zero;
                    state.MyDestinationLabel = "";
                    state.TrackedEntityId = 0;
                    state.LastKnownTargetVelocity = Vector3D.Zero;
                    state.IsAligningToTarget = false;
                    state.IsTargetLocked = false;
                    state.LockedEntityId = 0;
                    state.LockLostTicks = 0;
                    state.IsStreamingDestinToDrones = false;
                    state.IsRammingStrike = false;

                    if (state.IsSelfMoving)
                    {
                        state.IsSelfMoving = false;
                        ReleaseSelfShipOverrides(grid);
                    }
                    if (state.FlightMode == SelfFlightMode.SingleAxis && grid.Physics != null && grid.Physics.LinearVelocity.LengthSquared() > 0.25)
                    {
                        state.IsSelfMoving = false;
                        state.IsSelfStopping = true;
                    }
                    break;
                case NavCommandType.ToggleSelfMove:
                    state.IsAligningToTarget = false;
                    state.IsAvoidingObstacle = false;
                    state.CachedAvoidanceDir = Vector3D.Zero;
                    if (state.IsSelfStopping)
                    {
                        state.IsSelfStopping = false;
                        state.IsCruiseAligning = false;
                        ReleaseSelfShipOverrides(grid);
                        SetSelfDampeners(grid, true);
                    }
                    else if (!state.IsSelfMoving)
                    {
                        state.IsSelfStopping = false;
                        state.CruiseDirection = heading;
                        state.IsCruiseAligning = (state.FlightMode == SelfFlightMode.SingleAxis && !state.HasMyDestination);
                        state.IsSelfMoving = true;
                    }
                    else
                    {
                        state.IsRammingStrike = false;
                        state.IsSelfMoving = false;
                        state.IsCruiseAligning = false;
                        state.CachedAvoidanceDir = Vector3D.Zero;
                        if (state.FlightMode == SelfFlightMode.SingleAxis && grid.Physics != null && grid.Physics.LinearVelocity.LengthSquared() > 0.25)
                            state.IsSelfStopping = true;
                        else
                        {
                            ReleaseSelfShipOverrides(grid);
                            SetSelfDampeners(grid, true);
                        }
                    }
                    break;
                case NavCommandType.SetGridStandoffOverride:
                    state.StandoffOverrideMeters = cmd.StandoffOverrideMeters > 0.0 ? cmd.StandoffOverrideMeters : 0.0;
                    break;
                case NavCommandType.ToggleAlignTo:
                    if (!state.IsAligningToTarget)
                    {
                        if (!state.HasMyDestination)
                        {
                            SendChatToPlayer(senderSteamId, "Cannot Align: No destination set (use Set My Destin).");
                            return;
                        }
                        if (state.IsSelfMoving)
                        {
                            state.IsSelfMoving = false;
                            ReleaseSelfShipOverrides(grid);
                        }
                        state.IsAligningToTarget = true;
                    }
                    else
                    {
                        state.IsAligningToTarget = false;
                        ReleaseSelfShipOverrides(grid);
                    }
                    break;
                case NavCommandType.ToggleFlightMode:
                    state.IsSelfStopping = false;
                    state.IsCruiseAligning = false;
                    state.IsAvoidingObstacle = false;
                    state.CachedAvoidanceDir = Vector3D.Zero;
                    ReleaseSelfShipOverrides(grid);
                    SetSelfDampeners(grid, true);
                    state.FlightMode = state.FlightMode == SelfFlightMode.Standard
                        ? SelfFlightMode.SingleAxis
                        : SelfFlightMode.Standard;
                    _playerShipFlightModes[grid.EntityId] = state.FlightMode;
                    SavePlayerShipSettingsToLocalStorage();
                    SendChatToPlayer(senderSteamId, "Flight Mode: " + state.FlightMode);
                    break;
                case NavCommandType.SendDestinToFleet:
                    {
                        Vector3D fleetTarget = Vector3D.Zero;
                        long fleetEntityId = 0;
                        if (state.HasMyDestination && state.MyDestination != Vector3D.Zero)
                        {
                            fleetTarget = state.MyDestination;
                            fleetEntityId = state.TrackedEntityId;
                        }
                        else if (state.LastScan != null && state.LastScan.HasData)
                        {
                            fleetTarget = state.LastScan.HitPosition != Vector3D.Zero
                            ? state.LastScan.HitPosition
                            : state.LastScan.Position;
                            bool isDynamic = IsTrackableDynamicEntity(state.LastScan);
                            fleetEntityId = isDynamic ? state.LastScan.EntityId : 0;
                        }
                        if (fleetTarget != Vector3D.Zero)
                        {
                            if (state.IsTargetLocked)
                            {
                                state.IsStreamingDestinToDrones = true;
                                state.LastDroneStreamTick = _tickCounter;
                                state.ActiveDroneStreamOrder = DroneOrderType.MoveToDestination;
                            }
                            SendFleetDestinationOrder(grid, DroneOrderType.MoveToDestination, fleetTarget, fleetEntityId);
                        }
                        else
                        {
                            SendChatToPlayer(senderSteamId, "Cannot Send Destin: No valid scan contact or target destination set.");
                        }
                    }
                    break;
                case NavCommandType.SetMyDestinFromScan:
                    if (state.LastScan != null && state.LastScan.HasData && (state.LastScan.HitPosition != Vector3D.Zero || state.LastScan.Position != Vector3D.Zero))
                    {
                        state.IsCruiseAligning = false;
                        state.HasMyDestination = true;
                        state.MyDestination = state.LastScan.HitPosition != Vector3D.Zero ? state.LastScan.HitPosition : state.LastScan.Position;
                        state.MyDestinationLabel = state.LastScan.EntityName;
                        bool isDynamic = IsTrackableDynamicEntity(state.LastScan);
                        state.TrackedEntityId = isDynamic ? state.LastScan.EntityId : 0;
                        state.LastKnownTargetVelocity = isDynamic ? state.LastScan.Velocity : Vector3D.Zero;
                    }
                    else
                    {
                        SendChatToPlayer(senderSteamId, "Cannot Set My Destin: No valid Lidar scan contact.");
                    }
                    break;
                case NavCommandType.ChangeCruiseDirection:
                    state.IsAvoidingObstacle = false;
                    state.CachedAvoidanceDir = Vector3D.Zero;
                    if (state.FlightMode == SelfFlightMode.SingleAxis && !state.HasMyDestination)
                    {
                        state.CruiseDirection = heading;
                        state.IsSelfStopping = false;
                        state.IsAligningToTarget = false;
                        state.IsCruiseAligning = true;
                        state.IsSelfMoving = true;
                    }
                    break;
                case NavCommandType.ToggleTargetLock:
                    if (state.IsTargetLocked)
                    {
                        ClearTargetLock(state);
                        SendChatToPlayer(senderSteamId, "Lidar target unlocked.");
                    }
                    else
                    {
                        long candidateId = 0;
                        var scanCam = MyAPIGateway.Entities.GetEntityById(state.SelectedCameraId) as IMyCameraBlock;
                        double scanRange = state.ScanRangeMeters;
                        if (scanCam != null && scanCam.RaycastDistanceLimit > 0 && scanRange > scanCam.RaycastDistanceLimit)
                            scanRange = scanCam.RaycastDistanceLimit;

                        if (scanCam != null && !scanCam.MarkedForClose && scanCam.IsWorking && scanCam.CanScan(scanRange))
                            ExecuteLidarRaycast(grid, state, senderSteamId);

                        if (state.LastScan != null && state.LastScan.HasData && IsTrackableDynamicEntity(state.LastScan))
                        {
                            var ent = MyAPIGateway.Entities.GetEntityById(state.LastScan.EntityId);
                            if (ent != null && !ent.MarkedForClose && ent.EntityId != grid.EntityId)
                                candidateId = ent.EntityId;
                        }

                        if (candidateId != 0)
                        {
                            var lockedEnt = MyAPIGateway.Entities.GetEntityById(candidateId);
                            IMyEntity rootLocked = lockedEnt.GetTopMostParent() ?? lockedEnt;
                            state.IsTargetLocked = true;
                            state.LockedEntityId = rootLocked.EntityId;
                            state.LockLostTicks = 0;

                            state.IsCruiseAligning = false;
                            state.HasMyDestination = true;
                            state.TrackedEntityId = rootLocked.EntityId;
                            state.MyDestination = rootLocked.WorldVolume.Center;
                            state.MyDestinationLabel = !string.IsNullOrWhiteSpace(state.LastScan?.EntityName)
                                ? state.LastScan.EntityName
                                : rootLocked.DisplayName;
                            if (rootLocked.Physics != null)
                                state.LastKnownTargetVelocity = (Vector3D)rootLocked.Physics.LinearVelocity;

                            SendChatToPlayer(senderSteamId, $"Lidar locked onto {state.MyDestinationLabel}.");
                        }
                        else
                        {
                            SendChatToPlayer(senderSteamId, "Cannot Lock Target: No valid ship or character detected.");
                        }
                    }
                    break;
                case NavCommandType.ToggleSelfIntercept:
                    if (state.IsRammingStrike)
                    {
                        state.IsRammingStrike = false;
                        state.IsSelfMoving = false;
                        state.IsCruiseAligning = false;
                        state.CachedAvoidanceDir = Vector3D.Zero;
                        ReleaseSelfShipOverrides(grid);
                        SetSelfDampeners(grid, true);
                    }
                    else
                    {
                        if (!state.IsTargetLocked || state.LockedEntityId == 0)
                        {
                            SendChatToPlayer(senderSteamId, "Cannot Intercept: Lock a target in Lidar first.");
                            return;
                        }
                        state.IsRammingStrike = true;
                        state.IsSelfStopping = false;
                        state.IsAligningToTarget = false;
                        state.IsAvoidingObstacle = false;
                        state.CachedAvoidanceDir = Vector3D.Zero;
                        state.IsCruiseAligning = false;
                        state.IsSelfMoving = true;
                    }
                    break;
                case NavCommandType.SetGridFlightMode:
                    state.FlightMode = cmd.FlightMode;
                    _playerShipFlightModes[grid.EntityId] = state.FlightMode;
                    if (MyAPIGateway.Session.IsServer)
                    {
                        SavePlayerShipSettingsToLocalStorage();
                    }
                    break;
            }
            BroadcastNavSync();
        }
        private void ClearTargetLock(GridNavState state)
        {
            state.IsTargetLocked = false;
            state.LockedEntityId = 0;
            state.LockLostTicks = 0;
            state.IsStreamingDestinToDrones = false;
            state.TrackedEntityId = 0;
            state.LastKnownTargetVelocity = Vector3D.Zero;
            state.IsRammingStrike = false;
        }

        private void UpdateLockedTargetTracking(IMyCubeGrid grid, GridNavState state)
        {
            if (!state.IsTargetLocked) return;

            var ent = MyAPIGateway.Entities.GetEntityById(state.LockedEntityId);
            if (ent == null || ent.MarkedForClose)
            {
                ClearTargetLock(state);
                BroadcastNavSync();
                return;
            }

            IMyEntity root = ent.GetTopMostParent() ?? ent;
            Vector3D tgtPos = root.WorldVolume.Center;
            Vector3D fromShip = tgtPos - grid.GetPosition();
            double dist = fromShip.Length();

            if (dist > Math.Max(1000.0, state.ScanRangeMeters))
            {
                ClearTargetLock(state);
                BroadcastNavSync();
                return;
            }

            // Check unobstructed line-of-sight every 10 ticks (~6 Hz)
            if (_tickCounter % 10 == 0 && dist > 1.0)
            {
                Vector3D dir = fromShip / dist;
                Vector3D start = grid.GetPosition() + (dir * (grid.WorldVolume.Radius + 5.0));
                IHitInfo hit;
                bool visible = !MyAPIGateway.Physics.CastRay(start, tgtPos, out hit)
                    || (hit.HitEntity?.GetTopMostParent()?.EntityId == root.EntityId);

                if (visible)
                    state.LockLostTicks = 0;
                else if ((state.LockLostTicks += 10) >= 90)
                {
                    ClearTargetLock(state);
                    BroadcastNavSync();
                    return;
                }
            }

            state.TrackedEntityId = root.EntityId;
            state.MyDestination = tgtPos;
            state.HasMyDestination = true;
            if (root.Physics != null)
                state.LastKnownTargetVelocity = (Vector3D)root.Physics.LinearVelocity;

            // Stream refreshed target coordinates to subordinate drones every 30 ticks (0.5 s)
            if (state.IsStreamingDestinToDrones && (_tickCounter - state.LastDroneStreamTick) >= 30)
            {
                state.LastDroneStreamTick = _tickCounter;
                SendFleetDestinationOrder(grid, state.ActiveDroneStreamOrder, tgtPos, root.EntityId);
            }
        }

        private bool IsTrackableDynamicEntity(LidarScanRecord scan)
        {
            if (scan == null || scan.EntityId == 0) return false;
            if (string.Equals(scan.EntityType, "Asteroid", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(scan.EntityType, "Planet", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(scan.EntityType, "None", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return true;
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

            float pitchDeg = 0f;
            float yawDeg = 0f;

            // If the player is actively looking through this camera, convert their panned view vector to local pitch/yaw degrees
            if (MyAPIGateway.Session?.CameraController == cam && MyAPIGateway.Session?.Camera != null)
            {
                Vector3D viewForward = MyAPIGateway.Session.Camera.WorldMatrix.Forward;
                MatrixD invCamRot = MatrixD.Transpose(cam.WorldMatrix.GetOrientation());
                Vector3D localLook = Vector3D.TransformNormal(viewForward, invCamRot);

                double coneLimit = cam.RaycastConeLimit > 0 ? cam.RaycastConeLimit : 45.0;
                pitchDeg = MathHelper.Clamp((float)MathHelper.ToDegrees(Math.Atan2(localLook.Y, -localLook.Z)), (float)-coneLimit, (float)coneLimit);
                yawDeg = MathHelper.Clamp((float)MathHelper.ToDegrees(Math.Atan2(-localLook.X, -localLook.Z)), (float)-coneLimit, (float)coneLimit);
            }
            else if (_lastPannedCameraId == cam.EntityId && (_tickCounter - _lastPannedTick) <= 600)
            {
                pitchDeg = _lastPannedPitchDeg;
                yawDeg = _lastPannedYawDeg;
            }

            // Cone-assisted aim snap (0.45 deg): refines pitch/yaw onto the nearest dynamic target near the crosshair
            // while still using a single cam.Raycast() so line-of-sight and camera charge rules remain 100% intact.
            double maxConeLimit = cam.RaycastConeLimit > 0 ? cam.RaycastConeLimit : 45.0;
            TrySnapAimToConeTarget(cam, grid, range, maxConeLimit, 0.45, ref pitchDeg, ref yawDeg);

            Sandbox.ModAPI.Ingame.MyDetectedEntityInfo info = cam.Raycast(range, pitchDeg, yawDeg);
            if (info.IsEmpty())
            {
                state.LastScan = new LidarScanRecord
                {
                    //JAB DEBUG why was this true? HasData = true,
                    HasData = false,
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

        private void TrySnapAimToConeTarget(IMyCameraBlock cam, IMyCubeGrid selfGrid, double range, double cameraConeLimitDeg, double snapConeDeg, ref float pitchDeg, ref float yawDeg)
        {
            MatrixD camMat = cam.WorldMatrix;
            Vector3D camPos = camMat.Translation;

            double pitchRad = MathHelper.ToRadians(pitchDeg);
            double yawRad = MathHelper.ToRadians(yawDeg);
            Vector3D localAim = Vector3D.Normalize(new Vector3D(
                -Math.Sin(yawRad) * Math.Cos(pitchRad),
                Math.Sin(pitchRad),
                -Math.Cos(yawRad) * Math.Cos(pitchRad)
            ));
            Vector3D worldAimDir = Vector3D.TransformNormal(localAim, camMat.GetOrientation());

            double minCosAngle = Math.Cos(MathHelper.ToRadians(snapConeDeg));
            double bestScore = minCosAngle;
            IMyEntity bestTargetEnt = null;

            var sphere = new BoundingSphereD(camPos, range);
            var entities = MyAPIGateway.Entities.GetTopMostEntitiesInSphere(ref sphere);
            MatrixD invCamRot = MatrixD.Transpose(camMat.GetOrientation());

            for (int i = 0; i < entities.Count; i++)
            {
                var ent = entities[i];
                if (ent == null || ent.MarkedForClose || ent.Physics == null)
                    continue;

                var targetGrid = ent as IMyCubeGrid;
                var targetChar = ent as IMyCharacter;
                if (targetGrid == null && targetChar == null)
                    continue;

                if (targetGrid != null && selfGrid != null && targetGrid.IsSameConstructAs(selfGrid))
                    continue;

                Vector3D targetCenter = ent.WorldVolume.Center;
                Vector3D toTarget = targetCenter - camPos;
                double dist = toTarget.Length();
                if (dist < 10.0 || dist > range)
                    continue;

                Vector3D dirToTarget = toTarget / dist;
                double cosAngle = Vector3D.Dot(worldAimDir, dirToTarget);

                double angularRadius = Math.Atan2(ent.WorldVolume.Radius * 0.85, dist);
                double effectiveCosLimit = Math.Cos(MathHelper.ToRadians(snapConeDeg) + angularRadius);

                if (cosAngle >= effectiveCosLimit && cosAngle > bestScore)
                {
                    Vector3D localTarget = Vector3D.TransformNormal(dirToTarget, invCamRot);
                    double snapPitch = MathHelper.ToDegrees(Math.Atan2(localTarget.Y, -localTarget.Z));
                    double snapYaw = MathHelper.ToDegrees(Math.Atan2(-localTarget.X, -localTarget.Z));

                    if (Math.Abs(snapPitch) <= cameraConeLimitDeg && Math.Abs(snapYaw) <= cameraConeLimitDeg)
                    {
                        bestScore = cosAngle;
                        bestTargetEnt = ent;
                    }
                }
            }

            if (bestTargetEnt != null)
            {
                Vector3D solidAimPos = GetSolidTargetAimPoint(bestTargetEnt);
                Vector3D localTarget = Vector3D.TransformNormal(Vector3D.Normalize(solidAimPos - camPos), invCamRot);
                pitchDeg = MathHelper.Clamp((float)MathHelper.ToDegrees(Math.Atan2(localTarget.Y, -localTarget.Z)), (float)-cameraConeLimitDeg, (float)cameraConeLimitDeg);
                yawDeg = MathHelper.Clamp((float)MathHelper.ToDegrees(Math.Atan2(-localTarget.X, -localTarget.Z)), (float)-cameraConeLimitDeg, (float)cameraConeLimitDeg);
            }
        }

        private Vector3D GetSolidTargetAimPoint(IMyEntity ent)
        {
            var targetGrid = ent as IMyCubeGrid;
            if (targetGrid == null)
                return ent.WorldVolume.Center;

            // 1. Check if the bounding-sphere center already contains a physical block
            Vector3I centerCell = targetGrid.WorldToGridInteger(targetGrid.WorldVolume.Center);
            var centerBlock = targetGrid.GetCubeBlock(centerCell);
            if (centerBlock != null)
                return targetGrid.GridIntegerToWorld(centerBlock.Position);

            // 2. Otherwise grab the first solid block on the grid so asymmetric/hollow ships never miss
            Vector3D foundBlockWorldPos = targetGrid.WorldVolume.Center;
            targetGrid.GetBlocks(null, slim =>
            {
                foundBlockWorldPos = targetGrid.GridIntegerToWorld(slim.Position);
                return false; // Stop immediately after finding the first block
            });

            return foundBlockWorldPos;
        }

        private void SendFleetDestinationOrder(IMyCubeGrid commandGrid, DroneOrderType order, Vector3D targetCoords, long targetEntityId = 0)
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
                HomePosition = targetCoords,
                TargetEntityId = targetEntityId
            };
            var netWrapper = new CommsNetPacket
            {
                Channel = DroneFleetController.DroneCommandChannel,
                StringPayload = order.ToString(),
                BinaryPayload = MyAPIGateway.Utilities.SerializeToBinary(cmdPayload)
            };
            GridCommsSession.Instance.TrySendMessage(antennas[0], DroneFleetController.DroneCommandChannel, netWrapper);
        }
        private Vector3D ResolveLiveDestination(GridNavState state, out Vector3D targetVelocity)
        {
            targetVelocity = Vector3D.Zero;
            if (state.TrackedEntityId != 0)
            {
                IMyEntity ent;
                if (MyAPIGateway.Entities.TryGetEntityById(state.TrackedEntityId, out ent) && !ent.MarkedForClose)
                {
                    IMyEntity rootEnt = ent.GetTopMostParent() ?? ent;
                    state.MyDestination = rootEnt.WorldVolume.Center;
                    if (rootEnt.Physics != null)
                    {
                        targetVelocity = (Vector3D)rootEnt.Physics.LinearVelocity;
                        state.LastKnownTargetVelocity = targetVelocity;
                    }
                    return state.MyDestination;
                }
                else if (state.LastKnownTargetVelocity.LengthSquared() > 0.01)
                {
                    // Dead-reckoning fallback if entity leaves sync range
                    targetVelocity = state.LastKnownTargetVelocity;
                    state.MyDestination += targetVelocity * (1.0 / 60.0);
                    return state.MyDestination;
                }
            }
            return state.MyDestination;
        }

        private double GetTrackedEntityRadius(GridNavState state)
        {
            if (state.TrackedEntityId == 0) return 0.0;
            IMyEntity ent;
            if (MyAPIGateway.Entities.TryGetEntityById(state.TrackedEntityId, out ent) && !ent.MarkedForClose)
            {
                IMyEntity rootEnt = ent.GetTopMostParent() ?? ent;
                return Math.Max(5.0, rootEnt.WorldVolume.Radius);
            }
            return 0.0;
        }
        private void UpdateSelfShipAlignTo(IMyCubeGrid grid, GridNavState state)
        {
            if (!state.HasMyDestination)
            {
                state.IsAligningToTarget = false;
                ReleaseSelfShipOverrides(grid);
                BroadcastNavSync();
                return;
            }
            Vector3D targetVel;
            Vector3D liveDest = ResolveLiveDestination(state, out targetVel);
            Vector3D toTarget = liveDest - grid.GetPosition();
            if (toTarget.LengthSquared() < 1.0)
            {
                if (state.TrackedEntityId == 0)
                {
                    state.IsAligningToTarget = false;
                    ReleaseSelfShipOverrides(grid);
                    BroadcastNavSync();
                }
                return;
            }
            MatrixD shipMatrix = GetSelfReferenceMatrix(grid);
            Vector3D localFwd = Vector3D.TransformNormal(Vector3D.Normalize(toTarget), MatrixD.Transpose(shipMatrix.GetOrientation()));
            double pitchErr = Math.Atan2(localFwd.Y, -localFwd.Z);
            double yawErr = Math.Atan2(-localFwd.X, -localFwd.Z);
            double angVelSq = grid.Physics != null ? grid.Physics.AngularVelocity.LengthSquared() : 0f;
            // For static targets, finish once aligned; for moving targets, keep tracking nose continuously
            if (state.TrackedEntityId == 0 && (pitchErr * pitchErr + yawErr * yawErr) < 0.0003 && angVelSq < 0.0009)
            {
                state.IsAligningToTarget = false;
                ReleaseSelfShipOverrides(grid);
                BroadcastNavSync();
                return;
            }
            AlignSelfNoseToDirection(grid, toTarget);
        }

        private MatrixD GetSelfReferenceMatrix(IMyCubeGrid grid)
        {
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            var pilots = new List<IMyShipController>();
            gts?.GetBlocksOfType(pilots, b => b.CubeGrid == grid && b.IsFunctional && (b is IMyRemoteControl || b is IMyCockpit));
            var chosen = pilots.Find(b => b.IsUnderControl) ?? pilots.Find(b => b.IsMainCockpit);
            return chosen != null ? chosen.WorldMatrix : (pilots.Count > 0 ? pilots[0].WorldMatrix : grid.WorldMatrix);
        }

        private void ReleaseSelfShipOverrides(IMyCubeGrid grid)
        {
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts != null)
            {
                var controllers = new List<IMyShipController>();
                gts.GetBlocksOfType(controllers, c => c.CubeGrid == grid);
                for (int i = 0; i < controllers.Count; i++)
                {
                    if (!controllers[i].GetValueBool("ControlGyros"))
                        controllers[i].SetValueBool("ControlGyros", true);
                }
            }

            if (gts != null)
            {
                var thrusters = new List<IMyThrust>();
                gts.GetBlocksOfType(thrusters, t => t.CubeGrid == grid);
                for (int i = 0; i < thrusters.Count; i++)
                {
                    thrusters[i].ThrustOverridePercentage = 0f;
                }
                var gyros = new List<IMyGyro>();
                gts.GetBlocksOfType(gyros, g => g.CubeGrid == grid);
                for (int i = 0; i < gyros.Count; i++)
                {
                    gyros[i].Pitch = 0f;
                    gyros[i].Yaw = 0f;
                    gyros[i].Roll = 0f;
                    gyros[i].GyroOverride = false;
                }
            }
        }
        // --- 60 Hz Self-Ship Autopilot Loop & Periodic Camera Charge Sync ---
        public override void UpdateAfterSimulation()
        {
            if (!MyAPIGateway.Session.IsServer || _navStates.Count == 0)
                return;
            _tickCounter++;

            // On local client/host: continuously cache panned camera pitch/yaw while looking through a camera
            var camCtrl = MyAPIGateway.Session?.CameraController as IMyCameraBlock;
            if (camCtrl != null && MyAPIGateway.Session?.Camera != null)
            {
                Vector3D viewForward = MyAPIGateway.Session.Camera.WorldMatrix.Forward;
                MatrixD invCamRot = MatrixD.Transpose(camCtrl.WorldMatrix.GetOrientation());
                Vector3D localLook = Vector3D.TransformNormal(viewForward, invCamRot);

                double coneLimit = camCtrl.RaycastConeLimit > 0 ? camCtrl.RaycastConeLimit : 45.0;
                _lastPannedCameraId = camCtrl.EntityId;
                _lastPannedPitchDeg = MathHelper.Clamp((float)MathHelper.ToDegrees(Math.Atan2(localLook.Y, -localLook.Z)), (float)-coneLimit, (float)coneLimit);
                _lastPannedYawDeg = MathHelper.Clamp((float)MathHelper.ToDegrees(Math.Atan2(-localLook.X, -localLook.Z)), (float)-coneLimit, (float)coneLimit);
                _lastPannedTick = _tickCounter;
            }

            if (!MyAPIGateway.Session.IsServer || _navStates.Count == 0)
                return;

            bool syncTick = (_tickCounter % 120 == 0);
            foreach (var kvp in _navStates)
            {
                var state = kvp.Value;
                if (!state.IsSelfMoving && !state.IsSelfStopping && !state.IsAligningToTarget) continue;
                var grid = MyAPIGateway.Entities.GetEntityById(state.GridEntityId) as IMyCubeGrid;
                if (grid == null || grid.MarkedForClose || grid.Physics == null || grid.IsStatic)
                {
                    state.IsSelfMoving = false;
                    state.IsSelfStopping = false;
                    state.IsAligningToTarget = false;
                    continue;
                }
                UpdateLockedTargetTracking(grid, state);
                if (state.IsSelfMoving)
                    UpdateSelfShipAutopilot(grid, state);
                else if (state.IsSelfStopping)
                    UpdateSelfShipSingleAxisStop(grid, state);
                else if (state.IsAligningToTarget)
                    UpdateSelfShipAlignTo(grid, state);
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
                UpdateSelfShipForwardCruise(grid, state);
                return;
            }
            if (state.FlightMode == SelfFlightMode.SingleAxis)
            {
                UpdateSelfShipSingleAxisAutopilot(grid, state);
                return;
            }

            if (!state.HasMyDestination)
            {
                state.IsSelfMoving = false;
                state.CachedAvoidanceDir = Vector3D.Zero;
                ReleaseSelfShipOverrides(grid);
                BroadcastNavSync();
                return;
            }

            Vector3D targetVel;
            Vector3D targetCenter = ResolveLiveDestination(state, out targetVel);
            bool isIntercept = (state.IsRammingStrike && state.IsTargetLocked && state.TrackedEntityId != 0);

            bool isOverridden;
            double standoff = GetEffectiveStandoffForGrid(grid.EntityId, out isOverridden);
            double myRadius = Math.Max(5.0, grid.WorldVolume.Radius);
            double targetRadius = GetTrackedEntityRadius(state);
            double safeStandoffDist = isIntercept ? 0.0 : (myRadius + targetRadius + Math.Max(25.0, standoff));

            Vector3D myPos = grid.GetPosition();
            Vector3D fromTarget = myPos - targetCenter;
            double centerDist = fromTarget.Length();
            Vector3D dirFromTarget = centerDist > 0.1
                ? (fromTarget / centerDist)
                : -Vector3D.Normalize(grid.WorldMatrix.Forward);

            // Standoff anchor point outside both ships' bounding spheres (or target center when ramming)
            Vector3D standoffAnchor = isIntercept ? targetCenter : (targetCenter + (dirFromTarget * safeStandoffDist));
            Vector3D currentVel = (Vector3D)grid.Physics.LinearVelocity;
            double relSpeedSq = (currentVel - targetVel).LengthSquared();
            double anchorDistSq = Vector3D.DistanceSquared(myPos, standoffAnchor);

            // Static target: stop and disengage once settled at standoffAnchor
            if (!isIntercept && state.TrackedEntityId == 0 && anchorDistSq <= 36.0 && relSpeedSq <= 2.25)
            {
                state.IsSelfMoving = false;
                state.CachedAvoidanceDir = Vector3D.Zero;
                ReleaseSelfShipOverrides(grid);
                BroadcastNavSync();
                return;
            }

            double maxSpeed = GetSelfMaxSpeed(grid);

            // Compute obstacle-free navigation waypoint toward standoffAnchor (bypassed automatically when IsRammingStrike is true)
            Vector3D navTarget = GetSelfNavigationTarget(grid, state, standoffAnchor);

            // Apply proportional lead prediction when intercepting a moving target
            if (isIntercept && targetVel.LengthSquared() > 0.25 && centerDist > 1.0)
            {
                Vector3D toTargetDir = (targetCenter - myPos) / centerDist;
                double closingRate = Math.Max(15.0, Vector3D.Dot(currentVel - targetVel, toTargetDir));
                double tGo = MathHelper.Clamp(centerDist / closingRate, 0.0, 15.0);
                navTarget = targetCenter + (targetVel * tGo);
            }

            Vector3D posError = navTarget - myPos;
            double distance = posError.Length();

            Vector3D desiredVel;
            if (isIntercept)
            {
                desiredVel = distance > 0.1 ? (posError / distance) * maxSpeed : Vector3D.Zero;
            }
            else
            {
                Vector3D desiredRelVel = Vector3D.Zero;
                if (distance > 1.5)
                {
                    double brakingSpeed = Math.Sqrt(2.0 * 4.5 * Math.Max(0.0, distance - 1.5));
                    double desiredRelSpeed = Math.Min(maxSpeed, brakingSpeed);
                    desiredRelVel = (posError / distance) * desiredRelSpeed;
                }

                desiredVel = targetVel + desiredRelVel;
                if (desiredVel.LengthSquared() > maxSpeed * maxSpeed)
                {
                    desiredVel = Vector3D.Normalize(desiredVel) * maxSpeed;
                }
            }

            Vector3D velError = desiredVel - currentVel;
            Vector3D desiredAccel = (velError * 2.5) - (Vector3D)grid.Physics.Gravity;
            Vector3D localForce = Vector3D.TransformNormal(desiredAccel * grid.Physics.Mass, MatrixD.Transpose(grid.WorldMatrix.GetOrientation()));

            ApplySelfLocalThrust(grid, localForce);

            // Always keep nose pointed at the tracked target center while pacing or intercepting
            Vector3D lookDir = (navTarget == standoffAnchor || isIntercept) ? (targetCenter - myPos) : posError;
            if (lookDir.LengthSquared() > 1.0)
                AlignSelfNoseToDirection(grid, lookDir);
        }

        private void UpdateSelfShipForwardCruise(IMyCubeGrid grid, GridNavState state)
        {
            double spdLimit = GetSelfMaxSpeed(grid);
            Vector3D cruiseDir = state.CruiseDirection.LengthSquared() > 0.1
                ? state.CruiseDirection
                : GetSelfReferenceMatrix(grid).Forward;

            if (state.FlightMode == SelfFlightMode.SingleAxis)
            {
                state.CruiseDirection = cruiseDir;
                Vector3D probeTarget = grid.GetPosition() + (cruiseDir * 1000.0);
                GetSelfNavigationTarget(grid, state, probeTarget);

                if (state.CachedAvoidanceDir != Vector3D.Zero)
                {
                    if (!state.IsAvoidingObstacle)
                    {
                        state.IsAvoidingObstacle = true;
                        state.IsCruiseAligning = false;
                        BroadcastNavSync();
                    }
                    ExecuteSingleAxisBurnAndCoast(grid, state.CachedAvoidanceDir * spdLimit, spdLimit, Vector3D.Zero);
                    return;
                }
                else if (state.IsAvoidingObstacle)
                {
                    state.IsAvoidingObstacle = false;
                    state.IsCruiseAligning = true;
                    state.CruiseAlignTicks = 0;
                    BroadcastNavSync();
                }

                ExecuteSingleAxisBurnAndCoast(grid, cruiseDir * spdLimit, spdLimit, Vector3D.Zero);

                if (state.IsCruiseAligning)
                {
                    Vector3D vel = (Vector3D)grid.Physics.LinearVelocity;
                    double fwdSpd = Vector3D.Dot(vel, cruiseDir);
                    double latSpd = (vel - (cruiseDir * fwdSpd)).Length();
                    bool burnDone = (fwdSpd >= spdLimit - 1.0) && (latSpd <= 0.75);
                    state.CruiseAlignTicks++;

                    if (burnDone)
                    {
                        state.CruiseAlignTicks++;
                        Vector3D fwd = GetSelfReferenceMatrix(grid).Forward;
                        bool aligned = Vector3D.Dot(fwd, cruiseDir) >= 0.990 && grid.Physics.AngularVelocity.LengthSquared() < 0.01;
                        if (aligned || state.CruiseAlignTicks >= 240)
                        {
                            state.IsCruiseAligning = false;
                            state.CruiseAlignTicks = 0;
                            ReleaseSelfGyros(grid);
                            BroadcastNavSync();
                        }
                        else AlignSelfNoseToDirection(grid, cruiseDir);
                    }
                }
                return;
            }

            SetSelfDampeners(grid, true);
            Vector3D fwdDir = GetSelfReferenceMatrix(grid).Forward;
            Vector3D velErr = (fwdDir * spdLimit) - (Vector3D)grid.Physics.LinearVelocity;
            Vector3D accel = (velErr * 2.5) - (Vector3D)grid.Physics.Gravity;
            ApplySelfLocalThrust(grid, Vector3D.TransformNormal(accel * grid.Physics.Mass, MatrixD.Transpose(grid.WorldMatrix.GetOrientation())));
        }

        private void UpdateSelfShipSingleAxisStop(IMyCubeGrid grid, GridNavState state)
        {
            Vector3D vel = (Vector3D)grid.Physics.LinearVelocity;
            double speedSq = vel.LengthSquared();

            // 1. Complete stop reached (< 0.05 m/s across all axes): release overrides and finish
            if (speedSq <= 0.0025)
            {
                state.IsSelfStopping = false;
                state.CachedAvoidanceDir = Vector3D.Zero;
                ReleaseSelfShipOverrides(grid);
                SetSelfDampeners(grid, true);
                BroadcastNavSync();
                return;
            }

            // 2. Micro-drift phase (< 0.5 m/s): enable dampeners and align dominant thruster axis
            //    against each remaining orthogonal component one by one so native dampeners zero them out
            if (speedSq <= 0.25)
            {
                Vector3D localAxis; float maxNewtons;
                var thrusters = GetSelfDominantAxisThrusters(grid, out localAxis, out maxNewtons);
                SetSelfPrimaryThrustOverride(grid, thrusters, 0f);
                SetSelfDampeners(grid, true);

                // Decompose remaining velocity along grid basis vectors (Forward, Up, Left)
                MatrixD wm = grid.WorldMatrix;
                Vector3D[] basisAxes = new[] { wm.Forward, wm.Up, wm.Left };
                Vector3D targetBrakeDir = Vector3D.Zero;
                double largestComp = 0.03; // Ignore components already < 0.03 m/s

                for (int i = 0; i < 3; i++)
                {
                    double comp = Vector3D.Dot(vel, basisAxes[i]);
                    if (Math.Abs(comp) > largestComp)
                    {
                        largestComp = Math.Abs(comp);
                        // Dominant thruster pushes along +thrustDir, so point +thrustDir opposite to +comp * basisAxes[i]
                        targetBrakeDir = (comp > 0.0) ? -basisAxes[i] : basisAxes[i];
                    }
                }

                if (targetBrakeDir.LengthSquared() > 0.5)
                {
                    Vector3D worldThrustDir = Vector3D.Normalize(Vector3D.TransformNormal(localAxis, wm.GetOrientation()));
                    Vector3D noseFwd = GetSelfReferenceMatrix(grid).Forward;
                    if (Vector3D.Dot(worldThrustDir, noseFwd) > 0.9)
                        AlignSelfNoseToDirection(grid, targetBrakeDir);
                    else
                        AlignSelfThrustAxisToDirection(grid, worldThrustDir, targetBrakeDir);
                }
                else
                {
                    ReleaseSelfGyros(grid);
                }
                return;
            }

            // 3. High-speed braking phase (> 0.5 m/s): standard single-axis retrograde burn
            ExecuteSingleAxisBurnAndCoast(grid, Vector3D.Zero, GetSelfMaxSpeed(grid), Vector3D.Zero);
        }

        private void ReleaseSelfGyros(IMyCubeGrid grid)
        {
            var gyros = new List<IMyGyro>();
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts != null)
            {
                var controllers = new List<IMyShipController>();
                gts.GetBlocksOfType(controllers, c => c.CubeGrid == grid);
                for (int i = 0; i < controllers.Count; i++)
                {
                    if (!controllers[i].GetValueBool("ControlGyros"))
                        controllers[i].SetValueBool("ControlGyros", true);
                }

                gts.GetBlocksOfType(gyros, g => g.CubeGrid == grid);
                for (int i = 0; i < gyros.Count; i++)
                {
                    gyros[i].Pitch = 0f;
                    gyros[i].Yaw = 0f;
                    gyros[i].Roll = 0f;
                    gyros[i].GyroOverride = false;
                }
            }
        }


        private double GetSelfMaxSpeed(IMyCubeGrid grid)
        {
            var rcs = new List<IMyRemoteControl>();
            MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid)?.GetBlocksOfType(rcs, r => r.CubeGrid == grid && r.IsFunctional);
            return (rcs.Count > 0 && rcs[0].SpeedLimit > 0f) ? rcs[0].SpeedLimit : 100.0;
        }

        private void UpdateSelfShipSingleAxisAutopilot(IMyCubeGrid grid, GridNavState state)
        {
            if (grid.Physics != null)
            {
                if (!grid.Physics.IsActive)
                    grid.Physics.Activate();
                if (grid.Physics.LinearVelocity.LengthSquared() < 0.001 && grid.Physics.AngularVelocity.LengthSquared() < 0.001)
                    grid.Physics.AddForce(MyPhysicsForceType.APPLY_WORLD_IMPULSE_AND_WORLD_ANGULAR_IMPULSE, grid.WorldMatrix.Forward * 1.0, null, null);
            }

            Vector3D tgtVel, tgtPos = ResolveLiveDestination(state, out tgtVel);
            bool isIntercept = (state.IsRammingStrike && state.IsTargetLocked && state.TrackedEntityId != 0);

            bool hasOverride;
            double standoff = Math.Max(5.0, grid.WorldVolume.Radius) + GetTrackedEntityRadius(state) + Math.Max(25.0, GetEffectiveStandoffForGrid(grid.EntityId, out hasOverride));
            Vector3D pos = grid.GetPosition(), offset = pos - tgtPos;
            bool isScanPoint = !isIntercept && state.LastScan != null && state.LastScan.HasData
                && Vector3D.DistanceSquared(state.MyDestination, state.LastScan.HitPosition) < 25.0;
            double clearDist = isIntercept
                ? 0.0
                : ((!isScanPoint) ? Math.Max(15.0, GetEffectiveStandoffForGrid(grid.EntityId, out hasOverride)) : standoff);

            Vector3D awayDir = offset.LengthSquared() > 0.01
                ? Vector3D.Normalize(offset)
                : -Vector3D.Normalize(GetSelfReferenceMatrix(grid).Forward);
            Vector3D stopPoint = isIntercept ? tgtPos : (tgtPos + (awayDir * clearDist));

            Vector3D curVel = (Vector3D)grid.Physics.LinearVelocity;
            Vector3D relVel = curVel - tgtVel;

            if (state.IsCruiseAligning)
            {
                state.IsCruiseAligning = false;
                BroadcastNavSync();
            }

            Vector3D toStop = stopPoint - pos;
            double remDist = toStop.Length();
            Vector3D stopDir = remDist > 0.01 ? (toStop / remDist) : Vector3D.Normalize(grid.WorldMatrix.Forward);

            // Static target arrival: hand off to orthogonal basis stop when inside arrival radius & < 0.5 m/s
            double arrivalRadius = isScanPoint ? 250.0 : 150.0;
            if (!isIntercept && remDist <= arrivalRadius && relVel.LengthSquared() <= 0.25)
            {
                state.IsSelfMoving = false;
                state.IsSelfStopping = true;
                state.CachedAvoidanceDir = Vector3D.Zero;
                BroadcastNavSync();
                return;
            }

            Vector3D axis; float newtons;
            GetSelfDominantAxisThrusters(grid, out axis, out newtons);
            double accel = Math.Max(0.5, (newtons / grid.Physics.Mass) - ((Vector3D)grid.Physics.Gravity).Length());
            double capSpeed = GetSelfMaxSpeed(grid);

            // Lead calculation for moving-target intercept
            Vector3D aimPoint = stopPoint;
            if (isIntercept && tgtVel.LengthSquared() > 0.25)
            {
                double closingRate = Math.Max(15.0, Vector3D.Dot(relVel, stopDir));
                double tGo = MathHelper.Clamp(remDist / closingRate, 0.0, 15.0);
                aimPoint = tgtPos + (tgtVel * tGo);
            }

            double approachSpd = Math.Max(0.0, Vector3D.Dot(relVel, stopDir));
            double turnLead = (approachSpd * 24.0) + 150.0;
            double brakeDist = isIntercept ? 0.0 : (((approachSpd * approachSpd) / (2.0 * accel)) * 1.80 + turnLead);

            Vector3D navPt = (!isIntercept && remDist > brakeDist)
                ? GetSelfNavigationTarget(grid, state, aimPoint)
                : aimPoint;
            if (!isIntercept && remDist <= brakeDist)
                state.CachedAvoidanceDir = Vector3D.Zero;

            Vector3D toNav = navPt - pos;
            double navDist = toNav.Length();
            Vector3D navDir = navDist > 0.01 ? (toNav / navDist) : stopDir;
            bool dodging = (!isIntercept && navPt != aimPoint);
            bool braking = !isIntercept && ((remDist <= brakeDist) || (remDist <= arrivalRadius));

            // Coasting deadband: glide silently when on course (for moving targets, keep active guidance inside 800m)
            double minCoastDist = isIntercept ? 800.0 : (brakeDist + 80.0);
            if (!dodging && !braking && remDist > minCoastDist)
            {
                double curSpeed = curVel.Length();
                if (curSpeed >= capSpeed - 1.5)
                {
                    double courseDot = Vector3D.Dot(curVel / curSpeed, navDir);
                    if (courseDot >= 0.9985)
                    {
                        Vector3D cAxis; float cNewtons;
                        var idleThrusters = GetSelfDominantAxisThrusters(grid, out cAxis, out cNewtons);
                        SetSelfPrimaryThrustOverride(grid, idleThrusters, 0f);
                        ReleaseSelfGyros(grid);
                        return;
                    }
                }
            }

            Vector3D goalVel;
            if (braking)
            {
                goalVel = tgtVel;
            }
            else if (dodging)
            {
                goalVel = tgtVel + (navDir * Math.Min(capSpeed, 25.0));
            }
            else if (isIntercept)
            {
                // Full-speed intercept vector along lead-predicted aim point
                goalVel = navDir * capSpeed;
            }
            else
            {
                goalVel = tgtVel + (navDir * capSpeed);
            }

            if (goalVel.LengthSquared() > capSpeed * capSpeed)
                goalVel = Vector3D.Normalize(goalVel) * capSpeed;

            Vector3D lookVec = (aimPoint - pos).LengthSquared() > 1.0 ? (aimPoint - pos) : navDir * 100.0;
            ExecuteSingleAxisBurnAndCoast(grid, goalVel, capSpeed, lookVec);
        }

        private void ExecuteSingleAxisBurnAndCoast(IMyCubeGrid grid, Vector3D goalVel, double capSpeed, Vector3D lookDir)
        {
            SetSelfDampeners(grid, false);
            Vector3D axis; float newtons;
            var thrusters = GetSelfDominantAxisThrusters(grid, out axis, out newtons);
            if (thrusters.Count == 0 || newtons <= 0f) return;

            Vector3D thrustDir = Vector3D.Normalize(Vector3D.TransformNormal(axis, grid.WorldMatrix.GetOrientation()));
            Vector3D curVel = (Vector3D)grid.Physics.LinearVelocity;
            Vector3D grav = (Vector3D)grid.Physics.Gravity;
            double accel = Math.Max(0.5, (newtons / grid.Physics.Mass) - grav.Length());

            Vector3D errVel = goalVel - curVel;
            bool zeroG = grav.LengthSquared() < 0.01;
            double goalSpd = goalVel.Length();
            bool coasting = false;
            if (goalSpd > 1.0 && zeroG)
            {
                Vector3D goalDir = goalVel / goalSpd;
                double fwdSpd = Vector3D.Dot(curVel, goalDir);
                double sideSpd = (curVel - (goalDir * fwdSpd)).Length();
                coasting = (fwdSpd >= goalSpd - 1.5) && (sideSpd <= 2.5);
            }
            bool matchedGoal = errVel.LengthSquared() <= 0.04 && zeroG;

            if (coasting || matchedGoal)
            {
                SetSelfPrimaryThrustOverride(grid, thrusters, 0f);
                ReleaseSelfGyros(grid);
                return;
            }

            // During retrograde braking (goalSpd <= 0.01), ignore tiny lateral drift (< 2.5 m/s) so ship never flips 90° mid-brake
            if (goalSpd <= 0.01 && zeroG && curVel.LengthSquared() > 4.0)
            {
                Vector3D velDir = Vector3D.Normalize(curVel);
                double alongVel = Vector3D.Dot(errVel, velDir);
                Vector3D sideErr = errVel - (velDir * alongVel);
                if (sideErr.LengthSquared() < 6.25)
                    errVel = velDir * alongVel;
            }

            Vector3D burnVec = errVel - grav;
            Vector3D burnDir = burnVec.LengthSquared() > 1e-4 ? Vector3D.Normalize(burnVec) : thrustDir;
            double alignDot = Vector3D.Dot(thrustDir, burnDir);

            Vector3D noseFwd = GetSelfReferenceMatrix(grid).Forward;
            if (Vector3D.Dot(thrustDir, noseFwd) > 0.9)
                AlignSelfNoseToDirection(grid, burnDir);
            else
                AlignSelfThrustAxisToDirection(grid, thrustDir, burnDir);

            double requiredAlignDot = (goalSpd <= 0.01) ? 0.985 : 0.998;
            float throttle = alignDot > requiredAlignDot
                ? MathHelper.Clamp((float)(burnVec.Length() / accel), 0.15f, 1.0f)
                : 0f;
            SetSelfPrimaryThrustOverride(grid, thrusters, throttle);
        }

        private List<IMyThrust> GetSelfDominantAxisThrusters(IMyCubeGrid grid, out Vector3D bestLocalAccelDir, out float bestAxisThrust)
        {
            var allThrusters = new List<IMyThrust>();
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts != null)
                gts.GetBlocksOfType(allThrusters, t => t.CubeGrid == grid && t.IsFunctional && t.Enabled);

            Vector3D cockpitWorldFwd = GetSelfReferenceMatrix(grid).Forward;
            Vector3D cockpitLocalFwd = Vector3D.TransformNormal(cockpitWorldFwd, MatrixD.Transpose(grid.WorldMatrix.GetOrientation()));
            Vector3I preferredGridDir = Base6Directions.GetClosestDirection(cockpitLocalFwd) != Base6Directions.Direction.Forward
                ? Base6Directions.GetIntVector(Base6Directions.GetClosestDirection(cockpitLocalFwd))
                : Vector3I.Forward;

            Vector3I[] cardinalDirs = new[]
            {
                Vector3I.Forward, Vector3I.Backward,
                Vector3I.Up, Vector3I.Down,
                Vector3I.Left, Vector3I.Right
            };
            float[] dirThrust = new float[6];
            int preferredIdx = 0;
            for (int d = 0; d < 6; d++)
            {
                if (cardinalDirs[d] == preferredGridDir)
                    preferredIdx = d;
            }

            for (int i = 0; i < allThrusters.Count; i++)
            {
                Vector3I accelDir = -Base6Directions.GetIntVector(allThrusters[i].Orientation.Forward);
                for (int d = 0; d < 6; d++)
                {
                    if (cardinalDirs[d] == accelDir)
                    {
                        dirThrust[d] += allThrusters[i].MaxEffectiveThrust;
                        break;
                    }
                }
            }

            int bestIdx = preferredIdx;
            bestAxisThrust = dirThrust[preferredIdx];

            // Only pick a non-cockpit-forward axis if the ship has no forward-pushing thrusters
            if (bestAxisThrust <= 0f)
            {
                for (int d = 0; d < 6; d++)
                {
                    if (dirThrust[d] > bestAxisThrust)
                    {
                        bestAxisThrust = dirThrust[d];
                        bestIdx = d;
                    }
                }
            }

            Vector3I winningDir = cardinalDirs[bestIdx];
            bestLocalAccelDir = new Vector3D(winningDir.X, winningDir.Y, winningDir.Z);
            var result = new List<IMyThrust>();
            for (int i = 0; i < allThrusters.Count; i++)
            {
                Vector3I accelDir = -Base6Directions.GetIntVector(allThrusters[i].Orientation.Forward);
                if (accelDir == winningDir)
                    result.Add(allThrusters[i]);
            }
            return result;
        }

        private void SetSelfPrimaryThrustOverride(IMyCubeGrid grid, List<IMyThrust> primaryThrusters, float overridePercent)
        {
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts == null) return;
            var allThrusters = new List<IMyThrust>();
            gts.GetBlocksOfType(allThrusters, t => t.CubeGrid == grid);
            for (int i = 0; i < allThrusters.Count; i++)
                allThrusters[i].ThrustOverridePercentage = 0f;
            for (int i = 0; i < primaryThrusters.Count; i++)
                primaryThrusters[i].ThrustOverridePercentage = overridePercent;
        }

        private void AlignSelfNoseToDirection(IMyCubeGrid grid, Vector3D worldDir)
        {
            if (worldDir.LengthSquared() < 1e-6) return;
            MatrixD refMat = GetSelfReferenceMatrix(grid);
            AlignSelfThrustAxisToDirection(grid, refMat.Forward, Vector3D.Normalize(worldDir));
        }

        private void AlignSelfThrustAxisToDirection(IMyCubeGrid grid, Vector3D curAxis, Vector3D tgtAxis)
        {
            var termSys = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (termSys == null) return;

            var gyroList = new List<IMyGyro>();
            termSys.GetBlocksOfType(gyroList, g => g.CubeGrid == grid && g.IsFunctional);
            if (gyroList.Count == 0) return;

            Vector3D upRef = Math.Abs(Vector3D.Dot(curAxis, grid.WorldMatrix.Up)) > 0.95 ? grid.WorldMatrix.Right : grid.WorldMatrix.Up;
            MatrixD frame = MatrixD.CreateWorld(grid.GetPosition(), curAxis, upRef);
            MatrixD invRot = MatrixD.Transpose(frame.GetOrientation());
            Vector3D locTgt = Vector3D.TransformNormal(tgtAxis, invRot);

            double pitchRad = Math.Atan2(locTgt.Y, -locTgt.Z);
            double yawRad = Math.Atan2(-locTgt.X, -locTgt.Z);
            Vector3D locSpin = Vector3D.TransformNormal(grid.Physics != null ? (Vector3D)grid.Physics.AngularVelocity : Vector3D.Zero, invRot);

            // Exponential-style power curve: max torque near 180° (pi rad), gentle micro-creep near 0°
            double pDrive = Math.Sign(pitchRad) * Math.Pow(Math.Min(1.0, Math.Abs(pitchRad) / 1.4), 1.65) * 2.2 - (locSpin.X * 1.15);
            double yDrive = Math.Sign(yawRad) * Math.Pow(Math.Min(1.0, Math.Abs(yawRad) / 1.4), 1.65) * 2.2 - (locSpin.Y * 1.15);
            double rDrive = -locSpin.Z * 1.15;

            Vector3D worldTorque = Vector3D.TransformNormal(new Vector3D(pDrive, yDrive, rDrive), frame.GetOrientation());
            for (int i = 0; i < gyroList.Count; i++)
            {
                var gyro = gyroList[i];
                if (!gyro.Enabled) continue;
                Vector3D gLocal = Vector3D.TransformNormal(worldTorque, MatrixD.Transpose(gyro.WorldMatrix.GetOrientation()));
                gyro.GyroOverride = true;
                gyro.Pitch = MathHelper.Clamp((float)(-gLocal.X), -1.0f, 1.0f);
                gyro.Yaw = MathHelper.Clamp((float)(-gLocal.Y), -1.0f, 1.0f);
                gyro.Roll = MathHelper.Clamp((float)(-gLocal.Z), -1.0f, 1.0f);
            }
        }

        private void SetSelfDampeners(IMyCubeGrid grid, bool enabled)
        {
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts == null) return;
            var ctrls = new List<IMyShipController>();
            gts.GetBlocksOfType(ctrls, c => c.CubeGrid == grid && c.IsFunctional);
            for (int i = 0; i < ctrls.Count; i++)
            {
                if (ctrls[i].DampenersOverride != enabled)
                    ctrls[i].DampenersOverride = enabled;
            }
        }

        private Vector3D GetSelfNavigationTarget(IMyCubeGrid grid, GridNavState state, Vector3D originalTargetPos)
        {
            if (grid?.Physics == null || state.IsRammingStrike)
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

            bool isScanTick = ((_tickCounter + (int)(Math.Abs(grid.EntityId) % 10)) % 10) == 0;
            if (isScanTick)
            {
                double maxObstacleDist = Vector3D.Distance(grid.GetPosition(), originalTargetPos) + 10.0;
                Vector3D avoidDir = ComputeSelfObstacleAvoidanceDirection(grid, vel, speed, clearance, state.TrackedEntityId, state.FlightMode == SelfFlightMode.SingleAxis);
                if (avoidDir != Vector3D.Zero)
                {
                    state.CachedAvoidanceDir = avoidDir;
                    // Hold avoidance vector for 4 seconds (240 ticks) so Single-Axis ships have time to flip and burn clear
                    state.AvoidanceExpireTick = _tickCounter + 240;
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

        private Vector3D ComputeSelfObstacleAvoidanceDirection(IMyCubeGrid grid, Vector3D vel, double speed, double clearance, long ignoreEntityId = 0, bool isSingleAxis = false)
        {
            var settings = GridCommsNetworkManager.Settings;
            double lookAheadSec = (settings != null && settings.ObstacleLookAheadSeconds >= 1.0)
                ? settings.ObstacleLookAheadSeconds
                : 8.0;
            bool avoidGrids = settings != null && settings.AvoidFriendlyGrids;

            double shipRadius = Math.Max(5.0, grid.WorldVolume.Radius);

            // Compute actual dominant-axis acceleration so stopping distance scales with ship mass & thrust
            double maxAccel = 5.0;
            if (grid.Physics != null && grid.Physics.Mass > 0f)
            {
                Vector3D domThrustAxis;
                float totalNewtons;
                GetSelfDominantAxisThrusters(grid, out domThrustAxis, out totalNewtons);
                if (totalNewtons > 1.0f)
                    maxAccel = Math.Max(1.0, totalNewtons / grid.Physics.Mass);
            }
            // Stopping distance + reaction buffer (Single-Axis needs extra time to rotate 90-180 deg before burning)
            double flipBufferSec = isSingleAxis ? 4.5 : 1.5;
            double stoppingDist = ((speed * speed) / (2.0 * maxAccel)) + (speed * flipBufferSec);
            double baseLookAhead = Math.Max(speed * lookAheadSec, stoppingDist);
            double lookAhead = MathHelper.Clamp(baseLookAhead, shipRadius + clearance + 120.0, 1500.0);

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
                    if (hitGrid != null && !hitGrid.MarkedForClose && !hitGrid.IsSameConstructAs(grid)
                        && (ignoreEntityId == 0 || hitGrid.EntityId != ignoreEntityId))
                    {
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

            if (isSingleAxis)
                return Vector3D.Normalize(lateralNormal * 0.95 - fwdDir * 0.30);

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
                else if (push.Z > 0.5) maxB += eff;
                else if (push.Z < -0.5) maxF += eff;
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

        public void ToggleRemoteGridFlightMode(IMyCubeGrid grid)
        {
            if (grid == null) return;
            var navState = GetOrCreateNavState(grid.EntityId);
            navState.FlightMode = navState.FlightMode == SelfFlightMode.Standard
                ? SelfFlightMode.SingleAxis
                : SelfFlightMode.Standard;
            _playerShipFlightModes[grid.EntityId] = navState.FlightMode;
            SavePlayerShipSettingsToLocalStorage();
            BroadcastNavSync();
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
                    _playerShipFlightModes.Clear();
                    if (data?.ShipStandoffs != null)
                    {
                        foreach (var entry in data.ShipStandoffs)
                        {
                            if (entry.GridEntityId == 0)
                                continue;

                            if (entry.StandoffMeters > 0.0)
                                _playerShipStandoffs[entry.GridEntityId] = entry.StandoffMeters;

                            _playerShipFlightModes[entry.GridEntityId] = entry.FlightMode;

                            GridNavState existing;
                            if (_navStates.TryGetValue(entry.GridEntityId, out existing))
                                existing.FlightMode = entry.FlightMode;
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
                var allGridIds = new HashSet<long>(_playerShipStandoffs.Keys);
                foreach (var id in _playerShipFlightModes.Keys)
                    allGridIds.Add(id);

                var data = new PlayerShipSettingsSaveData();
                foreach (var gridId in allGridIds)
                {
                    double standoff;
                    _playerShipStandoffs.TryGetValue(gridId, out standoff);

                    SelfFlightMode flightMode;
                    if (!_playerShipFlightModes.TryGetValue(gridId, out flightMode))
                        flightMode = SelfFlightMode.Standard;

                    data.ShipStandoffs.Add(new PlayerShipStandoffEntry
                    {
                        GridEntityId = gridId,
                        StandoffMeters = standoff,
                        FlightMode = flightMode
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