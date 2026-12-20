using VRage.ModAPI;
using SpaceEngineers.Game.ModAPI;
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
        private const ushort RemoteActionChannelId = 49284;

        public static event Action OnFleetStateUpdated;

        private readonly Dictionary<long, DroneState> _droneStates = new Dictionary<long, DroneState>();
        private int _tickCounter;

        public override void LoadData()
        {
            try
            {
                Instance = this;
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(RemoteActionChannelId, OnRemoteActionReceived);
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
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(RemoteActionChannelId, OnRemoteActionReceived);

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
                OnFleetStateUpdated = null;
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

            if (state.IsAntennaOffline)
                return isSubLeader ? "[LEAD|NO-COMM]" : "[NO-COMM]";

            if (state.IsInCombatOverride)
                return isSubLeader ? "[LEAD|COMBAT]" : "[COMBAT]";

            if (!state.PropulsionEnabled)
                return isSubLeader ? "[LEAD|HOLD]" : "[HOLD]";

            if (state.CurrentOrder == DroneOrderType.FollowLeader && state.IsCoasting)
                return isSubLeader ? "[LEAD|COAST]" : "[COAST]";


            string orderTag;
            switch (state.CurrentOrder)
            {
                case DroneOrderType.FollowLeader: orderTag = "FOLLOW"; break;
                case DroneOrderType.Coast: orderTag = "COAST"; break;
                case DroneOrderType.ReturnHome: orderTag = "HOME"; break;
                case DroneOrderType.Patrol: orderTag = "PATROL"; break;
                case DroneOrderType.MoveToDestination: orderTag = "DEST"; break;
                case DroneOrderType.InterceptTarget: orderTag = "INTRCPT"; break;
                default:
                    if (state.LeaderGridId == 0)
                        return isSubLeader ? "[LEAD]" : "";
                    orderTag = (state.LeaderGridId == commandGridId) ? "LINKED" : "OTHER-LDR";
                    break;
            }

            return isSubLeader ? $"[LEAD|{orderTag}]" : $"[{orderTag}]";
        }
        public List<long> GetAllRegisteredGridIds()
        {
            return new List<long>(_droneStates.Keys);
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
                                SyncedIntegrityPercent = e.HullIntegrityPercent,
                                IsAntennaOffline = e.IsAntennaOffline,
                                IsCoasting = e.IsCoasting,
                                FailsafeBatteryEnabled = e.FailsafeBatteryEnabled,
                                FailsafeBatteryPercent = e.FailsafeBatteryPercent,
                                FailsafeHydrogenEnabled = e.FailsafeHydrogenEnabled,
                                FailsafeHydrogenPercent = e.FailsafeHydrogenPercent,
                                FailsafeHullEnabled = e.FailsafeHullEnabled,
                                FailsafeHullPercent = e.FailsafeHullPercent,
                                FailsafeNoCommEnabled = e.FailsafeNoCommEnabled,
                                FailsafeNoCommSeconds = e.FailsafeNoCommSeconds
                            };
                        }
                    }
                    OnFleetStateUpdated?.Invoke();
                }
                catch { }
            }
        }

        public void SendRemoteDroneAction(long droneGridId, DroneRemoteActionType action)
        {
            if (droneGridId == 0) return;
            var pkt = new DroneRemoteActionPacket
            {
                DroneGridId = droneGridId,
                Action = action
            };

            if (MyAPIGateway.Session.IsServer)
            {
                ProcessRemoteDroneActionOnServer(pkt, MyAPIGateway.Multiplayer.MyId);
            }
            else
            {
                byte[] bytes = MyAPIGateway.Utilities.SerializeToBinary(pkt);
                MyAPIGateway.Multiplayer.SendMessageToServer(RemoteActionChannelId, bytes, reliable: true);
            }
        }

        private void OnRemoteActionReceived(ushort handlerId, byte[] rawBytes, ulong senderSteamId, bool isFromServer)
        {
            if (!MyAPIGateway.Session.IsServer || isFromServer || rawBytes == null || rawBytes.Length == 0)
                return;

            try
            {
                var pkt = MyAPIGateway.Utilities.SerializeFromBinary<DroneRemoteActionPacket>(rawBytes);
                if (pkt != null)
                    ProcessRemoteDroneActionOnServer(pkt, senderSteamId);
            }
            catch { }
        }

        private void ProcessRemoteDroneActionOnServer(DroneRemoteActionPacket pkt, ulong senderSteamId)
        {
            var rawGrid = MyAPIGateway.Entities.GetEntityById(pkt.DroneGridId) as IMyCubeGrid;
            if (rawGrid == null || rawGrid.MarkedForClose) return;

            var droneGrid = rawGrid.GetTopMostParent() as IMyCubeGrid ?? rawGrid;

            long playerId = MyAPIGateway.Players.TryGetIdentityId(senderSteamId);
            if (playerId != 0)
            {
                var rel = GetGridRelationToPlayer(droneGrid, playerId);
                if (rel == MyRelationsBetweenPlayerAndBlock.Enemies || rel == MyRelationsBetweenPlayerAndBlock.Neutral)
                    return;
            }

            DroneState state;
            _droneStates.TryGetValue(droneGrid.EntityId, out state);
            long leaderId = state != null ? state.LeaderGridId : 0;

            string feedback = null;
            switch (pkt.Action)
            {
                case DroneRemoteActionType.AddPatrolWaypoint:
                    ExecuteDroneOrder(droneGrid, new DroneCommandPayload
                    {
                        Order = DroneOrderType.AddPatrolWaypoint,
                        TargetDroneGridId = droneGrid.EntityId,
                        LeaderGridId = leaderId,
                        HomePosition = Vector3D.Zero // Uses droneGrid.GetPosition()
                    });
                    int wpCount = GetPatrolWaypointCount(droneGrid.EntityId);
                    feedback = $"{droneGrid.DisplayName}: Added Patrol Waypoint #{wpCount}";
                    break;

                case DroneRemoteActionType.ClearPatrolWaypoints:
                    ExecuteDroneOrder(droneGrid, new DroneCommandPayload
                    {
                        Order = DroneOrderType.ClearPatrolWaypoints,
                        TargetDroneGridId = droneGrid.EntityId,
                        LeaderGridId = leaderId
                    });
                    feedback = $"{droneGrid.DisplayName}: Cleared Patrol Waypoints";
                    break;

                case DroneRemoteActionType.TogglePatrol:
                    if (state != null && state.CurrentOrder == DroneOrderType.Patrol)
                    {
                        ExecuteDroneOrder(droneGrid, new DroneCommandPayload
                        {
                            Order = DroneOrderType.StopFollow,
                            TargetDroneGridId = droneGrid.EntityId,
                            LeaderGridId = leaderId
                        });
                        feedback = $"{droneGrid.DisplayName}: Patrol Stopped";
                    }
                    else
                    {
                        int count = GetPatrolWaypointCount(droneGrid.EntityId);
                        if (count == 0)
                        {
                            feedback = $"{droneGrid.DisplayName}: No patrol waypoints set!";
                        }
                        else
                        {
                            ExecuteDroneOrder(droneGrid, new DroneCommandPayload
                            {
                                Order = DroneOrderType.Patrol,
                                TargetDroneGridId = droneGrid.EntityId,
                                LeaderGridId = leaderId
                            });
                            feedback = $"{droneGrid.DisplayName}: Patrol Started ({count} WPs)";
                        }
                    }
                    break;

                case DroneRemoteActionType.FollowLeader:
                    if (leaderId == 0)
                    {
                        feedback = $"{droneGrid.DisplayName}: No leader assigned!";
                    }
                    else
                    {
                        ExecuteDroneOrder(droneGrid, new DroneCommandPayload
                        {
                            Order = DroneOrderType.FollowLeader,
                            TargetDroneGridId = droneGrid.EntityId,
                            LeaderGridId = leaderId
                        });
                        feedback = $"{droneGrid.DisplayName}: Following Leader";
                    }
                    break;

                case DroneRemoteActionType.ReturnHome:
                    Vector3D rootHome;
                    long rootLeaderId;
                    if (state == null || !TryResolveRootHome(state, out rootHome, out rootLeaderId))
                    {
                        feedback = $"{droneGrid.DisplayName}: No home position set!";
                    }
                    else
                    {
                        ExecuteDroneOrder(droneGrid, new DroneCommandPayload
                        {
                            Order = DroneOrderType.ReturnHome,
                            TargetDroneGridId = droneGrid.EntityId,
                            LeaderGridId = rootLeaderId
                        });
                        feedback = $"{droneGrid.DisplayName}: Returning Home";
                    }
                    break;

                case DroneRemoteActionType.StopHold:
                    ExecuteDroneOrder(droneGrid, new DroneCommandPayload
                    {
                        Order = DroneOrderType.StopFollow,
                        TargetDroneGridId = droneGrid.EntityId,
                        LeaderGridId = leaderId
                    });
                    feedback = $"{droneGrid.DisplayName}: Holding Position";
                    break;
            }

            if (!string.IsNullOrEmpty(feedback) && senderSteamId == MyAPIGateway.Multiplayer.MyId)
            {
                MyAPIGateway.Utilities.ShowMessage("MadMod Drone", feedback);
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
                    IsAntennaOffline = kvp.Value.IsAntennaOffline,
                    IsCoasting = kvp.Value.IsCoasting,
                    FailsafeBatteryEnabled = kvp.Value.FailsafeBatteryEnabled,
                    FailsafeBatteryPercent = kvp.Value.FailsafeBatteryPercent,
                    FailsafeHydrogenEnabled = kvp.Value.FailsafeHydrogenEnabled,
                    FailsafeHydrogenPercent = kvp.Value.FailsafeHydrogenPercent,
                    FailsafeHullEnabled = kvp.Value.FailsafeHullEnabled,
                    FailsafeHullPercent = kvp.Value.FailsafeHullPercent,
                    FailsafeNoCommEnabled = kvp.Value.FailsafeNoCommEnabled,
                    FailsafeNoCommSeconds = kvp.Value.FailsafeNoCommSeconds,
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
            if (droneGrid.GetTopMostParent() != droneGrid) return;
            if (!IsPrimaryGridOfConstruct(droneGrid)) return;

            DroneState state;
            if (!_droneStates.TryGetValue(droneGrid.EntityId, out state))
            {
                state = new DroneState { DroneGridId = droneGrid.EntityId };
                _droneStates[droneGrid.EntityId] = state;
            }
            var moveBlock = GetFirstFunctionalBlock<IMyFlightMovementBlock>(droneGrid);
            var offensiveBlock = GetFirstFunctionalBlock<IMyOffensiveCombatBlock>(droneGrid);
            var defensiveBlock = GetFirstFunctionalBlock<IMyDefensiveCombatBlock>(droneGrid);
            var basicBlock = GetFirstFunctionalBlock<IMyBasicMissionBlock>(droneGrid);

            EnsureAiBehaviorOn(moveBlock);
            EnsureAiBehaviorOn(offensiveBlock);
            EnsureAiBehaviorOn(defensiveBlock);
            EnsureAiBehaviorOn(basicBlock);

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
                    if (moveBlock != null && moveBlock.Enabled)
                        moveBlock.Enabled = false;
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
                    if (moveBlock != null && moveBlock.Enabled)
                        moveBlock.Enabled = false;
                    if (!state.HasFormationOffset)
                        CaptureFormationOffset(droneGrid, state);
                    state.CurrentOrder = DroneOrderType.Coast;
                    break;
                case DroneOrderType.ReturnHome:
                    Vector3D targetHome;
                    long targetRootId;
                    if (!TryResolveRootHome(state, out targetHome, out targetRootId))
                        return;

                    state.IsInCombatOverride = false;
                    state.PropulsionEnabled = true;
                    if (moveBlock != null && moveBlock.Enabled)
                        moveBlock.Enabled = false;
                    SetGridDampeners(droneGrid, true);
                    state.CurrentOrder = DroneOrderType.ReturnHome;
                    break;
                case DroneOrderType.Patrol:
                    state.IsInCombatOverride = false;
                    state.PropulsionEnabled = true;
                    state.PatrolWaypointIndex = 0;
                    if (moveBlock != null && moveBlock.Enabled)
                        moveBlock.Enabled = false;
                    SetGridDampeners(droneGrid, true);
                    state.CurrentOrder = DroneOrderType.Patrol;
                    break;
                case DroneOrderType.ClearHomePosition:
                    state.HomePosition = Vector3D.Zero;
                    state.HasHomePosition = false;
                    break;
                case DroneOrderType.SetHomePosition:
                    Vector3D homePos = cmd.HomePosition != Vector3D.Zero ? cmd.HomePosition : droneGrid.GetPosition();
                    if (homePos != Vector3D.Zero)
                    {
                        state.HomePosition = homePos;
                        state.HasHomePosition = true;
                    }
                    break;
                case DroneOrderType.AddPatrolWaypoint:
                    Vector3D wpPos = cmd.HomePosition != Vector3D.Zero ? cmd.HomePosition : droneGrid.GetPosition();
                    if (wpPos != Vector3D.Zero)
                    {
                        if (state.PatrolWaypoints == null)
                            state.PatrolWaypoints = new List<Vector3D>();
                        state.PatrolWaypoints.Add(wpPos);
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
                case DroneOrderType.MoveToDestination:
                    if (cmd.HomePosition == Vector3D.Zero) return;
                    state.TargetDestination = cmd.HomePosition;
                    state.TargetEntityId = cmd.TargetEntityId;
                    state.HasTargetDestination = true;
                    state.IsInCombatOverride = false;
                    state.PropulsionEnabled = true;
                    if (moveBlock != null && moveBlock.Enabled)
                        moveBlock.Enabled = false;
                    SetGridDampeners(droneGrid, true);
                    state.CurrentOrder = DroneOrderType.MoveToDestination;
                    break;
                case DroneOrderType.InterceptTarget:
                    {
                        var leaderNav = LidarNavSession.Instance?.GetOrCreateNavState(cmd.LeaderGridId);
                        if (leaderNav == null || !leaderNav.IsTargetLocked || leaderNav.LockedEntityId == 0)
                            return;

                        var lockedEnt = MyAPIGateway.Entities.GetEntityById(leaderNav.LockedEntityId);
                        if (lockedEnt == null || lockedEnt.MarkedForClose)
                            return;

                        IMyEntity rootTarget = lockedEnt.GetTopMostParent() ?? lockedEnt;
                        state.TargetEntityId = rootTarget.EntityId;
                        state.TargetDestination = rootTarget.WorldVolume.Center;
                        state.HasTargetDestination = true;
                        state.IsInCombatOverride = false;
                        state.PropulsionEnabled = true;

                        if (moveBlock != null && moveBlock.Enabled)
                            moveBlock.Enabled = false;

                        SetGridDampeners(droneGrid, true);
                        state.CurrentOrder = DroneOrderType.InterceptTarget;

                        // Keep streaming live coordinates from leader while locked
                        leaderNav.IsStreamingDestinToDrones = true;
                        leaderNav.ActiveDroneStreamOrder = DroneOrderType.InterceptTarget;
                    }
                    break;
                case DroneOrderType.ClearDestination:
                    state.HasTargetDestination = false;
                    state.TargetDestination = Vector3D.Zero;
                    state.TargetEntityId = 0;
                    if (state.HasHomePosition)
                    {
                        state.IsInCombatOverride = false;
                        state.PropulsionEnabled = true;
                        if (moveBlock != null && moveBlock.Enabled)
                            moveBlock.Enabled = false;
                        SetGridDampeners(droneGrid, true);
                        state.CurrentOrder = DroneOrderType.ReturnHome;
                    }
                    else
                    {
                        state.CurrentOrder = DroneOrderType.None;
                        ReleaseAllFlightOverrides(droneGrid);
                        SetGridDampeners(droneGrid, true);
                    }
                    break;
                case DroneOrderType.ToggleMoveAI:
                    if (moveBlock != null)
                    {
                        EnsureAiBehaviorOn(moveBlock);
                        moveBlock.Enabled = !moveBlock.Enabled;
                        if (!moveBlock.Enabled && state.IsInCombatOverride)
                        {
                            state.IsInCombatOverride = false;
                            DroneOrderType resumeOrder = state.PreCombatOrder != DroneOrderType.None
                                ? state.PreCombatOrder
                                : DroneOrderType.FollowLeader;
                            ExecuteDroneOrder(droneGrid, new DroneCommandPayload
                            {
                                Order = resumeOrder,
                                TargetDroneGridId = droneGrid.EntityId,
                                LeaderGridId = state.LeaderGridId
                            });
                            return;
                        }
                    }
                    break;
                case DroneOrderType.SetFailsafePolicy:
                    switch (cmd.FailsafeRuleIndex)
                    {
                        case 1: // Battery
                            if (cmd.FailsafeToggleOnly) state.FailsafeBatteryEnabled = !state.FailsafeBatteryEnabled;
                            else state.FailsafeBatteryPercent = MathHelper.Clamp(cmd.FailsafeValue, 1f, 95f);
                            break;
                        case 2: // Hydrogen
                            if (cmd.FailsafeToggleOnly) state.FailsafeHydrogenEnabled = !state.FailsafeHydrogenEnabled;
                            else state.FailsafeHydrogenPercent = MathHelper.Clamp(cmd.FailsafeValue, 1f, 95f);
                            break;
                        case 3: // Hull Integrity
                            if (cmd.FailsafeToggleOnly) state.FailsafeHullEnabled = !state.FailsafeHullEnabled;
                            else state.FailsafeHullPercent = MathHelper.Clamp(cmd.FailsafeValue, 5f, 99f);
                            break;
                        case 4: // Prolonged [NO-COMM]
                            if (cmd.FailsafeToggleOnly) state.FailsafeNoCommEnabled = !state.FailsafeNoCommEnabled;
                            else state.FailsafeNoCommSeconds = MathHelper.Clamp((int)Math.Round(cmd.FailsafeValue), 5, 600);
                            break;
                    }
                    state.FailsafeTriggered = false;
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

            IMyEntity leaderEnt;
            double leaderRadius = 50.0;
            if (MyAPIGateway.Entities.TryGetEntityById(leaderGridId, out leaderEnt) && !leaderEnt.MarkedForClose)
            {
                leaderRadius = Math.Max(15.0, leaderEnt.WorldVolume.Radius);
            }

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
                double droneRadius = Math.Max(5.0, grid.WorldVolume.Radius);
                double safeSpacing = leaderRadius + droneRadius + 65.0;

                int rank = (i / 2) + 1;
                double sideSign = (i % 2 == 0) ? 1.0 : -1.0;

                switch (preset)
                {
                    case FormationPresetType.VWedge:
                        state.FormationLocalOffset = new Vector3D(sideSign * safeSpacing * rank, 0.0, safeSpacing * rank);
                        break;
                    case FormationPresetType.LineAbreast:
                        state.FormationLocalOffset = new Vector3D(sideSign * safeSpacing * rank, 0.0, 0.0);
                        break;
                    case FormationPresetType.Column:
                        state.FormationLocalOffset = new Vector3D(0.0, 0.0, safeSpacing * (i + 1));
                        break;
                    case FormationPresetType.EchelonRight:
                        state.FormationLocalOffset = new Vector3D(safeSpacing * (i + 1), 15.0 * (i + 1), safeSpacing * (i + 1));
                        break;
                }
                state.HasFormationOffset = true;
                state.IsInCombatOverride = false;
                state.PropulsionEnabled = true;
                state.CurrentOrder = DroneOrderType.FollowLeader;
                var subMove = GetFirstFunctionalBlock<IMyFlightMovementBlock>(grid);
                if (subMove != null)
                {
                    EnsureAiBehaviorOn(subMove);
                    if (subMove.Enabled) subMove.Enabled = false;
                }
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

            var leaderGrid = leaderEnt as IMyCubeGrid;
            MatrixD leaderMatrix = leaderGrid != null ? GetShipReferenceMatrix(leaderGrid) : leaderEnt.WorldMatrix;

            Vector3D worldDelta = droneGrid.GetPosition() - leaderMatrix.Translation;
            MatrixD invLeaderRot = MatrixD.Transpose(leaderMatrix.GetOrientation());
            Vector3D localOffset = Vector3D.TransformNormal(worldDelta, invLeaderRot);

            if (localOffset.LengthSquared() < 225.0)
                localOffset = new Vector3D(50.0, 0.0, 50.0);

            state.FormationLocalOffset = localOffset;
            state.HasFormationOffset = true;
        }

        private int GetHierarchyDepth(long gridId)
        {
            int depth = 0;
            long current = gridId;
            var visited = new HashSet<long>();
            while (current != 0 && visited.Add(current))
            {
                DroneState st;
                if (_droneStates.TryGetValue(current, out st) && st.LeaderGridId != 0)
                {
                    depth++;
                    current = st.LeaderGridId;
                }
                else
                {
                    break;
                }
            }
            return depth;
        }

        private bool IsPrimaryGridOfConstruct(IMyCubeGrid grid)
        {
            if (grid == null || grid.MarkedForClose) return false;

            var mechGroup = new HashSet<IMyCubeGrid>();
            MyAPIGateway.GridGroups.GetGroup(grid, GridLinkTypeEnum.Mechanical, mechGroup);
            if (mechGroup.Count <= 1) return true;

            IMyCubeGrid primary = null;
            double bestRadius = -1.0;
            foreach (var mg in mechGroup)
            {
                if (mg == null || mg.MarkedForClose || mg.IsStatic) continue;
                double r = mg.WorldVolume.Radius;
                if (r > bestRadius)
                {
                    bestRadius = r;
                    primary = mg;
                }
            }
            return primary == null || primary.EntityId == grid.EntityId;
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

            // Sort topologically: tier-1 drones update before tier-2+ sub-followers
            var orderedIds = new List<long>(_droneStates.Keys);
            orderedIds.Sort((a, b) => GetHierarchyDepth(a).CompareTo(GetHierarchyDepth(b)));

            foreach (long droneId in orderedIds)
            {
                DroneState state;
                if (!_droneStates.TryGetValue(droneId, out state))
                    continue;

                IMyEntity ent;
                if (!MyAPIGateway.Entities.TryGetEntityById(droneId, out ent) || ent.MarkedForClose)
                {
                    toRemove.Add(droneId);
                    continue;
                }
                var droneGrid = ent as IMyCubeGrid;
                if (droneGrid == null || droneGrid.Physics == null || droneGrid.IsStatic)
                    continue;
                if (droneGrid.GetTopMostParent() != droneGrid)
                {
                    toRemove.Add(droneId);
                    continue;
                }
                if (!IsPrimaryGridOfConstruct(droneGrid))
                {
                    toRemove.Add(droneId);
                    continue;
                }

                // 1. Player seated in cockpit: immediately cancel order and yield full manual control
                if (IsGridControlledByPlayer(droneGrid) && state.CurrentOrder != DroneOrderType.ReturnHome)
                {
                    if (state.CurrentOrder != DroneOrderType.None || state.IsInCombatOverride)
                    {
                        state.CurrentOrder = DroneOrderType.None;
                        state.IsInCombatOverride = false;
                        ReleaseAllFlightOverrides(droneGrid);
                        SetGridDampeners(droneGrid, true);
                        SaveDroneStatesToWorldStorage();
                        BroadcastFleetSyncToAllClients();
                        OnFleetStateUpdated?.Invoke();
                    }
                    continue;
                }

                // 2. Antenna Off / Out of Range: pause orders unless [NO-COMM] failsafe triggered ReturnHome
                bool antennaOffline = !IsDroneInCommsRange(droneGrid, state);
                if (antennaOffline)
                {

                    //if (state.OfflineTicksCounter == 1 || state.OfflineTicksCounter % 300 == 0)
                    // MyAPIGateway.Utilities.ShowMessage("DEBUG MadMod", $"{droneGrid.DisplayName} NO-COMM: {state.OfflineTicksCounter}/{state.FailsafeNoCommSeconds * 60} (En:{state.FailsafeNoCommEnabled}, Trig:{state.FailsafeTriggered})");

                    state.OfflineTicksCounter++;
                    if (!state.IsAntennaOffline)
                    {
                        state.IsAntennaOffline = true;
                        state.IsInCombatOverride = false;
                        ReleaseAllFlightOverrides(droneGrid);
                        SetGridDampeners(droneGrid, true);
                        BroadcastFleetSyncToAllClients();
                        OnFleetStateUpdated?.Invoke();
                    }

                    bool noCommTripped = state.FailsafeNoCommEnabled
                        && state.OfflineTicksCounter >= state.FailsafeNoCommSeconds * 60;
                    if (noCommTripped && !state.FailsafeTriggered)
                    {
                        TriggerAutoReturnHome(droneGrid, state);
                    }

                    // Only let execution fall through to flight physics if [NO-COMM] failsafe triggered ReturnHome
                    if (!(state.CurrentOrder == DroneOrderType.ReturnHome && state.FailsafeTriggered))
                    {
                        ReleaseAllFlightOverrides(droneGrid);
                        continue;
                    }
                }
                else
                {
                    state.OfflineTicksCounter = 0;
                    if (state.IsAntennaOffline)
                    {
                        state.IsAntennaOffline = false;
                        BroadcastFleetSyncToAllClients();
                        OnFleetStateUpdated?.Invoke();
                    }
                }

                // 3. Magnetic plate / landing gear locked or docked to leader: hold overrides while parked
                if (IsGridDockedOrLocked(droneGrid, state.LeaderGridId))
                {
                    ReleaseAllFlightOverrides(droneGrid);
                    continue;
                }

                if (checkCombat)
                {
                    CheckCombatOverrideAndAutoResume(droneGrid, state);

                    // Evaluate Battery, Hydrogen, and Hull Integrity failsafe thresholds once per second
                    if (!state.FailsafeTriggered && state.CurrentOrder != DroneOrderType.ReturnHome)
                    {
                        float spd, pwr, h2, hull;
                        SampleGridTelemetry(droneGrid, out spd, out pwr, out h2, out hull);
                        state.SyncedSpeed = spd;
                        state.SyncedPowerPercent = pwr;
                        state.SyncedHydrogenPercent = h2;
                        state.SyncedIntegrityPercent = hull;

                        bool batteryLow = state.FailsafeBatteryEnabled && pwr <= state.FailsafeBatteryPercent;
                        bool hydrogenLow = state.FailsafeHydrogenEnabled && h2 >= 0f && h2 <= state.FailsafeHydrogenPercent;
                        bool hullLow = state.FailsafeHullEnabled && hull <= state.FailsafeHullPercent;

                        if (batteryLow || hydrogenLow || hullLow)
                        {
                            TriggerAutoReturnHome(droneGrid, state);
                        }
                    }
                }

                if (state.IsInCombatOverride)
                    continue;
                if (!state.PropulsionEnabled)
                    continue;

                switch (state.CurrentOrder)
                {
                    case DroneOrderType.FollowLeader:
                        if (state.LeaderGridId != 0)
                            UpdateFollowLeaderPhysics(droneGrid, state);
                        state.FailsafeTriggered = false;
                        break;
                    case DroneOrderType.ReturnHome:
                        Vector3D resolvedHome;
                        long resolvedRootId;
                        if (TryResolveRootHome(state, out resolvedHome, out resolvedRootId))
                            UpdateReturnHomePhysics(droneGrid, state);
                        break;
                    case DroneOrderType.Patrol:
                        UpdatePatrolPhysics(droneGrid, state);
                        state.FailsafeTriggered = false;
                        break;
                    case DroneOrderType.MoveToDestination:
                        if (state.HasTargetDestination)
                            UpdateMoveToDestinationPhysics(droneGrid, state);
                        state.FailsafeTriggered = false;
                        break;
                    case DroneOrderType.InterceptTarget:
                        UpdateInterceptTargetPhysics(droneGrid, state);
                        state.FailsafeTriggered = false;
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

        private void TriggerAutoReturnHome(IMyCubeGrid droneGrid, DroneState state)
        {
            if (droneGrid == null || state == null)
                return;

            Vector3D resolvedHome;
            long resolvedRootId;
            if (!TryResolveRootHome(state, out resolvedHome, out resolvedRootId))
                return;

            /*if (!TryResolveRootHome(state, out resolvedHome, out resolvedRootId))
            {
                MyAPIGateway.Utilities.ShowMessage("DEBUG MadMod", $"{droneGrid.DisplayName}: Failsafe skipped (no Home set)");
                return;
            }
            MyAPIGateway.Utilities.ShowMessage("DEBUG MadMod", $"{droneGrid.DisplayName}: Auto-Return Home triggered!");*/

            state.FailsafeTriggered = true;
            state.IsInCombatOverride = false;
            state.PropulsionEnabled = true;

            var moveBlock = GetFirstFunctionalBlock<IMyFlightMovementBlock>(droneGrid);
            if (moveBlock != null && moveBlock.Enabled)
                moveBlock.Enabled = false;

            SetGridDampeners(droneGrid, true);
            state.CurrentOrder = DroneOrderType.ReturnHome;

            SaveDroneStatesToWorldStorage();
            BroadcastFleetSyncToAllClients();
            OnFleetStateUpdated?.Invoke();
        }

        private bool IsGridControlledByPlayer(IMyCubeGrid grid)
        {
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts == null) return false;

            var cockpits = new List<IMyCockpit>();
            gts.GetBlocksOfType(cockpits, c => c.CubeGrid == grid && (c.Pilot != null || c.IsUnderControl));
            return cockpits.Count > 0;

        }

        private bool IsGridDockedOrLocked(IMyCubeGrid droneGrid, long leaderGridId)
        {
            if (leaderGridId != 0)
            {
                IMyEntity leaderEnt;
                if (MyAPIGateway.Entities.TryGetEntityById(leaderGridId, out leaderEnt) && !leaderEnt.MarkedForClose)
                {
                    var leaderGrid = leaderEnt as IMyCubeGrid;
                    if (leaderGrid != null && droneGrid.IsSameConstructAs(leaderGrid))
                        return true;
                }
            }

            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(droneGrid);
            if (gts == null) return false;

            var gears = new List<IMyLandingGear>();
            gts.GetBlocksOfType(gears, g => g.CubeGrid == droneGrid && g.IsLocked);
            return gears.Count > 0;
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

        private void UpdateMoveToDestinationPhysics(IMyCubeGrid droneGrid, DroneState state)
        {
            // Apply deterministic radial standoff around target so multiple drones don't collide at the exact coordinate
            double radius = (GridCommsNetworkManager.Settings != null && GridCommsNetworkManager.Settings.ParkingStandoffRadiusMeters >= 10.0)
                ? GridCommsNetworkManager.Settings.ParkingStandoffRadiusMeters
                : 80.0;
            int slotIndex = (int)(Math.Abs(state.DroneGridId) % 12);
            double angleRad = slotIndex * (Math.PI * 2.0 / 12.0);

            IMyEntity targetEnt = null;
            var targetVel = Vector3D.Zero;
            if (state.TargetEntityId != 0)
            {
                if (MyAPIGateway.Entities.TryGetEntityById(state.TargetEntityId, out targetEnt) && !targetEnt.MarkedForClose && targetEnt.Physics != null)
                {
                    IMyEntity rootTarget = targetEnt.GetTopMostParent() ?? targetEnt;
                    state.TargetDestination = rootTarget.GetPosition();
                    state.TargetDestination = rootTarget.WorldVolume.Center;
                    targetVel = rootTarget.Physics != null ? (Vector3D)rootTarget.Physics.LinearVelocity : Vector3D.Zero;
                }
            }

            Vector3D destSlot = state.TargetDestination + new Vector3D(Math.Cos(angleRad) * radius, 25.0, Math.Sin(angleRad) * radius);
            double distSq = Vector3D.DistanceSquared(droneGrid.GetPosition(), destSlot);
            float speedSq = droneGrid.Physics.LinearVelocity.LengthSquared();

            if (state.TargetEntityId == 0 && distSq <= 400.0 && speedSq <= 2.25f)
            {
                ReleaseAllFlightOverrides(droneGrid);
                SetGridDampeners(droneGrid, true);
                state.CurrentOrder = DroneOrderType.None;
                SaveDroneStatesToWorldStorage();
                BroadcastFleetSyncToAllClients();
                OnFleetStateUpdated?.Invoke();
                return;
            }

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

            double approachMaxSpeed = 60.0;
            if (distSq <= 5625.0) approachMaxSpeed = 8.0;
            else if (distSq <= 90000.0) approachMaxSpeed = 20.0;

            Vector3D navTarget = GetEffectiveNavigationTarget(droneGrid, state, destSlot);
            navTarget = ApplyFleetProximityAvoidance(droneGrid, navTarget);
            SetGridDampeners(droneGrid, false);
            FlyGridToTarget(droneGrid, navTarget, targetVel, maxSpeed: approachMaxSpeed, brakingDecel: 4.5);

            if (distSq > 625.0)
                FaceDirection(droneGrid, navTarget - droneGrid.GetPosition());
            else
                ReleaseGyroOverrides(droneGrid);
        }

        private void UpdateInterceptTargetPhysics(IMyCubeGrid droneGrid, DroneState state)
        {
            if (state.TargetEntityId == 0)
            {
                ReleaseAllFlightOverrides(droneGrid);
                SetGridDampeners(droneGrid, true);
                state.CurrentOrder = DroneOrderType.None;
                SaveDroneStatesToWorldStorage();
                BroadcastFleetSyncToAllClients();
                OnFleetStateUpdated?.Invoke();
                return;
            }

            IMyEntity targetEnt;
            if (!MyAPIGateway.Entities.TryGetEntityById(state.TargetEntityId, out targetEnt) || targetEnt.MarkedForClose)
            {
                state.TargetEntityId = 0;
                state.HasTargetDestination = false;
                ReleaseAllFlightOverrides(droneGrid);
                SetGridDampeners(droneGrid, true);
                state.CurrentOrder = DroneOrderType.None;
                SaveDroneStatesToWorldStorage();
                BroadcastFleetSyncToAllClients();
                OnFleetStateUpdated?.Invoke();
                return;
            }

            IMyEntity rootTarget = targetEnt.GetTopMostParent() ?? targetEnt;
            Vector3D targetCenter = rootTarget.WorldVolume.Center;
            Vector3D targetVel = rootTarget.Physics != null ? (Vector3D)rootTarget.Physics.LinearVelocity : Vector3D.Zero;
            state.TargetDestination = targetCenter;

            Vector3D myPos = droneGrid.GetPosition();
            Vector3D toTarget = targetCenter - myPos;
            double dist = toTarget.Length();

            double maxSpeed = GetDroneSpeedLimit(droneGrid, 100.0);
            Vector3D curVel = (Vector3D)droneGrid.Physics.LinearVelocity;

            // Proportional lead prediction so drones intercept moving targets cleanly
            Vector3D aimPoint = targetCenter;
            if (dist > 1.0 && targetVel.LengthSquared() > 0.25)
            {
                Vector3D toTargetDir = toTarget / dist;
                double closingRate = Math.Max(15.0, Vector3D.Dot(curVel - targetVel, toTargetDir));
                double tGo = MathHelper.Clamp(dist / closingRate, 0.0, 12.0);
                aimPoint = targetCenter + (targetVel * tGo);
            }

            // Keep asteroid and friendly-fleet avoidance active so drones don't hit teammates or rocks
            Vector3D navTarget = GetEffectiveNavigationTarget(droneGrid, state, aimPoint);
            navTarget = ApplyFleetProximityAvoidance(droneGrid, navTarget);

            // Command a velocity vector past the intercept point so FlyGridToTarget never decelerates before impact
            Vector3D interceptDir = Vector3D.Normalize(navTarget - myPos);
            Vector3D overshootTarget = navTarget + (interceptDir * 500.0);

            SetGridDampeners(droneGrid, false);
            FlyGridToTarget(droneGrid, overshootTarget, targetVel, maxSpeed: maxSpeed, brakingDecel: 0.1);
            FaceDirection(droneGrid, navTarget - myPos);
        }

        private bool IsRootLeaderCoasting(IMyCubeGrid droneGrid)
        {
            if (droneGrid == null || droneGrid.Physics == null)
                return false;

            // Never coast inside planetary gravity
            if (droneGrid.Physics.Gravity.LengthSquared() > 0.01f)
                return false;

            long rootLeaderId = GetRootLeaderId(droneGrid.EntityId);
            if (rootLeaderId == 0)
                return false;

            var rootGrid = MyAPIGateway.Entities.GetEntityById(rootLeaderId) as IMyCubeGrid;
            if (rootGrid == null || rootGrid.MarkedForClose || rootGrid.Physics == null)
                return false;

            // Static stations or stopped leaders are parked—never coast, keep dampeners enabled
            if (rootGrid.IsStatic || rootGrid.Physics.LinearVelocity.LengthSquared() <= 0.01f)
                return false;

            // Static stations or stopped leaders are parked—never coast, keep dampeners enabled
            if (rootGrid.IsStatic || rootGrid.Physics.LinearVelocity.LengthSquared() <= 0.01f)
                return false;

            return true;
        }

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

            Vector3D targetPos = leaderMatrix.Translation +
                Vector3D.TransformNormal(state.FormationLocalOffset, leaderMatrix.GetOrientation());

            Vector3D navTarget = GetEffectiveNavigationTarget(droneGrid, state, targetPos);
            Vector3D leaderVel = (Vector3D)leaderEnt.Physics.LinearVelocity;

            double distSq = Vector3D.DistanceSquared(droneGrid.GetPosition(), targetPos);
            double velDiffSq = ((Vector3D)droneGrid.Physics.LinearVelocity - leaderVel).LengthSquared();

            if (distSq > 3600.0)
            {
                FaceDirection(droneGrid, navTarget - droneGrid.GetPosition());
            }
            else
            {
                AlignGridToTargetOrientation(droneGrid, leaderMatrix);
            }

            bool inZeroG = droneGrid.Physics.Gravity.LengthSquared() <= 0.01f;
            bool shouldCoast = IsRootLeaderCoasting(droneGrid);

            if (shouldCoast)
            {
                // Once settled into formation slot and matched velocity, kill overrides & dampeners to drift
                if (distSq <= 225.0 && velDiffSq <= 0.25)
                {
                    ReleaseThrusterOverrides(droneGrid);
                    SetGridDampeners(droneGrid, false);

                    if (!state.IsCoasting)
                    {
                        state.IsCoasting = true;
                        BroadcastFleetSyncToAllClients();
                        OnFleetStateUpdated?.Invoke();
                    }
                    return;
                }
            }
            else if (state.IsCoasting)
            {
                // Root leader re-enabled dampeners or entered gravity -> immediately resume powered station-keeping
                state.IsCoasting = false;
                SetGridDampeners(droneGrid, !inZeroG);
                BroadcastFleetSyncToAllClients();
                OnFleetStateUpdated?.Invoke();
            }

            if (!shouldCoast && distSq <= 25.0 && velDiffSq <= 0.16)
            {
                ReleaseThrusterOverrides(droneGrid);
                SetGridDampeners(droneGrid, true);
                return;
            }

            // Close-range leader hull clearance: push waypoint radially outside leader's safety sphere
            double minSafeDist = Math.Max(15.0, leaderEnt.WorldVolume.Radius) + Math.Max(5.0, droneGrid.WorldVolume.Radius) + 25.0;
            Vector3D fromLeader = droneGrid.GetPosition() - leaderMatrix.Translation;
            double distToLeader = fromLeader.Length();
            navTarget = ApplyFleetProximityAvoidance(droneGrid, navTarget);

            SetGridDampeners(droneGrid, false);
            FlyGridToTarget(droneGrid, navTarget, leaderVel, maxSpeed: 100.0, brakingDecel: 4.5);
        }

        private void UpdateSpaceCoastPhysics(IMyCubeGrid droneGrid, DroneState state)
        {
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
            Vector3D targetPos = leaderMatrix.Translation +
    Vector3D.TransformNormal(state.FormationLocalOffset, leaderMatrix.GetOrientation());
            Vector3D leaderVel = (Vector3D)leaderEnt.Physics.LinearVelocity;
            double distSq = Vector3D.DistanceSquared(droneGrid.GetPosition(), targetPos);
            double velDiffSq = ((Vector3D)droneGrid.Physics.LinearVelocity - leaderVel).LengthSquared();
            if (distSq <= 225.0 && velDiffSq <= 1.0)
            {
                ReleaseThrusterOverrides(droneGrid);
                SetGridDampeners(droneGrid, false);
                AlignGridToTargetOrientation(droneGrid, leaderMatrix);
            }
            else
            {
                SetGridDampeners(droneGrid, true);
                FlyGridToTarget(droneGrid, targetPos, leaderVel, maxSpeed: 100.0);
                AlignGridToTargetOrientation(droneGrid, leaderMatrix);
            }
        }

        private Vector3D GetDroneHomeTarget(DroneState state)
        {
            Vector3D rootHome;
            long rootLeaderId;
            if (!TryResolveRootHome(state, out rootHome, out rootLeaderId))
                return Vector3D.Zero;

            // Independent ship / root mothership returns directly to its exact saved coordinate
            if (state.LeaderGridId == 0)
                return rootHome;

            // Subordinate drones form a collision-free radial ring around the root mothership's Home
            var peers = new List<long>();
            foreach (var kvp in _droneStates)
            {
                if (kvp.Value.LeaderGridId != 0 && GetRootLeaderId(kvp.Key) == rootLeaderId)
                    peers.Add(kvp.Key);
            }
            peers.Sort();

            int slotIndex = peers.IndexOf(state.DroneGridId);
            if (slotIndex < 0) slotIndex = 0;

            double angle = slotIndex * (Math.PI * 2.0 / Math.Max(1, peers.Count));
            double ringRadius = 60.0 + (peers.Count * 15.0);
            return rootHome + new Vector3D(Math.Cos(angle) * ringRadius, 0.0, Math.Sin(angle) * ringRadius);
        }

        private long ResolveRootShipId(long gridId)
        {
            long current = gridId;
            var visited = new HashSet<long>();
            while (current != 0 && visited.Add(current))
            {
                DroneState st;
                if (_droneStates.TryGetValue(current, out st) && st.LeaderGridId != 0)
                    current = st.LeaderGridId;
                else
                    break;
            }
            return current;
        }

        private bool TryResolveRootHome(DroneState state, out Vector3D rootHome, out long rootLeaderId)
        {
            rootHome = Vector3D.Zero;
            rootLeaderId = 0;
            if (state == null) return false;

            rootLeaderId = ResolveRootShipId(state.DroneGridId);
            if (rootLeaderId == 0) return false;

            DroneState rootState;
            if (_droneStates.TryGetValue(rootLeaderId, out rootState) && rootState.HasHomePosition)
            {
                rootHome = rootState.HomePosition;
                return true;
            }

            // Fallback: if this drone still has its own legacy HomePosition saved, use it
            if (state.HasHomePosition)
            {
                rootHome = state.HomePosition;
                return true;
            }

            return false;
        }
        private void UpdateReturnHomePhysics(IMyCubeGrid droneGrid, DroneState state)
        {
            Vector3D homeSlot = GetDroneHomeTarget(state);
            double distSq = Vector3D.DistanceSquared(droneGrid.GetPosition(), homeSlot);
            float speedSq = droneGrid.Physics.LinearVelocity.LengthSquared();

            // 1. Final arrival check: within 20m of home slot and nearly stopped (< 1.5 m/s)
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

            // 2. Final braking zone (within 25m of home slot): release overrides and let dampeners bring the drone to a clean stop
            if (distSq <= 625.0)
            {
                ReleaseAllFlightOverrides(droneGrid);
                SetGridDampeners(droneGrid, true);
                return;
            }

            double approachMaxSpeed = 50.0;
            if (distSq <= 5625.0)
                approachMaxSpeed = 5.0;
            else if (distSq <= 90000.0)
                approachMaxSpeed = 15.0;

            Vector3D navTarget = GetEffectiveNavigationTarget(droneGrid, state, homeSlot);
            navTarget = ApplyFleetProximityAvoidance(droneGrid, navTarget);
            SetGridDampeners(droneGrid, false);
            FlyGridToTarget(droneGrid, navTarget, Vector3D.Zero, maxSpeed: approachMaxSpeed, brakingDecel: 4.0);

            FaceDirection(droneGrid, homeSlot - droneGrid.GetPosition());
        }
        private void UpdatePatrolPhysics(IMyCubeGrid droneGrid, DroneState state)
        {
            List<Vector3D> waypoints = (state.PatrolWaypoints != null && state.PatrolWaypoints.Count > 0)
                ? state.PatrolWaypoints
                : ParseWaypointsFromGrid(droneGrid);

            // Fallback: if this drone has no personal waypoints, check if its assigned leader has patrol waypoints
            if (waypoints.Count == 0 && state.LeaderGridId != 0)
            {
                DroneState leaderState;
                if (_droneStates.TryGetValue(state.LeaderGridId, out leaderState) &&
                    leaderState.PatrolWaypoints != null && leaderState.PatrolWaypoints.Count > 0)
                {
                    waypoints = leaderState.PatrolWaypoints;
                }
            }

            if (waypoints.Count == 0) return;

            int idx = state.PatrolWaypointIndex % waypoints.Count;
            Vector3D targetWp = waypoints[idx];

            // If multiple drones share the same patrol route, offset by formation slot so they don't stack at the exact waypoint
            if (state.HasFormationOffset)
            {
                targetWp += state.FormationLocalOffset;
            }

            double distSq = Vector3D.DistanceSquared(droneGrid.GetPosition(), targetWp);

            if (distSq <= 1600.0 && droneGrid.Physics.LinearVelocity.LengthSquared() <= 144.0f)
            {
                state.PatrolWaypointIndex = (idx + 1) % waypoints.Count;
                targetWp = waypoints[state.PatrolWaypointIndex];
                if (state.HasFormationOffset)
                    targetWp += state.FormationLocalOffset;
                distSq = Vector3D.DistanceSquared(droneGrid.GetPosition(), targetWp);
            }

            double patrolMaxSpeed = 50.0;
            if (distSq <= 5625.0)
                patrolMaxSpeed = 10.0;
            else if (distSq <= 62500.0)
                patrolMaxSpeed = 25.0;

            Vector3D navTarget = GetEffectiveNavigationTarget(droneGrid, state, targetWp);
            navTarget = ApplyFleetProximityAvoidance(droneGrid, navTarget);

            SetGridDampeners(droneGrid, false);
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

        private Vector3D ApplyFleetProximityAvoidance(IMyCubeGrid droneGrid, Vector3D desiredTargetPos)
        {
            double myRadius = Math.Max(5.0, droneGrid.WorldVolume.Radius);
            Vector3D myPos = droneGrid.GetPosition();
            double searchRadius = myRadius + 250.0;

            var sphere = new BoundingSphereD(myPos, searchRadius);
            var nearbyEntities = MyAPIGateway.Entities.GetTopMostEntitiesInSphere(ref sphere);

            Vector3D adjustedTarget = desiredTargetPos;

            for (int i = 0; i < nearbyEntities.Count; i++)
            {
                var otherGrid = nearbyEntities[i] as IMyCubeGrid;
                if (otherGrid == null || otherGrid.MarkedForClose || otherGrid.EntityId == droneGrid.EntityId)
                    continue;

                if (otherGrid.IsSameConstructAs(droneGrid) || !IsSameFleetHierarchy(droneGrid.EntityId, otherGrid.EntityId))
                    continue;

                double otherRadius = Math.Max(5.0, otherGrid.WorldVolume.Radius);
                double minClearance = myRadius + otherRadius + 30.0;

                Vector3D otherPos = otherGrid.GetPosition();
                Vector3D toOther = otherPos - myPos;
                double distToOther = toOther.Length();

                // 1. If already inside the safety bubble, push radially outward
                if (distToOther < minClearance && distToOther > 0.1)
                {
                    Vector3D pushDir = -toOther / distToOther;
                    adjustedTarget = otherPos + (pushDir * (minClearance + 25.0));
                    continue;
                }

                // 2. Check if the straight-line segment from myPos -> adjustedTarget passes through the safety bubble
                Vector3D seg = adjustedTarget - myPos;
                double segLen = seg.Length();
                if (segLen > 1.0)
                {
                    Vector3D segDir = seg / segLen;
                    double proj = Vector3D.Dot(toOther, segDir);
                    if (proj > 0.0 && proj < segLen)
                    {
                        Vector3D closestPoint = myPos + (segDir * proj);
                        Vector3D lateralVec = closestPoint - otherPos;
                        double lateralDist = lateralVec.Length();

                        if (lateralDist < minClearance)
                        {
                            Vector3D detourDir = lateralDist > 0.1
                                ? (lateralVec / lateralDist)
                                : Vector3D.Normalize(droneGrid.WorldMatrix.Up);
                            adjustedTarget = otherPos + (detourDir * (minClearance + 30.0));
                        }
                    }
                }
            }

            return adjustedTarget;
        }
        private bool IsSameFleetHierarchy(long gridA, long gridB)
        {
            if (gridA == 0 || gridB == 0) return false;
            if (gridA == gridB) return true;

            long rootA = GetRootLeaderId(gridA);
            long rootB = GetRootLeaderId(gridB);
            return rootA != 0 && rootA == rootB;
        }

        private long GetRootLeaderId(long gridId)
        {
            long current = gridId;
            var visited = new HashSet<long>();
            while (current != 0 && visited.Add(current))
            {
                DroneState st;
                if (_droneStates.TryGetValue(current, out st) && st.LeaderGridId != 0)
                    current = st.LeaderGridId;
                else
                    break;
            }
            return current;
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
                        if (!hitGrid.IsSameConstructAs(grid) && !IsSameFleetHierarchy(grid.EntityId, hitGrid.EntityId))
                        {
                            bool isInterceptTarget = (state.CurrentOrder == DroneOrderType.InterceptTarget && state.TargetEntityId == hitGrid.EntityId);
                            if (!isInterceptTarget && !hitGrid.IsSameConstructAs(grid) && !IsSameFleetHierarchy(grid.EntityId, hitGrid.EntityId))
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
            {
                lateralNormal = Vector3D.Normalize(upDir * 0.8 + rightDir * 0.6);
            }
            else
            {
                lateralNormal = Vector3D.Normalize(lateralNormal);
            }

            return Vector3D.Normalize(lateralNormal * 0.85 + fwdDir * 0.35);
        }

        private double GetMaxDecelAlongDirection(IMyCubeGrid grid, Vector3D worldMoveDir)
        {
            if (grid?.Physics == null || grid.Physics.Mass <= 0f)
                return 3.0;

            // To brake while moving along worldMoveDir, thrusters must push in -worldMoveDir
            Vector3D brakeWorldDir = -worldMoveDir;
            MatrixD invRot = MatrixD.Transpose(grid.WorldMatrix.GetOrientation());
            Vector3D brakeLocalDir = Vector3D.TransformNormal(brakeWorldDir, invRot);

            var blocks = new List<IMySlimBlock>();
            grid.GetBlocks(blocks, b => b.FatBlock is IMyThrust && b.FatBlock.IsFunctional);

            double availableForce = 0.0;
            for (int i = 0; i < blocks.Count; i++)
            {
                var t = blocks[i].FatBlock as IMyThrust;
                if (t == null || !t.Enabled) continue;

                Vector3D pushDir = Base6Directions.GetVector(Base6Directions.GetOppositeDirection(t.Orientation.Forward));
                double alignment = Vector3D.Dot(pushDir, brakeLocalDir);
                if (alignment > 0.01)
                    availableForce += t.MaxEffectiveThrust * alignment;
            }

            double physicalDecel = availableForce / grid.Physics.Mass;
            // Apply 0.70 safety margin and clamp to sensible bounds
            return MathHelper.Clamp(physicalDecel * 0.70, 1.0, 25.0);
        }

        private void FlyGridToTarget(IMyCubeGrid grid, Vector3D targetPos, Vector3D targetVelocity, double maxSpeed, double brakingDecel = 8.0)
        {
            if (grid.Physics == null) return;
            float mass = grid.Physics.Mass;
            if (mass <= 0f) return;

            double effectiveMaxSpeed = GetDroneSpeedLimit(grid, maxSpeed);

            Vector3D posError = targetPos - grid.GetPosition();
            double distance = posError.Length();

            Vector3D desiredRelVel = Vector3D.Zero;
            if (distance > 1.5)
            {
                Vector3D moveDir = posError / distance;
                double actualSafeDecel = Math.Min(brakingDecel, GetMaxDecelAlongDirection(grid, moveDir));
                double brakingSpeed = Math.Sqrt(2.0 * actualSafeDecel * Math.Max(0.0, distance - 1.5));
                double desiredSpeed = Math.Min(effectiveMaxSpeed, brakingSpeed);
                desiredRelVel = moveDir * desiredSpeed;
            }

            Vector3D totalDesiredVel = targetVelocity + desiredRelVel;
            double totalSpeedSq = totalDesiredVel.LengthSquared();
            if (totalSpeedSq > effectiveMaxSpeed * effectiveMaxSpeed)
            {
                totalDesiredVel = Vector3D.Normalize(totalDesiredVel) * effectiveMaxSpeed;
            }

            Vector3D velError = totalDesiredVel - (Vector3D)grid.Physics.LinearVelocity;
            if (velError.LengthSquared() < 0.0225 && (targetPos - grid.GetPosition()).LengthSquared() < 9.0)
                velError = Vector3D.Zero;

            Vector3D gravity = (Vector3D)grid.Physics.Gravity;
            Vector3D desiredAccel = (velError * 1.35) - gravity;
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
            double maxRight = 0, maxLeft = 0, maxUp = 0, maxDown = 0, maxBack = 0, maxFwd = 0;
            foreach (var slim in blocks)
            {
                var t = slim.FatBlock as IMyThrust;
                if (t == null || !t.Enabled) continue;
                thrusters.Add(t);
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

        private void AlignGridToTargetOrientation(IMyCubeGrid droneGrid, MatrixD targetMatrix)
        {
            var blocks = new List<IMySlimBlock>();
            droneGrid.GetBlocks(blocks, b => b.FatBlock is IMyGyro && b.FatBlock.IsFunctional);
            if (blocks.Count == 0) return;

            MatrixD shipMatrix = GetShipReferenceMatrix(droneGrid);
            MatrixD invShipRot = MatrixD.Transpose(shipMatrix.GetOrientation());

            Vector3D localFwd = Vector3D.TransformNormal(targetMatrix.Forward, invShipRot);
            Vector3D localUp = Vector3D.TransformNormal(targetMatrix.Up, invShipRot);

            double pitchErr = Math.Atan2(localFwd.Y, -localFwd.Z);
            double yawErr = Math.Atan2(-localFwd.X, -localFwd.Z);
            double rollErr = Math.Atan2(localUp.X, localUp.Y);

            double totalErrSq = (pitchErr * pitchErr) + (yawErr * yawErr) + (rollErr * rollErr);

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
            double thresholdRad = currentlyOverriding ? 0.035 : 0.07;
            double angVelSq = droneGrid.Physics != null ? droneGrid.Physics.AngularVelocity.LengthSquared() : 0f;
            if (totalErrSq < (thresholdRad * thresholdRad) && angVelSq < 0.0025)
            {
                if (currentlyOverriding)
                    ReleaseGyroOverrides(droneGrid);
                return;
            }

            Vector3D worldAngVel = droneGrid.Physics != null ? (Vector3D)droneGrid.Physics.AngularVelocity : Vector3D.Zero;
            Vector3D localAngVel = Vector3D.TransformNormal(worldAngVel, invShipRot);

            double kp = 0.70;
            double kd = 0.85;
            Vector3D shipLocalAngVel = new Vector3D(
                (pitchErr * kp) - (localAngVel.X * kd),
                (yawErr * kp) - (localAngVel.Y * kd),
                (-rollErr * kp) - (localAngVel.Z * kd)
            );

            Vector3D worldAngVelCmd = Vector3D.TransformNormal(shipLocalAngVel, shipMatrix.GetOrientation());

            for (int i = 0; i < blocks.Count; i++)
            {
                var gyro = blocks[i].FatBlock as IMyGyro;
                if (gyro == null || !gyro.Enabled) continue;

                MatrixD invGyroRot = MatrixD.Transpose(gyro.WorldMatrix.GetOrientation());
                Vector3D gyroLocal = Vector3D.TransformNormal(worldAngVelCmd, invGyroRot);

                gyro.GyroOverride = true;
                gyro.Pitch = MathHelper.Clamp((float)(-gyroLocal.X), -1.0f, 1.0f);
                gyro.Yaw = MathHelper.Clamp((float)(-gyroLocal.Y), -1.0f, 1.0f);
                gyro.Roll = MathHelper.Clamp((float)(-gyroLocal.Z), -1.0f, 1.0f);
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
                if (gyro != null)
                {
                    gyro.Pitch = 0f;
                    gyro.Yaw = 0f;
                    gyro.Roll = 0f;
                    gyro.GyroOverride = false;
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
        private bool IsAiBehaviorActive(IMyFunctionalBlock block)
        {
            if (block == null || !block.IsWorking) return false;
            if (block.GetProperty("ActivateBehavior") != null)
                return block.GetValueBool("ActivateBehavior");
            return false;
        }


        private void CheckCombatOverrideAndAutoResume(IMyCubeGrid droneGrid, DroneState state)
        {
            if (droneGrid == null || droneGrid.MarkedForClose)
                return;

            var move = GetFirstFunctionalBlock<IMyFlightMovementBlock>(droneGrid);
            if (move == null)
                return;

            var offensive = GetFirstFunctionalBlock<IMyOffensiveCombatBlock>(droneGrid);
            var defensive = GetFirstFunctionalBlock<IMyDefensiveCombatBlock>(droneGrid);
            var basic = GetFirstFunctionalBlock<IMyBasicMissionBlock>(droneGrid);

            // 1. Always keep AI Behavior enabled on all AI blocks (never turn ActivateBehavior off)
            EnsureAiBehaviorOn(move);
            EnsureAiBehaviorOn(offensive);
            EnsureAiBehaviorOn(defensive);
            EnsureAiBehaviorOn(basic);

            if (offensive == null && defensive == null)
                return;

            // Only engage combat override if this drone is actively part of a fleet or executing an order
            if (state.LeaderGridId == 0 && state.CurrentOrder == DroneOrderType.None && !state.IsInCombatOverride)
                return;

            long ownerId = (droneGrid.BigOwners != null && droneGrid.BigOwners.Count > 0)
                ? droneGrid.BigOwners[0]
                : move.OwnerId;

            if (ownerId == 0)
                return;

            double scanRadius = state.IsInCombatOverride ? 2700.0 : 2500.0;
            bool enemyNearby = HasHostileGridInRange(droneGrid.GetPosition(), scanRadius, ownerId);

            // 2. Hand off control to AI when an enemy is near by enabling Move block power
            if (enemyNearby && !state.IsInCombatOverride)
            {
                state.PreCombatOrder = state.CurrentOrder;
                state.IsInCombatOverride = true;
                ReleaseAllFlightOverrides(droneGrid);
                SetGridDampeners(droneGrid, true);
                move.Enabled = true;
                BroadcastFleetSyncToAllClients();
                OnFleetStateUpdated?.Invoke();
            }
            // 3. Disable Move block power when out of combat and resume prior order
            else if (!enemyNearby && state.IsInCombatOverride)
            {
                state.IsInCombatOverride = false;
                move.Enabled = false;
                DroneOrderType resumeOrder = state.PreCombatOrder;
                if (resumeOrder != DroneOrderType.None)
                {
                    ExecuteDroneOrder(droneGrid, new DroneCommandPayload
                    {
                        Order = resumeOrder,
                        TargetDroneGridId = droneGrid.EntityId,
                        LeaderGridId = state.LeaderGridId
                    });
                }
                else
                {
                    BroadcastFleetSyncToAllClients();
                    OnFleetStateUpdated?.Invoke();
                }
            }
        }

        private bool HasHostileGridInRange(Vector3D center, double radius, long friendlyOwnerId)
        {
            var sphere = new BoundingSphereD(center, radius);
            var entities = MyAPIGateway.Entities.GetTopMostEntitiesInSphere(ref sphere);

            foreach (var ent in entities)
            {
                var grid = ent as IMyCubeGrid;
                if (grid == null || grid.MarkedForClose || grid.Physics == null)
                    continue;

                var relation = GetGridRelationToPlayer(grid, friendlyOwnerId);
                if (relation == MyRelationsBetweenPlayerAndBlock.Enemies)
                    return true;

                // Fallback: some NPC/pirate grids have empty BigOwners on the main grid while subgrids/turrets hold ownership
                if (relation == MyRelationsBetweenPlayerAndBlock.NoOwnership)
                {
                    var group = new List<IMyCubeGrid>();
                    MyAPIGateway.GridGroups.GetGroup(grid, GridLinkTypeEnum.Logical, group);
                    for (int i = 0; i < group.Count; i++)
                    {
                        if (group[i] == null || group[i].MarkedForClose) continue;
                        if (GetGridRelationToPlayer(group[i], friendlyOwnerId) == MyRelationsBetweenPlayerAndBlock.Enemies)
                            return true;
                    }
                }
            }
            return false;
        }

        private void EnsureAiBehaviorOn(IMyFunctionalBlock block)
        {
            if (block == null) return;
            if (block.GetProperty("ActivateBehavior") != null)
            {
                if (!block.GetValueBool("ActivateBehavior"))
                    block.SetValueBool("ActivateBehavior", true);
            }
            else
            {
                var action = block.GetActionWithName("ActivateBehavior_On");
                action?.Apply(block);
            }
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

        private T GetFirstFunctionalBlock<T>(IMyCubeGrid grid) where T : class, IMyTerminalBlock
        {
            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts == null) return null;

            var blocks = new List<T>();
            gts.GetBlocksOfType(blocks, b => b.CubeGrid == grid && b.IsFunctional);
            return blocks.Count > 0 ? blocks[0] : null;
        }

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

        public bool HasSubordinates(long leaderGridId)
        {
            if (leaderGridId == 0) return false;
            foreach (var kvp in _droneStates)
            {
                if (kvp.Value.LeaderGridId == leaderGridId)
                    return true;
            }
            return false;
        }
        public DroneState GetDroneState(long gridId)
        {
            DroneState s;
            return _droneStates.TryGetValue(gridId, out s) ? s : null;
        }

        private bool IsDroneInCommsRange(IMyCubeGrid droneGrid, DroneState state)
        {
            if (droneGrid == null || droneGrid.MarkedForClose)
                return false;

            // Independent / root ship (no leader) only needs its own broadcasting antenna
            if (state == null || state.LeaderGridId == 0)
            {
                var selfAnt = GetFirstWorkingBlock<IMyRadioAntenna>(droneGrid);
                return selfAnt != null && selfAnt.IsBroadcasting;
            }

            // Check if GridCommsSession reports a valid radio/laser relay path from leader (or root) to this drone
            if (GridCommsSession.Instance != null)
            {
                IMyEntity leaderEnt;
                if (MyAPIGateway.Entities.TryGetEntityById(state.LeaderGridId, out leaderEnt) && !leaderEnt.MarkedForClose)
                {
                    var leaderGrid = leaderEnt as IMyCubeGrid;
                    if (leaderGrid != null)
                    {
                        var reachable = GridCommsSession.Instance.GetReachableFriendlyGrids(leaderGrid);
                        if (reachable != null)
                        {
                            for (int i = 0; i < reachable.Count; i++)
                            {
                                if (reachable[i] != null && reachable[i].EntityId == droneGrid.EntityId)
                                    return true;
                            }
                        }
                    }
                }
            }

            return false;
        }


        public void GetFleetSummaryForLeader(long leaderGridId, out int totalDrones, out int activeCount, out int combatCount, out float lowestPowerPct, out float lowestHullPct)
        {
            totalDrones = 0;
            activeCount = 0;
            combatCount = 0;
            lowestPowerPct = 100f;
            lowestHullPct = 100f;

            bool isServer = MyAPIGateway.Session != null && MyAPIGateway.Session.IsServer;
            var countedTopGrids = new HashSet<long>();

            foreach (var kvp in _droneStates)
            {
                var s = kvp.Value;
                if (s.LeaderGridId != leaderGridId) continue;

                IMyEntity ent;
                if (MyAPIGateway.Entities.TryGetEntityById(s.DroneGridId, out ent) && !ent.MarkedForClose)
                {
                    var g = ent as IMyCubeGrid;
                    if (g == null || !IsPrimaryGridOfConstruct(g))
                        continue;

                    if (!countedTopGrids.Add(g.EntityId))
                        continue;
                }
                else if (isServer)
                {
                    continue; // Entity no longer exists in world
                }

                totalDrones++;
                if (s.IsInCombatOverride) combatCount++;
                if (s.CurrentOrder != DroneOrderType.None || s.IsInCombatOverride) activeCount++;

                float pwr = s.SyncedPowerPercent;
                float hull = s.SyncedIntegrityPercent;
                if (isServer && ent is IMyCubeGrid)
                {
                    float spd, h2;
                    SampleGridTelemetry((IMyCubeGrid)ent, out spd, out pwr, out h2, out hull);
                }

                if (pwr < lowestPowerPct) lowestPowerPct = pwr;
                if (hull < lowestHullPct) lowestHullPct = hull;
            }
        }

        public bool TryApplyFailsafeChatCommand(IMyCubeGrid commandGrid, string targetShipName, int ruleIndex, bool toggleOnly, bool explicitEnable, float value, out string feedback)
        {
            feedback = null;
            if (commandGrid == null || GridCommsSession.Instance == null)
                return false;

            IMyCubeGrid targetGrid = commandGrid;
            if (!string.IsNullOrWhiteSpace(targetShipName))
            {
                targetGrid = null;
                foreach (var id in _droneStates.Keys)
                {
                    IMyEntity ent;
                    if (MyAPIGateway.Entities.TryGetEntityById(id, out ent) && !ent.MarkedForClose)
                    {
                        var g = ent as IMyCubeGrid;
                        if (g != null && g.DisplayName != null && g.DisplayName.IndexOf(targetShipName.Trim('"'), StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            targetGrid = g;
                            break;
                        }
                    }
                }
                if (targetGrid == null)
                {
                    feedback = $"No fleet ship found matching '{targetShipName}'.";
                    return false;
                }
            }

            DroneState st;
            _droneStates.TryGetValue(targetGrid.EntityId, out st);

            // If user typed explicit "on" or "off", only toggle when current state differs
            if (toggleOnly && st != null)
            {
                bool cur = ruleIndex == 1 ? st.FailsafeBatteryEnabled
                         : ruleIndex == 2 ? st.FailsafeHydrogenEnabled
                         : ruleIndex == 3 ? st.FailsafeHullEnabled
                         : st.FailsafeNoCommEnabled;
                if (cur == explicitEnable)
                {
                    string ruleName = ruleIndex == 1 ? "Battery" : ruleIndex == 2 ? "Hydrogen" : ruleIndex == 3 ? "Hull" : "No-Comm";
                    feedback = $"{targetGrid.DisplayName}: {ruleName} failsafe is already {(cur ? "ON" : "OFF")}.";
                    return true;
                }
            }

            var payload = new DroneCommandPayload
            {
                Order = DroneOrderType.SetFailsafePolicy,
                TargetDroneGridId = targetGrid.EntityId,
                LeaderGridId = commandGrid.EntityId,
                FailsafeRuleIndex = ruleIndex,
                FailsafeToggleOnly = toggleOnly,
                FailsafeValue = value
            };

            if (MyAPIGateway.Session.IsServer && targetGrid.EntityId == commandGrid.EntityId)
            {
                ExecuteDroneOrder(commandGrid, payload);
            }
            else
            {
                var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(commandGrid);
                var antennas = new List<IMyRadioAntenna>();
                gts?.GetBlocksOfType(antennas, a => a.IsWorking && a.IsBroadcasting);
                if (antennas.Count == 0)
                {
                    feedback = "No broadcasting antenna on current ship.";
                    return false;
                }
                var wrapper = new CommsNetPacket
                {
                    Channel = DroneCommandChannel,
                    StringPayload = "SetFailsafePolicy",
                    BinaryPayload = MyAPIGateway.Utilities.SerializeToBinary(payload)
                };
                GridCommsSession.Instance.TrySendMessage(antennas[0], DroneCommandChannel, wrapper);
            }

            string label = ruleIndex == 1 ? "Battery" : ruleIndex == 2 ? "Hydrogen" : ruleIndex == 3 ? "Hull" : "No-Comm";
            string unit = ruleIndex == 4 ? "s" : "%";
            feedback = toggleOnly
                ? $"{targetGrid.DisplayName}: {label} failsafe {(explicitEnable ? "ENABLED" : "DISABLED")}."
                : $"{targetGrid.DisplayName}: {label} failsafe set to {value:F0}{unit}.";
            return true;
        }
    }
}