using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Interfaces;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.ModAPI;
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
            Instance = this;
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(FleetSyncChannelId, OnFleetSyncReceived);

            if (MyAPIGateway.Session.IsServer)
            {
                LoadDroneStatesFromWorldStorage();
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
            MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(FleetSyncChannelId, OnFleetSyncReceived);

            if (MyAPIGateway.Session != null && MyAPIGateway.Session.IsServer && GridCommsSession.Instance != null)
            {
                GridCommsSession.Instance.OnPacketDelivered -= OnGridPacketDelivered;
            }
            _droneStates.Clear();
            OnFleetStateUpdated = null;
            Instance = null;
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
                                IsInCombatOverride = e.IsInCombatOverride
                            };
                        }
                    }
                    OnFleetStateUpdated?.Invoke();
                }
                catch { }
            }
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
                packet.Entries.Add(new DroneSyncEntry
                {
                    DroneGridId = kvp.Value.DroneGridId,
                    LeaderGridId = kvp.Value.LeaderGridId,
                    CurrentOrder = kvp.Value.CurrentOrder,
                    IsInCombatOverride = kvp.Value.IsInCombatOverride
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
                    if (cmd.HomePosition != Vector3D.Zero)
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

            Vector3D leaderVel = (Vector3D)leaderEnt.Physics.LinearVelocity;
            double distSq = Vector3D.DistanceSquared(droneGrid.GetPosition(), targetPos);
            double velDiffSq = ((Vector3D)droneGrid.Physics.LinearVelocity - leaderVel).LengthSquared();

            // 1. Always check orientation (automatically releases gyro override once within ~1.5 degrees)
            AlignGridToTargetOrientation(droneGrid, leaderMatrix);
            //AlignGridToTargetOrientation(droneGrid, leaderEnt.WorldMatrix);

            // 2. Positional drift tolerance: if within 5m of formation point and velocity-matched, let vanilla dampeners hold
            if (distSq <= 25.0 && velDiffSq <= 0.25)
            {
                ReleaseThrusterOverrides(droneGrid);
                SetGridDampeners(droneGrid, true);
                return;
            }

            // 3. Fly to formation slot & match leader velocity
            SetGridDampeners(droneGrid, true);
            FlyGridToTarget(droneGrid, targetPos, leaderVel, maxSpeed: 100.0);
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
                AlignGridToTargetOrientation(droneGrid, leaderEnt.WorldMatrix);
            }
            else
            {
                // Briefly use thrusters to match slot & velocity, then return to zero-thrust drift
                SetGridDampeners(droneGrid, true);
                FlyGridToTarget(droneGrid, targetPos, leaderVel, maxSpeed: 100.0);
                AlignGridToTargetOrientation(droneGrid, leaderEnt.WorldMatrix);
            }
        }
        private void UpdateReturnHomePhysics(IMyCubeGrid droneGrid, DroneState state)
        {
            double distSq = Vector3D.DistanceSquared(droneGrid.GetPosition(), state.HomePosition);
            if (distSq <= 225.0 && droneGrid.Physics.LinearVelocity.LengthSquared() <= 1.0f)
            {
                // Arrived at Home Base -> stop and hold position
                ReleaseAllFlightOverrides(droneGrid);
                SetGridDampeners(droneGrid, true);
                state.CurrentOrder = DroneOrderType.None;
                SaveDroneStatesToWorldStorage();
                BroadcastFleetSyncToAllClients();
                OnFleetStateUpdated?.Invoke();
                return;
            }
            FlyGridToTarget(droneGrid, state.HomePosition, Vector3D.Zero, maxSpeed: 100.0);
            FaceDirection(droneGrid, state.HomePosition - droneGrid.GetPosition());
        }
        private void UpdatePatrolPhysics(IMyCubeGrid droneGrid, DroneState state)
        {
            var waypoints = ParseWaypointsFromGrid(droneGrid);
            if (waypoints.Count == 0) return;
            int idx = state.PatrolWaypointIndex % waypoints.Count;
            Vector3D targetWp = waypoints[idx];
            if (Vector3D.DistanceSquared(droneGrid.GetPosition(), targetWp) <= 2500.0) // Within 50m
            {
                state.PatrolWaypointIndex = (idx + 1) % waypoints.Count;
                targetWp = waypoints[state.PatrolWaypointIndex];
            }
            FlyGridToTarget(droneGrid, targetWp, Vector3D.Zero, maxSpeed: 80.0);
            FaceDirection(droneGrid, targetWp - droneGrid.GetPosition());
        }
        /// 
        /// PD velocity/position controller that drives directional IMyThrust overrides
        /// to move the grid to targetPos and match targetVelocity (including gravity compensation).
        /// 
        private void FlyGridToTarget(IMyCubeGrid grid, Vector3D targetPos, Vector3D targetVelocity, double maxSpeed)
        {
            if (grid.Physics == null) return;
            float mass = grid.Physics.Mass;
            if (mass <= 0f) return;
            Vector3D posError = targetPos - grid.GetPosition();
            double distance = posError.Length();
            // Desired closing velocity proportional to distance, clamped to maxSpeed
            Vector3D desiredRelVel = Vector3D.Zero;
            if (distance > 0.25)
            {
                double desiredSpeed = Math.Min(maxSpeed, distance * 0.75);
                desiredRelVel = (posError / distance) * desiredSpeed;
            }
            Vector3D totalDesiredVel = targetVelocity + desiredRelVel;
            Vector3D velError = totalDesiredVel - (Vector3D)grid.Physics.LinearVelocity;
            // Required world acceleration = PD velocity correction - natural gravity
            Vector3D gravity = (Vector3D)grid.Physics.Gravity;
            Vector3D desiredAccel = (velError * 2.5) - gravity;
            Vector3D requiredWorldForce = desiredAccel * mass;
            // Convert world force into the grid's local orientation (Right=+X, Up=+Y, Backward=+Z)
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




        /*private void AlignGridToTargetOrientation(IMyCubeGrid droneGrid, MatrixD targetMatrix)
        {
            var blocks = new List<IMySlimBlock>();
            droneGrid.GetBlocks(blocks, b => b.FatBlock is IMyGyro && b.FatBlock.IsFunctional);
            if (blocks.Count == 0) return;

            MatrixD shipMatrix = GetShipReferenceMatrix(droneGrid);

            // 1. Primary alignment: rotate ship Forward to target Forward
            Vector3D fwdCross = Vector3D.Cross(shipMatrix.Forward, targetMatrix.Forward);
            double fwdDot = Vector3D.Dot(shipMatrix.Forward, targetMatrix.Forward);

            Vector3D rotAxisWorld;
            if (fwdDot < -0.999)
            {
                // 180 degrees opposite: rotate around ship's Up axis to break symmetry cleanly
                rotAxisWorld = shipMatrix.Up * Math.PI;
            }
            else
            {
                double angle = Math.Acos(MathHelper.Clamp(fwdDot, -1.0, 1.0));
                rotAxisWorld = fwdCross.LengthSquared() > 1e-12
                    ? Vector3D.Normalize(fwdCross) * angle
                    : Vector3D.Zero;
            }

            // 2. Roll alignment: once within ~30 degrees of target Forward, also align Up vector
            if (fwdDot > 0.85)
            {
                Vector3D upCross = Vector3D.Cross(shipMatrix.Up, targetMatrix.Up);
                rotAxisWorld += upCross * 0.8;
            }

            // 3. Subtract current angular velocity for strong damping (prevents overshoot/spinning)
            Vector3D worldAngVel = droneGrid.Physics != null
                ? (Vector3D)droneGrid.Physics.AngularVelocity
                : Vector3D.Zero;

            Vector3D desiredWorldAngVel = (rotAxisWorld * 1.5) - (worldAngVel * 1.2);

            foreach (var b in blocks)
            {
                var gyro = b.FatBlock as IMyGyro;
                if (gyro == null || !gyro.Enabled) continue;

                // Transform world angular velocity command into THIS gyro's local orientation
                MatrixD invGyroRot = MatrixD.Transpose(gyro.WorldMatrix.GetOrientation());
                Vector3D gyroLocal = Vector3D.TransformNormal(desiredWorldAngVel, invGyroRot);

                // Verified Space Engineers IMyGyro sign conventions:
                // Pitch: +X = nose up
                // Yaw:   -Y = nose right (VRage +Y is nose left, so Yaw MUST be negated!)
                // Roll:  -Z = roll right (VRage +Z is backward, so Roll MUST be negated!)
                float radToRpm = 9.5493f;
                gyro.GyroOverride = true;
                gyro.Pitch = MathHelper.Clamp((float)(gyroLocal.X * radToRpm), -10f, 10f);
                gyro.Yaw = MathHelper.Clamp((float)(-gyroLocal.Y * radToRpm), -10f, 10f);
                gyro.Roll = MathHelper.Clamp((float)(-gyroLocal.Z * radToRpm), -10f, 10f);
            }
        }*/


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
        private T GetFirstFunctionalBlock<T>(IMyCubeGrid grid) where T : class, IMyFunctionalBlock
        {
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts == null) return null;
            var blocks = new List<T>();
            gts.GetBlocksOfType(blocks, b => b.CubeGrid == grid && b.IsFunctional);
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
    }
}