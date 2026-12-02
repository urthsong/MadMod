using VRage.ModAPI;
using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Interfaces;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.Utils;
using VRageMath;

namespace MadMod
{
    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class DroneFleetController : MySessionComponentBase
    {
        public static DroneFleetController Instance { get; private set; }
        public const string DroneCommandChannel = "DRONE_CMD";
        private const string DroneSaveFileName = "MadModDroneStates.xml";
        private const ushort FleetSyncChannelId = 49282;

        public static event Action OnFleetStateUpdated;

        private readonly Dictionary<long, DroneState> _droneStates = new Dictionary<long, DroneState>();
        private int _tickCounter;

        public override void LoadData()
        {
            try
            {
                Instance = this;
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(FleetSyncChannelId, OnFleetSyncReceived);

                if (MyAPIGateway.Session.IsServer)
                {
                    LoadDroneStatesFromWorldStorage();
                }
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Exception in DroneFleetController.LoadData: {ex}");
                MyAPIGateway.Utilities.InvokeOnGameThread(() =>
{
    throw new ModCrashedException(ex, ModContext);
});
            }
        }

        public override void BeforeStart()
        {
            if (MyAPIGateway.Session.IsServer && GridCommsSession.Instance != null)
            {
                GridCommsSession.Instance.OnPacketDelivered += OnGridPacketDelivered;
            }
            else if (!MyAPIGateway.Session.IsServer)
            {
                MyAPIGateway.Multiplayer.SendMessageToServer(FleetSyncChannelId, new byte[] { 1 }, reliable: true);
            }
        }

        public override void SaveData()
        {
            if (MyAPIGateway.Session != null && MyAPIGateway.Session.IsServer)
            {
                SaveDroneStatesToWorldStorage();
            }
        }

        protected override void UnloadData()
        {
            try
            {
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(FleetSyncChannelId, OnFleetSyncReceived);

                if (MyAPIGateway.Session != null && MyAPIGateway.Session.IsServer && GridCommsSession.Instance != null)
                {
                    GridCommsSession.Instance.OnPacketDelivered -= OnGridPacketDelivered;
                }
                _droneStates.Clear();
                OnFleetStateUpdated = null;
                Instance = null;
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Exception in DroneFleetController.UnloadData: {ex}");
            }
            finally
            {
                Instance = null;
            }
        }

        public string GetStatusBadge(long targetGridId, long commandGridId)
        {
            DroneState state;
            bool hasState = _droneStates.TryGetValue(targetGridId, out state);

            bool isSubLeader = false;
            foreach (var kvp in _droneStates)
            {
                if (kvp.Value.LeaderGridId == targetGridId)
                {
                    isSubLeader = true;
                    break;
                }
            }

            if (!hasState)
                return isSubLeader ? "[LEAD]" : "";

            if (state.IsInCombatOverride)
                return isSubLeader ? "[LEAD|COMBAT]" : "[COMBAT]";

            if (!state.PropulsionEnabled)
                return isSubLeader ? "[LEAD|HOLD]" : "[HOLD]";

            string orderTag;
            switch (state.CurrentOrder)
            {
                case DroneOrderType.FollowLeader: orderTag = "FOLLOW"; break;
                case DroneOrderType.Coast: orderTag = "COAST"; break;
                case DroneOrderType.ReturnHome: orderTag = "HOME"; break;
                case DroneOrderType.Patrol: orderTag = "PATROL"; break;
                default:
                    if (state.LeaderGridId == 0)
                        return isSubLeader ? "[LEAD]" : "";
                    orderTag = (state.LeaderGridId == commandGridId) ? "LINKED" : "OTHER-LDR";
                    break;
            }

            return isSubLeader ? $"[LEAD|{orderTag}]" : $"[{orderTag}]";
        }

        private void OnFleetSyncReceived(ushort handlerId, byte[] rawBytes, ulong senderSteamId, bool isFromServer)
        {
            if (rawBytes == null || rawBytes.Length == 0) return;

            if (MyAPIGateway.Session.IsServer && !isFromServer)
            {
                SendFleetSyncToClient(senderSteamId);
                return;
            }

            if (isFromServer && !MyAPIGateway.Session.IsServer)
            {
                try
                {
                    var syncPacket = MyAPIGateway.Utilities.SerializeFromBinary<DroneFleetSyncPacket>(rawBytes);
                    _droneStates.Clear();
                    if (syncPacket?.Entries != null)
                    {
                        foreach (var e in syncPacket.Entries)
                        {
                            _droneStates[e.DroneGridId] = new DroneState
                            {
                                DroneGridId = e.DroneGridId,
                                LeaderGridId = e.LeaderGridId,
                                CurrentOrder = e.CurrentOrder,
                                IsInCombatOverride = e.IsInCombatOverride,
                                SyncedWaypointCount = e.PatrolWaypointCount,
                                SyncedSpeed = e.SpeedMetersPerSec,
                                SyncedPowerPercent = e.PowerPercent,
                                SyncedHydrogenPercent = e.HydrogenPercent,
                                SyncedIntegrityPercent = e.HullIntegrityPercent
                            };
                        }
                    }
                    OnFleetStateUpdated?.Invoke();
                }
                catch { }
            }
        }

        public int GetPatrolWaypointCount(long targetGridId)
        {
            DroneState state;
            if (!_droneStates.TryGetValue(targetGridId, out state))
                return 0;

            if (MyAPIGateway.Session != null && MyAPIGateway.Session.IsServer)
                return state.PatrolWaypoints != null ? state.PatrolWaypoints.Count : 0;

            return state.SyncedWaypointCount;
        }

        public int GetMaxSubordinateWaypointCount(long leaderGridId)
        {
            int maxCount = 0;
            bool isServer = MyAPIGateway.Session != null && MyAPIGateway.Session.IsServer;

            foreach (var kvp in _droneStates)
            {
                if (kvp.Value.LeaderGridId != leaderGridId) continue;
                int count = isServer
                    ? (kvp.Value.PatrolWaypoints != null ? kvp.Value.PatrolWaypoints.Count : 0)
                    : kvp.Value.SyncedWaypointCount;

                if (count > maxCount)
                    maxCount = count;
            }
            return maxCount;
        }


        private void BroadcastFleetSyncToAllClients()
        {
            if (!MyAPIGateway.Session.IsServer) return;

            byte[] bytes = SerializeFleetSyncPacket();
            var players = new List<IMyPlayer>();
            MyAPIGateway.Players.GetPlayers(players);

            foreach (var p in players)
            {
                if (!p.IsBot && p.SteamUserId != MyAPIGateway.Multiplayer.MyId)
                {
                    MyAPIGateway.Multiplayer.SendMessageTo(FleetSyncChannelId, bytes, p.SteamUserId, reliable: true);
                }
            }
        }

        private void SendFleetSyncToClient(ulong steamId)
        {
            byte[] bytes = SerializeFleetSyncPacket();
            MyAPIGateway.Multiplayer.SendMessageTo(FleetSyncChannelId, bytes, steamId, reliable: true);
        }

        private byte[] SerializeFleetSyncPacket()
        {
            var packet = new DroneFleetSyncPacket();
            foreach (var kvp in _droneStates)
            {
                IMyEntity ent;
                float spd = 0f, pwr = 100f, h2 = -1f, hull = 100f;
                if (MyAPIGateway.Entities.TryGetEntityById(kvp.Value.DroneGridId, out ent) && !ent.MarkedForClose)
                {
                    var g = ent as IMyCubeGrid;
                    if (g != null)
                    {
                        SampleGridTelemetry(g, out spd, out pwr, out h2, out hull);
                    }
                }

                kvp.Value.SyncedSpeed = spd;
                kvp.Value.SyncedPowerPercent = pwr;
                kvp.Value.SyncedHydrogenPercent = h2;
                kvp.Value.SyncedIntegrityPercent = hull;

                packet.Entries.Add(new DroneSyncEntry
                {
                    DroneGridId = kvp.Value.DroneGridId,
                    LeaderGridId = kvp.Value.LeaderGridId,
                    CurrentOrder = kvp.Value.CurrentOrder,
                    IsInCombatOverride = kvp.Value.IsInCombatOverride,
                    PatrolWaypointCount = kvp.Value.PatrolWaypoints?.Count ?? 0,
                    SpeedMetersPerSec = spd,
                    PowerPercent = pwr,
                    HydrogenPercent = h2,
                    HullIntegrityPercent = hull
                });
            }
            return MyAPIGateway.Utilities.SerializeToBinary(packet);
        }

        private void OnGridPacketDelivered(IMyCubeGrid receivingGrid, NetworkPacket packet)
        {
            if (!MyAPIGateway.Session.IsServer || packet.Channel != DroneCommandChannel)
                return;

            var netPacket = packet.Payload as CommsNetPacket;
            if (netPacket?.BinaryPayload == null)
                return;

            DroneCommandPayload cmd;
            try
            {
                cmd = MyAPIGateway.Utilities.SerializeFromBinary<DroneCommandPayload>(netPacket.BinaryPayload);
            }
            catch
            {
                return;
            }

            if (cmd == null) return;

            if (cmd.TargetDroneGridId != 0)
            {
                if (cmd.TargetDroneGridId != receivingGrid.EntityId)
                    return;
            }
            else if (cmd.Order != DroneOrderType.AssignLeader)
            {
                DroneState existingState;
                if (!_droneStates.TryGetValue(receivingGrid.EntityId, out existingState) ||
                    existingState.LeaderGridId != cmd.LeaderGridId)
                {
                    return;
                }
            }

            if (receivingGrid.BigOwners == null || receivingGrid.BigOwners.Count == 0)
                return;

            long droneOwner = receivingGrid.BigOwners[0];
            if (droneOwner != packet.SenderOwnerId)
            {

                var relation = GetGridRelationToPlayer(receivingGrid, packet.SenderOwnerId);

                if (relation != MyRelationsBetweenPlayerAndBlock.Friends && relation != MyRelationsBetweenPlayerAndBlock.Owner)
                {
                    var senderFaction = MyAPIGateway.Session.Factions.TryGetPlayerFaction(packet.SenderOwnerId);
                    var droneFaction = MyAPIGateway.Session.Factions.TryGetPlayerFaction(droneOwner);
                    if (senderFaction == null || senderFaction != droneFaction)
                        return;
                }

            }

            ExecuteDroneOrder(receivingGrid, cmd);
        }

        public void ExecuteDroneOrder(IMyCubeGrid droneGrid, DroneCommandPayload cmd)
        {
            if (droneGrid == null || droneGrid.MarkedForClose) return;

            DroneState state;
            if (!_droneStates.TryGetValue(droneGrid.EntityId, out state))
            {
                state = new DroneState { DroneGridId = droneGrid.EntityId };
                _droneStates[droneGrid.EntityId] = state;
            }
            var Block = GetFirstFunctionalBlock<IMyFlightMovementBlock>(droneGrid);
            var moveBlock = GetFirstFunctionalBlock<IMyFlightMovementBlock>(droneGrid);
            var offensiveBlock = GetFirstFunctionalBlock<IMyOffensiveCombatBlock>(droneGrid);
            var defensiveBlock = GetFirstFunctionalBlock<IMyDefensiveCombatBlock>(droneGrid);

            switch (cmd.Order)
            {
                case DroneOrderType.AssignLeader:
                    if (cmd.LeaderGridId == 0 || cmd.LeaderGridId == droneGrid.EntityId)
                        return;
                    if (WouldCreateCycle(droneGrid.EntityId, cmd.LeaderGridId))
                        return;

                    state.LeaderGridId = cmd.LeaderGridId;
                    state.HasFormationOffset = false;
                    if (cmd.HomePosition != Vector3D.Zero)
                    {
                        state.HomePosition = cmd.HomePosition;
                        state.HasHomePosition = true;
                    }
                    break;
                case DroneOrderType.UnassignLeader:
                    state.LeaderGridId = 0;
                    state.HasFormationOffset = false;
                    state.CurrentOrder = DroneOrderType.None;
                    state.IsInCombatOverride = false;
                    ReleaseAllFlightOverrides(droneGrid);
                    SetGridDampeners(droneGrid, true);
                    break;
                case DroneOrderType.SetFormationOffset:
                    if (state.LeaderGridId == 0) return;
                    CaptureFormationOffset(droneGrid, state);
                    break;
                case DroneOrderType.ApplyFormationPreset:
                    ApplyPresetToSubordinates(cmd.LeaderGridId, cmd.Preset, cmd.TargetDroneGridId);
                    break;
                case DroneOrderType.FollowLeader:
                    if (state.LeaderGridId == 0) return;
                    state.IsInCombatOverride = false;
                    state.PropulsionEnabled = true;
                    SetAiBlockState(offensiveBlock, false);
                    SetAiBlockState(defensiveBlock, false);
                    SetAiBlockState(moveBlock, false);
                    SetGridDampeners(droneGrid, true);
                    if (!state.HasFormationOffset)
                        CaptureFormationOffset(droneGrid, state);
                    state.CurrentOrder = DroneOrderType.FollowLeader;
                    break;
                case DroneOrderType.StopFollow:
                    state.CurrentOrder = DroneOrderType.None;
                    state.IsInCombatOverride = false;
                    ReleaseAllFlightOverrides(droneGrid);
                    SetGridDampeners(droneGrid, true);
                    break;
                case DroneOrderType.Coast:
                    if (state.LeaderGridId == 0) return;
                    if (droneGrid.Physics == null || droneGrid.Physics.Gravity.LengthSquared() > 0.01f)
                        return;
                    state.IsInCombatOverride = false;
                    state.PropulsionEnabled = true;
                    SetAiBlockState(offensiveBlock, false);
                    SetAiBlockState(defensiveBlock, false);
                    SetAiBlockState(moveBlock, false);
                    if (!state.HasFormationOffset)
                        CaptureFormationOffset(droneGrid, state);
                    state.CurrentOrder = DroneOrderType.Coast;
                    break;
                case DroneOrderType.ReturnHome:
                    if (!state.HasHomePosition && cmd.HomePosition != Vector3D.Zero)
                    {
                        state.HomePosition = cmd.HomePosition;
                        state.HasHomePosition = true;
                    }
                    if (!state.HasHomePosition) return;
                    state.IsInCombatOverride = false;
                    state.PropulsionEnabled = true;
                    SetAiBlockState(offensiveBlock, false);
                    SetAiBlockState(defensiveBlock, false);
                    SetAiBlockState(moveBlock, false);
                    SetGridDampeners(droneGrid, true);
                    state.CurrentOrder = DroneOrderType.ReturnHome;
                    break;
                case DroneOrderType.Patrol:
                    state.IsInCombatOverride = false;
                    state.PropulsionEnabled = true;
                    state.PatrolWaypointIndex = 0;
                    SetAiBlockState(offensiveBlock, false);
                    SetAiBlockState(defensiveBlock, false);
                    SetAiBlockState(moveBlock, false);
                    SetGridDampeners(droneGrid, true);
                    state.CurrentOrder = DroneOrderType.Patrol;
                    break;
                case DroneOrderType.EnableOffensiveAI:
                    ReleaseAllFlightOverrides(droneGrid);
                    SetGridDampeners(droneGrid, true);
                    SetAiBlockState(defensiveBlock, false);
                    SetAiBlockState(moveBlock, true);
                    SetAiBlockState(offensiveBlock, true);
                    break;
                case DroneOrderType.DisableOffensiveAI:
                    SetAiBlockState(offensiveBlock, false);
                    break;
                case DroneOrderType.EnableDefensiveAI:
                    ReleaseAllFlightOverrides(droneGrid);
                    SetGridDampeners(droneGrid, true);
                    SetAiBlockState(offensiveBlock, false);
                    SetAiBlockState(moveBlock, true);
                    SetAiBlockState(defensiveBlock, true);
                    break;
                case DroneOrderType.DisableDefensiveAI:
                    SetAiBlockState(defensiveBlock, false);
                    break;
                case DroneOrderType.EnableMove:
                    state.PropulsionEnabled = true;
                    SetGridDampeners(droneGrid, true);
                    break;
                case DroneOrderType.DisableMove:
                    state.PropulsionEnabled = false;
                    ReleaseAllFlightOverrides(droneGrid);
                    SetGridDampeners(droneGrid, true);
                    break;
                case DroneOrderType.SetHomePosition:
                    if (cmd.HomePosition != Vector3D.Zero)
                    {
                        state.HomePosition = cmd.HomePosition;
                        state.HasHomePosition = true;
                    }
                    break;
                case DroneOrderType.ClearHomePosition:
                    state.HomePosition = Vector3D.Zero;
                    state.HasHomePosition = false;
                    break;
                case DroneOrderType.AddPatrolWaypoint:
                    if (cmd.HomePosition != Vector3D.Zero)
                    {
                        if (state.PatrolWaypoints == null)
                            state.PatrolWaypoints = new List<Vector3D>();
                        state.PatrolWaypoints.Add(cmd.HomePosition);
                    }
                    break;
                case DroneOrderType.ClearPatrolWaypoints:
                    if (state.PatrolWaypoints != null)
                        state.PatrolWaypoints.Clear();
                    state.PatrolWaypointIndex = 0;
                    if (state.CurrentOrder == DroneOrderType.Patrol)
                    {
                        ReleaseAllFlightOverrides(droneGrid);
                        SetGridDampeners(droneGrid, true);
                        state.CurrentOrder = DroneOrderType.None;
                    }
                    break;
            }
            SaveDroneStatesToWorldStorage();
            BroadcastFleetSyncToAllClients();
            OnFleetStateUpdated?.Invoke();
        }
        private void ApplyPresetToSubordinates(long leaderGridId, FormationPresetType preset, long specificTargetId)
        {
            if (leaderGridId == 0 || preset == FormationPresetType.None)
                return;
            var subordinates = new List<IMyCubeGrid>();
            foreach (var kvp in _droneStates)
            {
                if (kvp.Value.LeaderGridId != leaderGridId) continue;
                if (specificTargetId != 0 && kvp.Key != specificTargetId) continue;
                IMyEntity ent;
                if (MyAPIGateway.Entities.TryGetEntityById(kvp.Key, out ent) && !ent.MarkedForClose)
                {
                    var g = ent as IMyCubeGrid;
                    if (g != null) subordinates.Add(g);
                }
            }
            subordinates.Sort((a, b) =>
            {
                int cmp = string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
                return cmp != 0 ? cmp : a.EntityId.CompareTo(b.EntityId);
            });
            for (int i = 0; i < subordinates.Count; i++)
            {
                var grid = subordinates[i];
                DroneState state = _droneStates[grid.EntityId];
                int rank = (i / 2) + 1;
                double sideSign = (i % 2 == 0) ? 1.0 : -1.0;
                switch (preset)
                {
                    case FormationPresetType.VWedge:
                        state.FormationLocalOffset = new Vector3D(sideSign * 65.0 * rank, 0.0, 65.0 * rank);
                        break;
                    case FormationPresetType.LineAbreast:
                        state.FormationLocalOffset = new Vector3D(sideSign * 75.0 * rank, 0.0, 0.0);
                        break;
                    case FormationPresetType.Column:
                        state.FormationLocalOffset = new Vector3D(0.0, 0.0, 80.0 * (i + 1));
                        break;
                    case FormationPresetType.EchelonRight:
                        state.FormationLocalOffset = new Vector3D(60.0 * (i + 1), 15.0 * (i + 1), 60.0 * (i + 1));
                        break;
                }
                state.HasFormationOffset = true;
                state.IsInCombatOverride = false;
                state.PropulsionEnabled = true;
                state.CurrentOrder = DroneOrderType.FollowLeader;
                SetAiBlockState(GetFirstFunctionalBlock<IMyFlightMovementBlock>(grid), false);
                SetAiBlockState(GetFirstFunctionalBlock<IMyBasicMissionBlock>(grid), false);
                SetGridDampeners(grid, true);
            }
        }
        private bool WouldCreateCycle(long childGridId, long proposedLeaderId)
        {
            long current = proposedLeaderId;
            var visited = new List<long>();
            while (current != 0)
            {
                if (current == childGridId || visited.Contains(current))
                    return true;
                visited.Add(current);
                DroneState parentState;
                if (_droneStates.TryGetValue(current, out parentState))
                    current = parentState.LeaderGridId;
                else
                    break;
            }
            return false;
        }
        private void CaptureFormationOffset(IMyCubeGrid droneGrid, DroneState state)
        {
            IMyEntity leaderEnt;
            if (!MyAPIGateway.Entities.TryGetEntityById(state.LeaderGridId, out leaderEnt) || leaderEnt.MarkedForClose)
                return;
            Vector3D worldDelta = droneGrid.GetPosition() - leaderEnt.GetPosition();
            MatrixD invLeaderRot = MatrixD.Transpose(leaderEnt.WorldMatrix.GetOrientation());
            Vector3D localOffset = Vector3D.TransformNormal(worldDelta, invLeaderRot);
            if (localOffset.LengthSquared() < 225.0)
                localOffset = new Vector3D(50.0, 0.0, 50.0);
            state.FormationLocalOffset = localOffset;
            state.HasFormationOffset = true;
        }
        public override void UpdateAfterSimulation()
        {
            if (!MyAPIGateway.Session.IsServer || _droneStates.Count == 0)
                return;
            _tickCounter++;
            if (_tickCounter % 120 == 0)
            {
                BroadcastFleetSyncToAllClients();
                OnFleetStateUpdated?.Invoke();
            }
            bool checkCombat = (_tickCounter % 60 == 0);
            var toRemove = new List<long>();
            foreach (var kvp in _droneStates)
            {
                IMyEntity ent;
                if (!MyAPIGateway.Entities.TryGetEntityById(kvp.Key, out ent) || ent.MarkedForClose)
                {
                    toRemove.Add(kvp.Key);
                    continue;
                }
                var droneGrid = ent as IMyCubeGrid;
                if (droneGrid == null || droneGrid.Physics == null || droneGrid.IsStatic)
                    continue;
                var state = kvp.Value;
                if (checkCombat)
                {
                    var myComm = GetFirstWorkingBlock<IMyRadioAntenna>(droneGrid);
                    if (myComm == null)
                    {
                        ReleaseAllFlightOverrides(droneGrid);
                        SetGridDampeners(droneGrid, true);
                        state.CurrentOrder = DroneOrderType.FollowLeader; //Do this even though no antenna
                    }
                    CheckCombatOverrideAndAutoResume(droneGrid, state);
                }
                // Yield full control to AI Combat blocks during active engagement
                if (state.IsInCombatOverride)
                    continue;
                // Master propulsion lock (Disable Move)
                if (!state.PropulsionEnabled)
                    continue;
                switch (state.CurrentOrder)
                {
                    case DroneOrderType.FollowLeader:
                        if (state.LeaderGridId != 0)
                            UpdateFollowLeaderPhysics(droneGrid, state);
                        break;
                    case DroneOrderType.Coast:
                        if (state.LeaderGridId != 0)
                            UpdateSpaceCoastPhysics(droneGrid, state);
                        break;
                    case DroneOrderType.ReturnHome:
                        if (state.HasHomePosition)
                            UpdateReturnHomePhysics(droneGrid, state);
                        break;
                    case DroneOrderType.Patrol:
                        UpdatePatrolPhysics(droneGrid, state);
                        break;
                }
            }
            if (toRemove.Count > 0)
            {
                foreach (var id in toRemove)
                    _droneStates.Remove(id);
                SaveDroneStatesToWorldStorage();
                BroadcastFleetSyncToAllClients();
                OnFleetStateUpdated?.Invoke();
            }
        }
        // =====================================================================
        // CUSTOM SERVER-SIDE THRUST & GYRO FLIGHT PHYSICS (NO AI BLOCKS USED)
        // =====================================================================
        private double GetDroneSpeedLimit(IMyCubeGrid grid, double fallbackMaxSpeed = 100.0)
        {
            var remote = GetFirstFunctionalBlock<IMyRemoteControl>(grid);
            if (remote != null && remote.SpeedLimit > 0f)
            {
                return Math.Min(fallbackMaxSpeed, (double)remote.SpeedLimit);
            }
            return fallbackMaxSpeed;
        }

        /*        private double GetDroneSpeedLimit(IMyCubeGrid grid, double fallbackMaxSpeed = 100.0)
                {
                    var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
                    if (gts != null)
                    {
                        var remotes = new List<IMyRemoteControl>();
                        gts.GetBlocksOfType(remotes, r => r.CubeGrid == grid && r.IsFunctional);
                        if (remotes.Count > 0 && remotes[0].SpeedLimit > 0f)
                        {
                            return Math.Min(fallbackMaxSpeed, (double)remotes[0].SpeedLimit);
                        }
                    }
                    return fallbackMaxSpeed;
                }*/


        private void UpdateFollowLeaderPhysics(IMyCubeGrid droneGrid, DroneState state)
        {
            IMyEntity leaderEnt;
            if (!MyAPIGateway.Entities.TryGetEntityById(state.LeaderGridId, out leaderEnt) ||
                leaderEnt.MarkedForClose || leaderEnt.Physics == null)
                return;

            if (!state.HasFormationOffset)
                CaptureFormationOffset(droneGrid, state);

            var leaderGrid = leaderEnt as IMyCubeGrid;
            MatrixD leaderMatrix = leaderGrid != null ? GetShipReferenceMatrix(leaderGrid) : leaderEnt.WorldMatrix;

            Vector3D targetPos = leaderEnt.GetPosition() +
                Vector3D.TransformNormal(state.FormationLocalOffset, leaderMatrix.GetOrientation());

            Vector3D navTarget = GetEffectiveNavigationTarget(droneGrid, state, targetPos);
            Vector3D leaderVel = (Vector3D)leaderEnt.Physics.LinearVelocity;
            double distSq = Vector3D.DistanceSquared(droneGrid.GetPosition(), targetPos);
            double velDiffSq = ((Vector3D)droneGrid.Physics.LinearVelocity - leaderVel).LengthSquared();

            if (distSq > 2500.0)
            {
                // Long-range transit (> 50m): face direction of travel
                FaceDirection(droneGrid, navTarget - droneGrid.GetPosition());
            }
            else
            {
                // Within 50m of formation slot: match leader's exact orientation
                AlignGridToTargetOrientation(droneGrid, leaderMatrix);
            }

            // Positional drift tolerance: if within 5m of formation point and velocity-matched, let vanilla dampeners hold
            if (distSq <= 25.0 && velDiffSq <= 0.25)
            {
                ReleaseThrusterOverrides(droneGrid);
                SetGridDampeners(droneGrid, true);
                return;
            }

            SetGridDampeners(droneGrid, true);
            FlyGridToTarget(droneGrid, navTarget, leaderVel, maxSpeed: 100.0);
        }

        private void UpdateSpaceCoastPhysics(IMyCubeGrid droneGrid, DroneState state)
        {
            // Safety fallback if entering gravity
            if (droneGrid.Physics.Gravity.LengthSquared() > 0.01f)
            {
                state.CurrentOrder = DroneOrderType.FollowLeader;
                SetGridDampeners(droneGrid, true);
                BroadcastFleetSyncToAllClients();
                OnFleetStateUpdated?.Invoke();
                return;
            }
            IMyEntity leaderEnt;
            if (!MyAPIGateway.Entities.TryGetEntityById(state.LeaderGridId, out leaderEnt) ||
            leaderEnt.MarkedForClose || leaderEnt.Physics == null)
                return;
            var leaderGrid = leaderEnt as IMyCubeGrid;
            MatrixD leaderMatrix = leaderGrid != null ? GetShipReferenceMatrix(leaderGrid) : leaderEnt.WorldMatrix;
            Vector3D targetPos = leaderEnt.GetPosition() + Vector3D.TransformNormal(state.FormationLocalOffset, leaderMatrix.GetOrientation());
            Vector3D leaderVel = (Vector3D)leaderEnt.Physics.LinearVelocity;
            double distSq = Vector3D.DistanceSquared(droneGrid.GetPosition(), targetPos);
            double velDiffSq = ((Vector3D)droneGrid.Physics.LinearVelocity - leaderVel).LengthSquared();
            // Once within 15m of slot and within 1.0 m/s of leader velocity, cut all thrust & dampeners
            if (distSq <= 225.0 && velDiffSq <= 1.0)
            {
                ReleaseThrusterOverrides(droneGrid);
                SetGridDampeners(droneGrid, false);
                AlignGridToTargetOrientation(droneGrid, leaderMatrix);
                //AlignGridToTargetOrientation(droneGrid, leaderEnt.WorldMatrix);
            }
            else
            {
                // Briefly use thrusters to match slot & velocity, then return to zero-thrust drift
                SetGridDampeners(droneGrid, true);
                FlyGridToTarget(droneGrid, targetPos, leaderVel, maxSpeed: 100.0);
                AlignGridToTargetOrientation(droneGrid, leaderMatrix);
                //AlignGridToTargetOrientation(droneGrid, leaderEnt.WorldMatrix);
            }
        }

        private Vector3D GetDroneHomeTarget(DroneState state)
        {
            // 1. If the drone already has a saved formation offset, park it at that relative offset above/around Home
            if (state.HasFormationOffset && state.FormationLocalOffset.LengthSquared() >= 900.0)
            {
                return state.HomePosition + state.FormationLocalOffset;
            }

            // 2. Otherwise use configurable ParkingStandoffRadiusMeters from MadModConfig.xml
            double radius = 80.0;
            if (GridCommsNetworkManager.Settings != null && GridCommsNetworkManager.Settings.ParkingStandoffRadiusMeters >= 10.0)
            {
                radius = GridCommsNetworkManager.Settings.ParkingStandoffRadiusMeters;
            }

            // 3. Otherwise, assign a deterministic parking slot in a horizontal ring (radius 80m, 45m above Home)
            // based on DroneGridId so multiple drones never collide at the center coordinate
            int slotIndex = (int)(Math.Abs(state.DroneGridId) % 12);
            double angleRad = slotIndex * (Math.PI * 2.0 / 12.0);

            Vector3D standoffOffset = new Vector3D(
                Math.Cos(angleRad) * radius,
                45.0,
                Math.Sin(angleRad) * radius
            );

            return state.HomePosition + standoffOffset;
        }

        private void UpdateReturnHomePhysics(IMyCubeGrid droneGrid, DroneState state)
        {
            Vector3D homeSlot = GetDroneHomeTarget(state);
            double distSq = Vector3D.DistanceSquared(droneGrid.GetPosition(), homeSlot);
            float speedSq = droneGrid.Physics.LinearVelocity.LengthSquared();

            // Arrived within 20m of home standoff slot and slowed below 1.5 m/s -> let vanilla dampeners halt completely
            if (distSq <= 400.0 && speedSq <= 2.25f)
            {
                ReleaseAllFlightOverrides(droneGrid);
                SetGridDampeners(droneGrid, true);
                state.CurrentOrder = DroneOrderType.None;
                SaveDroneStatesToWorldStorage();
                BroadcastFleetSyncToAllClients();
                OnFleetStateUpdated?.Invoke();
                return;
            }

            // Staged speed cap to prevent collisions on final approach
            double approachMaxSpeed = 50.0;
            if (distSq <= 5625.0)        // Within 75m: final terminal creep
                approachMaxSpeed = 5.0;
            else if (distSq <= 90000.0)  // Within 300m: approach zone
                approachMaxSpeed = 15.0;

            Vector3D navTarget = GetEffectiveNavigationTarget(droneGrid, state, homeSlot);
            FlyGridToTarget(droneGrid, navTarget, Vector3D.Zero, maxSpeed: approachMaxSpeed, brakingDecel: 4.0);

            // Only steer nose toward target while > 25m out so small overshoot near the point doesn't spin the ship
            if (distSq > 625.0)
                FaceDirection(droneGrid, homeSlot - droneGrid.GetPosition());
            else
                ReleaseGyroOverrides(droneGrid);
        }

        private void UpdatePatrolPhysics(IMyCubeGrid droneGrid, DroneState state)
        {
            List<Vector3D> waypoints = (state.PatrolWaypoints != null && state.PatrolWaypoints.Count > 0)
    ? state.PatrolWaypoints
    : ParseWaypointsFromGrid(droneGrid);

            if (waypoints.Count == 0) return;

            int idx = state.PatrolWaypointIndex % waypoints.Count;
            Vector3D targetWp = waypoints[idx];
            double distSq = Vector3D.DistanceSquared(droneGrid.GetPosition(), targetWp);

            // Advance to next waypoint once within 35m and slowed below 10 m/s so turns are smooth
            if (distSq <= 1225.0 && droneGrid.Physics.LinearVelocity.LengthSquared() <= 100.0f)
            {
                state.PatrolWaypointIndex = (idx + 1) % waypoints.Count;
                targetWp = waypoints[state.PatrolWaypointIndex];
                distSq = Vector3D.DistanceSquared(droneGrid.GetPosition(), targetWp);
            }

            // Staged speed cap for patrol waypoints
            double patrolMaxSpeed = 50.0;
            if (distSq <= 5625.0)        // Within 75m
                patrolMaxSpeed = 8.0;
            else if (distSq <= 62500.0)  // Within 250m
                patrolMaxSpeed = 20.0;

            Vector3D navTarget = GetEffectiveNavigationTarget(droneGrid, state, targetWp);
            FlyGridToTarget(droneGrid, navTarget, Vector3D.Zero, maxSpeed: patrolMaxSpeed, brakingDecel: 5.0);
            FaceDirection(droneGrid, targetWp - droneGrid.GetPosition());
        }

        private Vector3D GetEffectiveNavigationTarget(IMyCubeGrid grid, DroneState state, Vector3D originalTargetPos)
        {
            if (grid?.Physics == null)
                return originalTargetPos;

            Vector3D vel = (Vector3D)grid.Physics.LinearVelocity;
            double speed = vel.Length();

            if (speed < 2.5)
            {
                state.CachedAvoidanceOffset = Vector3D.Zero;
                return originalTargetPos;
            }

            var settings = GridCommsNetworkManager.Settings;
            double clearance = (settings != null && settings.ObstacleClearanceMeters >= 10.0)
                ? settings.ObstacleClearanceMeters
                : 160.0;

            // Stagger scans across 10 ticks (~6x/sec) per ship
            bool isScanTick = ((_tickCounter + (int)(Math.Abs(grid.EntityId) % 10)) % 10) == 0;

            if (isScanTick)
            {
                Vector3D avoidDir = ComputeObstacleAvoidanceDirection(grid, state, vel, speed, clearance);
                if (avoidDir != Vector3D.Zero)
                {
                    state.CachedAvoidanceOffset = avoidDir;
                    // Hold evasion arc for ~1.5 seconds (90 ticks) so the entire hull clears the asteroid before cutting back
                    state.AvoidanceExpireTick = _tickCounter + 90;
                }
                else if (_tickCounter >= state.AvoidanceExpireTick)
                {
                    state.CachedAvoidanceOffset = Vector3D.Zero;
                }
            }

            if (state.CachedAvoidanceOffset != Vector3D.Zero)
            {
                double shipRadius = Math.Max(5.0, grid.WorldVolume.Radius);
                return grid.GetPosition() + (state.CachedAvoidanceOffset * (shipRadius + clearance));
            }

            return originalTargetPos;
        }

        private Vector3D ComputeObstacleAvoidanceDirection(IMyCubeGrid grid, DroneState state, Vector3D vel, double speed, double clearance)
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

            // Wider 5-ray cone (~19 degrees) so peripheral rays keep seeing the asteroid while passing its flank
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
                    if (hitGrid != null && !hitGrid.MarkedForClose)
                    {
                        if (!hitGrid.IsSameConstructAs(grid) && hitGrid.EntityId != state.LeaderGridId)
                            isGridObstacle = true;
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
            {
                lateralNormal = Vector3D.Normalize(upDir * 0.8 + rightDir * 0.6);
            }
            else
            {
                lateralNormal = Vector3D.Normalize(lateralNormal);
            }

            // Blend a forward component so the ship sweeps smoothly past the obstacle instead of cutting back early
            return Vector3D.Normalize(lateralNormal * 0.85 + fwdDir * 0.35);
        }


        private void FlyGridToTarget(IMyCubeGrid grid, Vector3D targetPos, Vector3D targetVelocity, double maxSpeed, double brakingDecel = 8.0)
        {
            if (grid.Physics == null) return;
            float mass = grid.Physics.Mass;
            if (mass <= 0f) return;

            // Enforce the drone's Remote Control SpeedLimit as the hard ceiling
            double effectiveMaxSpeed = GetDroneSpeedLimit(grid, maxSpeed);

            Vector3D posError = targetPos - grid.GetPosition();
            double distance = posError.Length();

            // Smooth kinematic braking curve: v = sqrt(2 * a * d)
            Vector3D desiredRelVel = Vector3D.Zero;
            if (distance > 0.25)
            {
                double brakingSpeed = Math.Sqrt(2.0 * brakingDecel * Math.Max(0.0, distance - 1.0));
                double desiredSpeed = Math.Min(effectiveMaxSpeed, brakingSpeed);
                desiredRelVel = (posError / distance) * desiredSpeed;
            }

            // Clamp total desired world speed so formation catch-up never exceeds the Remote Control limit
            Vector3D totalDesiredVel = targetVelocity + desiredRelVel;
            double totalSpeedSq = totalDesiredVel.LengthSquared();
            if (totalSpeedSq > effectiveMaxSpeed * effectiveMaxSpeed)
            {
                totalDesiredVel = Vector3D.Normalize(totalDesiredVel) * effectiveMaxSpeed;
            }

            Vector3D velError = totalDesiredVel - (Vector3D)grid.Physics.LinearVelocity;

            // Required world acceleration = PD velocity correction - natural gravity
            Vector3D gravity = (Vector3D)grid.Physics.Gravity;
            Vector3D desiredAccel = (velError * 2.5) - gravity;
            Vector3D requiredWorldForce = desiredAccel * mass;

            MatrixD invRot = MatrixD.Transpose(grid.WorldMatrix.GetOrientation());
            Vector3D localForce = Vector3D.TransformNormal(requiredWorldForce, invRot);
            ApplyLocalThrustForce(grid, localForce);
        }


        private void ApplyLocalThrustForce(IMyCubeGrid grid, Vector3D localForce)
        {
            var thrusters = new List<IMyThrust>();
            var blocks = new List<IMySlimBlock>();
            grid.GetBlocks(blocks, b => b.FatBlock is IMyThrust && b.FatBlock.IsFunctional);
            // Sum available max effective thrust along each of the 6 grid directions
            double maxRight = 0, maxLeft = 0, maxUp = 0, maxDown = 0, maxBack = 0, maxFwd = 0;
            foreach (var slim in blocks)
            {
                var t = slim.FatBlock as IMyThrust;
                if (t == null || !t.Enabled) continue;
                thrusters.Add(t);
                // Thrust push direction in grid-local coordinates is opposite the nozzle (Backward)
                Vector3D pushDir = Base6Directions.GetVector(Base6Directions.GetOppositeDirection(t.Orientation.Forward));
                double eff = t.MaxEffectiveThrust;
                if (pushDir.X > 0.5) maxRight += eff;
                else if (pushDir.X < -0.5) maxLeft += eff;
                else if (pushDir.Y > 0.5) maxUp += eff;
                else if (pushDir.Y < -0.5) maxDown += eff;
                else if (pushDir.Z > 0.5) maxBack += eff;
                else if (pushDir.Z < -0.5) maxFwd += eff;
            }
            float pctRight = localForce.X > 0 && maxRight > 0 ? MathHelper.Clamp((float)(localForce.X / maxRight), 0f, 1f) : 0f;
            float pctLeft = localForce.X < 0 && maxLeft > 0 ? MathHelper.Clamp((float)(-localForce.X / maxLeft), 0f, 1f) : 0f;
            float pctUp = localForce.Y > 0 && maxUp > 0 ? MathHelper.Clamp((float)(localForce.Y / maxUp), 0f, 1f) : 0f;
            float pctDown = localForce.Y < 0 && maxDown > 0 ? MathHelper.Clamp((float)(-localForce.Y / maxDown), 0f, 1f) : 0f;
            float pctBack = localForce.Z > 0 && maxBack > 0 ? MathHelper.Clamp((float)(localForce.Z / maxBack), 0f, 1f) : 0f;
            float pctFwd = localForce.Z < 0 && maxFwd > 0 ? MathHelper.Clamp((float)(-localForce.Z / maxFwd), 0f, 1f) : 0f;
            foreach (var t in thrusters)
            {
                Vector3D pushDir = Base6Directions.GetVector(Base6Directions.GetOppositeDirection(t.Orientation.Forward));
                float overridePct = 0f;
                if (pushDir.X > 0.5) overridePct = pctRight;
                else if (pushDir.X < -0.5) overridePct = pctLeft;
                else if (pushDir.Y > 0.5) overridePct = pctUp;
                else if (pushDir.Y < -0.5) overridePct = pctDown;
                else if (pushDir.Z > 0.5) overridePct = pctBack;
                else if (pushDir.Z < -0.5) overridePct = pctFwd;
                t.ThrustOverridePercentage = overridePct;
            }
        }
        private void FaceDirection(IMyCubeGrid grid, Vector3D worldDirection)
        {
            if (worldDirection.LengthSquared() < 1.0) return;
            MatrixD refMatrix = GetShipReferenceMatrix(grid);
            Vector3D fwd = Vector3D.Normalize(worldDirection);
            Vector3D up = refMatrix.Up;
            if (Math.Abs(Vector3D.Dot(fwd, up)) > 0.98)
                up = refMatrix.Left;
            MatrixD targetMat = MatrixD.CreateWorld(refMatrix.Translation, fwd, up);
            AlignGridToTargetOrientation(grid, targetMat);
        }


        /*private void AlignGridToTargetOrientation(IMyCubeGrid droneGrid, MatrixD targetMatrix)
        {
            var blocks = new List<IMySlimBlock>();
            droneGrid.GetBlocks(blocks, b => b.FatBlock is IMyGyro && b.FatBlock.IsFunctional);
            if (blocks.Count == 0) return;

            MatrixD shipMatrix = droneGrid.WorldMatrix;

            Vector3D fwdCross = Vector3D.Cross(shipMatrix.Forward, targetMatrix.Forward);
            double fwdDot = Vector3D.Dot(shipMatrix.Forward, targetMatrix.Forward);

            Vector3D rotAxisWorld;
            if (fwdDot < -0.999)
            {
                rotAxisWorld = shipMatrix.Up * Math.PI;
            }
            else
            {
                double angle = Math.Acos(MathHelper.Clamp(fwdDot, -1.0, 1.0));
                rotAxisWorld = fwdCross.LengthSquared() > 1e-12
                    ? Vector3D.Normalize(fwdCross) * angle
                    : Vector3D.Zero;
            }

            if (fwdDot > 0.85)
            {
                Vector3D upCross = Vector3D.Cross(shipMatrix.Up, targetMatrix.Up);
                rotAxisWorld += upCross * 0.8;
            }

            Vector3D worldAngVel = droneGrid.Physics != null
                ? (Vector3D)droneGrid.Physics.AngularVelocity
                : Vector3D.Zero;

            Vector3D desiredWorldAngVel = (rotAxisWorld * 1.5) - (worldAngVel * 1.2);

            bool logThisTick = (_tickCounter % 30 == 0);

            for (int i = 0; i < blocks.Count; i++)
            {
                var gyro = blocks[i].FatBlock as IMyGyro;
                if (gyro == null || !gyro.Enabled) continue;

                MatrixD invGyroRot = MatrixD.Transpose(gyro.WorldMatrix.GetOrientation());
                Vector3D gyroLocal = Vector3D.TransformNormal(desiredWorldAngVel, invGyroRot);
                Vector3D gyroAngVel = Vector3D.TransformNormal(worldAngVel, invGyroRot);

                float radToRpm = 9.5493f;
                float pitch = MathHelper.Clamp((float)(gyroLocal.X * radToRpm), -10f, 10f);
                float yaw = MathHelper.Clamp((float)(-gyroLocal.Y * radToRpm), -10f, 10f);
                float roll = MathHelper.Clamp((float)(-gyroLocal.Z * radToRpm), -10f, 10f);

                gyro.GyroOverride = true;
                gyro.Pitch = pitch;
                gyro.Yaw = yaw;
                gyro.Roll = roll;

                if (logThisTick && i == 0)
                {
                    string msg = $"[{droneGrid.DisplayName}] Dot:{fwdDot:F2} | " +
                                 $"AngVel(G):({gyroAngVel.X:F2},{gyroAngVel.Y:F2},{gyroAngVel.Z:F2}) | " +
                                 $"Cmd(P,Y,R):({pitch:F2},{yaw:F2},{roll:F2}) | " +
                                 $"Applied(P,Y,R):({gyro.Pitch:F2},{gyro.Yaw:F2},{gyro.Roll:F2})";
                    MyAPIGateway.Utilities.ShowMessage("GyroDebug", msg);
                    MyLog.Default.WriteLine($"[MadMod] {msg}");
                }
            }
        }*/

        private void AlignGridToTargetOrientation(IMyCubeGrid droneGrid, MatrixD targetMatrix)
        {
            var blocks = new List<IMySlimBlock>();
            droneGrid.GetBlocks(blocks, b => b.FatBlock is IMyGyro && b.FatBlock.IsFunctional);
            if (blocks.Count == 0) return;

            MatrixD shipMatrix = GetShipReferenceMatrix(droneGrid);
            MatrixD invShipRot = MatrixD.Transpose(shipMatrix.GetOrientation());

            // 1. Express target Forward and Up in the ship's own local coordinates (Right=+X, Up=+Y, Back=+Z)
            Vector3D localFwd = Vector3D.TransformNormal(targetMatrix.Forward, invShipRot);
            Vector3D localUp = Vector3D.TransformNormal(targetMatrix.Up, invShipRot);

            // 2. Exact Pitch, Yaw, Roll angles in ship-local radians:
            //    localFwd = (0, 0, -1) and localUp = (0, 1, 0) when perfectly aligned!
            double pitchErr = Math.Atan2(localFwd.Y, -localFwd.Z); // + = nose needs to pitch up
            double yawErr = Math.Atan2(-localFwd.X, -localFwd.Z); // + = nose needs to yaw left
            double rollErr = Math.Atan2(localUp.X, localUp.Y);     // + = ship needs to roll clockwise (right)

            double totalErrSq = (pitchErr * pitchErr) + (yawErr * yawErr) + (rollErr * rollErr);

            // 3. Hysteresis deadband: release at ~1.5 deg (0.026 rad), re-engage if > ~3.0 deg (0.052 rad)
            bool currentlyOverriding = false;
            foreach (var b in blocks)
            {
                var g = b.FatBlock as IMyGyro;
                if (g != null && g.GyroOverride)
                {
                    currentlyOverriding = true;
                    break;
                }
            }

            double thresholdRad = currentlyOverriding ? 0.026 : 0.052;
            if (totalErrSq < (thresholdRad * thresholdRad))
            {
                if (currentlyOverriding)
                    ReleaseGyroOverrides(droneGrid);
                return;
            }

            // 4. Build ship-local angular velocity vector (VRage right-hand axes: +X=PitchUp, +Y=YawLeft, -Z=RollRight)
            Vector3D shipLocalAngVel = new Vector3D(
                pitchErr * 1.0,
                yawErr * 1.0,
                -rollErr * 1.0
            );

            // Transform into world space so each gyro can map it into its own mounting orientation
            Vector3D worldAngVelCmd = Vector3D.TransformNormal(shipLocalAngVel, shipMatrix.GetOrientation());

            for (int i = 0; i < blocks.Count; i++)
            {
                var gyro = blocks[i].FatBlock as IMyGyro;
                if (gyro == null || !gyro.Enabled) continue;

                MatrixD invGyroRot = MatrixD.Transpose(gyro.WorldMatrix.GetOrientation());
                Vector3D gyroLocal = Vector3D.TransformNormal(worldAngVelCmd, invGyroRot);

                gyro.GyroOverride = true;
                gyro.Pitch = MathHelper.Clamp((float)(-gyroLocal.X), -1.5f, 1.5f);
                gyro.Yaw = MathHelper.Clamp((float)(-gyroLocal.Y), -1.5f, 1.5f);
                gyro.Roll = MathHelper.Clamp((float)(-gyroLocal.Z), -1.5f, 1.5f);
            }
        }



        private MatrixD GetShipReferenceMatrix(IMyCubeGrid grid)
        {
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts != null)
            {
                var controllers = new List<IMyShipController>();
                gts.GetBlocksOfType(controllers, c => c.CubeGrid == grid && c.IsFunctional);

                if (controllers.Count > 0)
                {
                    // Prefer Main Cockpit if designated
                    foreach (var ctrl in controllers)
                    {
                        if (ctrl.IsMainCockpit)
                            return ctrl.WorldMatrix;
                    }
                    return controllers[0].WorldMatrix;
                }
            }

            return grid.WorldMatrix;
        }

        private void ReleaseThrusterOverrides(IMyCubeGrid droneGrid)
        {
            var blocks = new List<IMySlimBlock>();
            droneGrid.GetBlocks(blocks, b => b.FatBlock is IMyThrust);
            foreach (var b in blocks)
            {
                var t = b.FatBlock as IMyThrust;
                if (t != null && t.ThrustOverridePercentage > 0f)
                    t.ThrustOverridePercentage = 0f;
            }
        }
        private void ReleaseGyroOverrides(IMyCubeGrid droneGrid)
        {
            var blocks = new List<IMySlimBlock>();
            droneGrid.GetBlocks(blocks, b => b.FatBlock is IMyGyro);
            foreach (var b in blocks)
            {
                var gyro = b.FatBlock as IMyGyro;
                if (gyro != null && gyro.GyroOverride)
                {
                    gyro.GyroOverride = false;
                    gyro.Pitch = 0f;
                    gyro.Yaw = 0f;
                    gyro.Roll = 0f;
                }
            }
        }
        private void ReleaseAllFlightOverrides(IMyCubeGrid droneGrid)
        {
            ReleaseThrusterOverrides(droneGrid);
            ReleaseGyroOverrides(droneGrid);
        }
        private void SetGridDampeners(IMyCubeGrid grid, bool enabled)
        {
            var blocks = new List<IMySlimBlock>();
            grid.GetBlocks(blocks, b => b.FatBlock is IMyShipController);
            foreach (var b in blocks)
            {
                var ctrl = b.FatBlock as IMyShipController;
                if (ctrl != null)
                {
                    if (ctrl.DampenersOverride != enabled)
                        ctrl.DampenersOverride = enabled;
                    break;
                }
            }
        }
        // =====================================================================
        // COMBAT OVERRIDE AUTO-RESUME (USES AI OFFENSIVE / DEFENSIVE WHEN ARMED)
        // =====================================================================

        private void CheckCombatOverrideAndAutoResume(IMyCubeGrid droneGrid, DroneState state)
        {
            if (droneGrid == null || droneGrid.BigOwners == null || droneGrid.BigOwners.Count == 0)
                return;
            var offensive = GetFirstFunctionalBlock<IMyOffensiveCombatBlock>(droneGrid);
            var defensive = GetFirstFunctionalBlock<IMyDefensiveCombatBlock>(droneGrid);
            IMyFunctionalBlock armedCombatBlock = (offensive != null && offensive.Enabled) ? (IMyFunctionalBlock)offensive
            : (defensive != null && defensive.Enabled) ? (IMyFunctionalBlock)defensive
            : null;
            if (armedCombatBlock == null)
                return;
            long ownerId = droneGrid.BigOwners[0];
            double scanRadius = state.IsInCombatOverride ? 2700.0 : 2500.0;
            bool enemyNearby = HasHostileGridInRange(droneGrid.GetPosition(), scanRadius, ownerId);
            if (enemyNearby && !state.IsInCombatOverride)
            {
                if (state.CurrentOrder == DroneOrderType.FollowLeader ||
                state.CurrentOrder == DroneOrderType.Coast ||
                state.CurrentOrder == DroneOrderType.Patrol)
                {
                    state.PreCombatOrder = state.CurrentOrder;
                    state.IsInCombatOverride = true;
                    // Hand control to AI Combat + AI Flight blocks
                    ReleaseAllFlightOverrides(droneGrid);
                    SetGridDampeners(droneGrid, true);
                    var move = GetFirstFunctionalBlock<IMyFlightMovementBlock>(droneGrid);
                    SetAiBlockState(move, true);
                    if (armedCombatBlock.GetProperty("ActivateBehavior") != null)
                        armedCombatBlock.SetValueBool("ActivateBehavior", true);
                    BroadcastFleetSyncToAllClients();
                    OnFleetStateUpdated?.Invoke();
                }
            }
            else if (!enemyNearby && state.IsInCombatOverride)
            {
                state.IsInCombatOverride = false;
                if (armedCombatBlock.GetProperty("ActivateBehavior") != null)
                    armedCombatBlock.SetValueBool("ActivateBehavior", false);
                var move = GetFirstFunctionalBlock<IMyFlightMovementBlock>(droneGrid);
                SetAiBlockState(move, false);
                DroneOrderType resumeOrder = state.PreCombatOrder != DroneOrderType.None
                ? state.PreCombatOrder
                : DroneOrderType.FollowLeader;
                ExecuteDroneOrder(droneGrid, new DroneCommandPayload
                {
                    Order = resumeOrder,
                    TargetDroneGridId = droneGrid.EntityId,
                    LeaderGridId = state.LeaderGridId
                });
            }
        }

        private bool HasHostileGridInRange(Vector3D center, double radius, long friendlyOwnerId)
        {
            var sphere = new BoundingSphereD(center, radius);
            var entities = MyAPIGateway.Entities.GetTopMostEntitiesInSphere(ref sphere);

            foreach (var ent in entities)
            {
                var grid = ent as IMyCubeGrid;
                if (grid == null || grid.MarkedForClose || grid.Physics == null || grid.BigOwners.Count == 0)
                    continue;

                long targetOwner = grid.BigOwners[0];
                var relation = GetGridRelationToPlayer(grid, friendlyOwnerId);
                if (relation == MyRelationsBetweenPlayerAndBlock.Enemies)
                    return true;
            }
            return false;
        }


        public static MyRelationsBetweenPlayerAndBlock GetGridRelationToPlayer(IMyCubeGrid grid, long playerIdentityId)
        {
            if (grid == null)
                return MyRelationsBetweenPlayerAndBlock.NoOwnership;

            List<long> bigOwners = grid.BigOwners;
            if (bigOwners == null || bigOwners.Count == 0)
                return MyRelationsBetweenPlayerAndBlock.NoOwnership;

            MyRelationsBetweenPlayerAndBlock overallRelation = MyRelationsBetweenPlayerAndBlock.NoOwnership;

            foreach (long ownerId in bigOwners)
            {
                if (ownerId == 0)
                    continue;

                MyRelationsBetweenPlayerAndBlock relation = GetRelationBetweenIdentities(ownerId, playerIdentityId);

                // Prioritize worst-case / hostile relations on a tie
                if (relation == MyRelationsBetweenPlayerAndBlock.Enemies)
                    return MyRelationsBetweenPlayerAndBlock.Enemies;

                if (overallRelation == MyRelationsBetweenPlayerAndBlock.NoOwnership ||
                    relation == MyRelationsBetweenPlayerAndBlock.Owner ||
                    relation == MyRelationsBetweenPlayerAndBlock.FactionShare ||
                    relation == MyRelationsBetweenPlayerAndBlock.Friends)
                {
                    overallRelation = relation;
                }
            }

            return overallRelation;
        }

        private static MyRelationsBetweenPlayerAndBlock GetRelationBetweenIdentities(long ownerId, long playerId)
        {
            if (ownerId == 0)
                return MyRelationsBetweenPlayerAndBlock.NoOwnership;

            if (ownerId == playerId)
                return MyRelationsBetweenPlayerAndBlock.Owner;

            IMyFaction ownerFaction = MyAPIGateway.Session.Factions.TryGetPlayerFaction(ownerId);
            IMyFaction playerFaction = MyAPIGateway.Session.Factions.TryGetPlayerFaction(playerId);

            // If neither or only one is in a faction, default diplomatic stance is Enemies
            if (ownerFaction == null || playerFaction == null)
                return MyRelationsBetweenPlayerAndBlock.Enemies;

            if (ownerFaction.FactionId == playerFaction.FactionId)
                return MyRelationsBetweenPlayerAndBlock.FactionShare;

            MyRelationsBetweenFactions factionRelation = MyAPIGateway.Session.Factions.GetRelationBetweenFactions(
                ownerFaction.FactionId,
                playerFaction.FactionId
            );

            switch (factionRelation)
            {
                case MyRelationsBetweenFactions.Friends:
                    return MyRelationsBetweenPlayerAndBlock.Friends;
                case MyRelationsBetweenFactions.Neutral:
                    return MyRelationsBetweenPlayerAndBlock.Neutral;
                case MyRelationsBetweenFactions.Enemies:
                default:
                    return MyRelationsBetweenPlayerAndBlock.Enemies;
            }
        }



        /// 
        /// Reads GPS:... lines from any Remote Control, Cockpit, or Programmable Block CustomData on the drone.
        /// 
        private List<Vector3D> ParseWaypointsFromGrid(IMyCubeGrid grid)
        {
            var list = new List<Vector3D>();
            var blocks = new List<IMySlimBlock>();
            grid.GetBlocks(blocks, b => b.FatBlock is IMyTerminalBlock && !string.IsNullOrWhiteSpace(((IMyTerminalBlock)b.FatBlock).CustomData));
            foreach (var slim in blocks)
            {
                var tb = slim.FatBlock as IMyTerminalBlock;
                if (tb == null || !tb.CustomData.Contains("GPS:")) continue;
                foreach (var line in tb.CustomData.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!line.StartsWith("GPS:")) continue;
                    var parts = line.Split(':');
                    double x, y, z;
                    if (parts.Length >= 5 &&
                        double.TryParse(parts[2], out x) &&
                        double.TryParse(parts[3], out y) &&
                        double.TryParse(parts[4], out z))
                    {
                        list.Add(new Vector3D(x, y, z));
                    }
                }
                if (list.Count > 0) break;
            }
            return list;
        }
        private void SetAiBlockState(IMyFunctionalBlock block, bool active)
        {
            if (block == null) return;
            block.Enabled = active;
            if (block.GetProperty("ActivateBehavior") != null)
                block.SetValueBool("ActivateBehavior", active);
        }

        /*private T GetFirstFunctionalBlock<T>(IMyCubeGrid grid) where T : class, IMyFunctionalBlock
{
    if (grid == null) return null;

    var blocks = new List<VRage.Game.ModAPI.IMySlimBlock>();
    grid.GetBlocks(blocks, slim => 
    {
        var fat = slim.FatBlock as T;
        return fat != null && fat.IsFunctional;
    });

    return blocks.Count > 0 ? blocks[0].FatBlock as T : null;
}*/

        private T GetFirstFunctionalBlock<T>(IMyCubeGrid grid) where T : class, IMyTerminalBlock
        {
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts == null) return null;

            var blocks = new List<T>();
            gts.GetBlocksOfType(blocks, b => b.CubeGrid == grid && b.IsFunctional);
            return blocks.Count > 0 ? blocks[0] : null;
        }


        /*        private T GetFirstFunctionalBlock<T>(IMyCubeGrid grid) where T : class, IMyFunctionalBlock
                {
                    var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
                    if (gts == null) return null;
                    var blocks = new List<T>();
                    gts.GetBlocksOfType(blocks, b => b.CubeGrid == grid && b.IsFunctional);
                    return blocks.Count > 0 ? blocks[0] : null;
                }*/
        private T GetFirstWorkingBlock<T>(IMyCubeGrid grid) where T : class, IMyFunctionalBlock
        {
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts == null) return null;
            var blocks = new List<T>();
            gts.GetBlocksOfType(blocks, b => b.CubeGrid == grid && b.IsWorking);
            return blocks.Count > 0 ? blocks[0] : null;
        }
        private void SaveDroneStatesToWorldStorage()
        {
            try
            {
                var list = new List<DroneState>(_droneStates.Count);
                foreach (var kvp in _droneStates)
                    list.Add(kvp.Value);
                var saveData = new DroneFleetSaveData { Drones = list };
                string xml = MyAPIGateway.Utilities.SerializeToXML(saveData);
                using (var writer = MyAPIGateway.Utilities.WriteFileInWorldStorage(DroneSaveFileName, typeof(DroneFleetController)))
                {
                    writer.Write(xml);
                }
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Failed to save {DroneSaveFileName}: {ex}");
            }
        }
        private void LoadDroneStatesFromWorldStorage()
        {
            try
            {
                if (!MyAPIGateway.Utilities.FileExistsInWorldStorage(DroneSaveFileName, typeof(DroneFleetController)))
                {
                    SaveDroneStatesToWorldStorage();
                    return;
                }
                using (var reader = MyAPIGateway.Utilities.ReadFileInWorldStorage(DroneSaveFileName, typeof(DroneFleetController)))
                {
                    var saveData = MyAPIGateway.Utilities.SerializeFromXML<DroneFleetSaveData>(reader.ReadToEnd());
                    _droneStates.Clear();
                    if (saveData?.Drones != null)
                    {
                        foreach (var d in saveData.Drones)
                        {
                            if (d.DroneGridId != 0)
                                _droneStates[d.DroneGridId] = d;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Failed to load {DroneSaveFileName}: {ex}");
            }
        }

        private void SampleGridTelemetry(IMyCubeGrid grid, out float speed, out float powerPct, out float h2Pct, out float integrityPct)
        {
            // Resolve physics from grid or its root physical parent (handles subgrids where grid.Physics is null)
            var phys = grid.Physics ?? grid.GetTopMostParent()?.Physics;
            speed = phys != null ? phys.LinearVelocity.Length() : 0f;

            float totalStored = 0f, totalMax = 0f;
            double h2RatioSum = 0.0;
            int h2TankCount = 0;
            int totalBlocks = 0, functionalBlocks = 0;

            var blocks = new List<IMySlimBlock>();
            grid.GetBlocks(blocks);

            foreach (var slim in blocks)
            {
                totalBlocks++;
                if (slim.FatBlock == null || slim.FatBlock.IsFunctional)
                    functionalBlocks++;

                var battery = slim.FatBlock as IMyBatteryBlock;
                if (battery != null && battery.IsFunctional)
                {
                    totalStored += battery.CurrentStoredPower;
                    totalMax += battery.MaxStoredPower;
                    continue;
                }

                var gasTank = slim.FatBlock as IMyGasTank;
                if (gasTank != null && gasTank.IsFunctional && gasTank.BlockDefinition.SubtypeName.IndexOf("Hydrogen", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    h2RatioSum += gasTank.FilledRatio;
                    h2TankCount++;
                }
            }

            powerPct = totalMax > 0f ? (totalStored / totalMax) * 100f : 100f;
            h2Pct = h2TankCount > 0 ? (float)((h2RatioSum / h2TankCount) * 100.0) : -1f;
            integrityPct = totalBlocks > 0 ? ((float)functionalBlocks / totalBlocks) * 100f : 100f;
        }

        public DroneState GetDroneState(long gridId)
        {
            DroneState s;
            return _droneStates.TryGetValue(gridId, out s) ? s : null;
        }

        public void GetFleetSummaryForLeader(long leaderGridId, out int totalDrones, out int activeCount, out int combatCount, out float lowestPowerPct, out float lowestHullPct)
        {
            totalDrones = 0;
            activeCount = 0;
            combatCount = 0;
            lowestPowerPct = 100f;
            lowestHullPct = 100f;

            bool isServer = MyAPIGateway.Session != null && MyAPIGateway.Session.IsServer;

            foreach (var kvp in _droneStates)
            {
                var s = kvp.Value;
                if (s.LeaderGridId != leaderGridId) continue;

                totalDrones++;
                if (s.IsInCombatOverride) combatCount++;
                if (s.CurrentOrder != DroneOrderType.None || s.IsInCombatOverride) activeCount++;

                float pwr = s.SyncedPowerPercent;
                float hull = s.SyncedIntegrityPercent;
                if (isServer)
                {
                    IMyEntity ent;
                    if (MyAPIGateway.Entities.TryGetEntityById(s.DroneGridId, out ent) && !ent.MarkedForClose)
                    {
                        var g = ent as IMyCubeGrid;
                        float spd, h2;
                        if (g != null)
                            SampleGridTelemetry(g, out spd, out pwr, out h2, out hull);
                    }
                }

                if (pwr < lowestPowerPct) lowestPowerPct = pwr;
                if (hull < lowestHullPct) lowestHullPct = hull;
            }
        }
    }
}