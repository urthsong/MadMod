using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Ingame;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.Utils;
using VRageMath;

using IMyRadioAntenna = Sandbox.ModAPI.IMyRadioAntenna;
using IMyLaserAntenna = Sandbox.ModAPI.IMyLaserAntenna;
using IMyTerminalBlock = Sandbox.ModAPI.IMyTerminalBlock;

namespace MadMod
{
    public struct NetworkPacket
    {
        public long SenderBlockId;
        public long SenderOwnerId;
        public IMyCubeGrid SourceGrid;
        public IMyCubeGrid TargetGrid;
        public string Channel;
        public object Payload;
        public int DeliveryTick;
    }

    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class GridCommsSession : MySessionComponentBase
    {
        public static GridCommsSession Instance { get; private set; }

        private readonly HashSet<IMyRadioAntenna> _radioAntennas = new HashSet<IMyRadioAntenna>();
        private readonly HashSet<IMyLaserAntenna> _laserAntennas = new HashSet<IMyLaserAntenna>();
        private readonly Dictionary<long, int> _lastSendTickBySender = new Dictionary<long, int>();
        private readonly List<NetworkPacket> _pendingPackets = new List<NetworkPacket>();
        public event Action<IMyCubeGrid, NetworkPacket> OnPacketDelivered;

        public override void LoadData()
        {
            try
            {
                Instance = this;
                MyAPIGateway.Entities.OnEntityAdd += OnEntityAdd;
                MyAPIGateway.Entities.OnEntityRemove += OnEntityRemove;
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Exception in GridCommsSession.LoadData: {ex}");
                MyAPIGateway.Utilities.InvokeOnGameThread(() =>
{
    throw new ModCrashedException(ex, ModContext);
});
            }
        }

        protected override void UnloadData()
        {
            try
            {
                MyAPIGateway.Entities.OnEntityAdd -= OnEntityAdd;
                MyAPIGateway.Entities.OnEntityRemove -= OnEntityRemove;
                _radioAntennas.Clear();
                _laserAntennas.Clear();
                _lastSendTickBySender.Clear();
                _pendingPackets.Clear();
                Instance = null;
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Exception in GridCommsSession.UnloadData: {ex}");
            }
            finally
            {
                Instance = null;
            }
        }

        private void OnEntityAdd(VRage.ModAPI.IMyEntity entity)
        {
            var grid = entity as IMyCubeGrid;
            if (grid == null) return;

            var blocks = new List<IMySlimBlock>();
            grid.GetBlocks(blocks, b => b.FatBlock is IMyRadioAntenna || b.FatBlock is IMyLaserAntenna);
            foreach (var slim in blocks)
                RegisterBlock(slim.FatBlock);

            grid.OnBlockAdded += OnBlockAdded;
            grid.OnBlockRemoved += OnBlockRemoved;
        }

        private void OnEntityRemove(VRage.ModAPI.IMyEntity entity)
        {
            var grid = entity as IMyCubeGrid;
            if (grid == null) return;

            grid.OnBlockAdded -= OnBlockAdded;
            grid.OnBlockRemoved -= OnBlockRemoved;
        }

        private void OnBlockAdded(IMySlimBlock slim) => RegisterBlock(slim?.FatBlock);
        private void OnBlockRemoved(IMySlimBlock slim) => UnregisterBlock(slim?.FatBlock);

        private void RegisterBlock(IMyCubeBlock block)
        {
            var radio = block as IMyRadioAntenna;
            if (radio != null)
            {
                _radioAntennas.Add(radio);
            }
            else
            {
                var laser = block as IMyLaserAntenna;
                if (laser != null)
                    _laserAntennas.Add(laser);
            }
        }

        private void UnregisterBlock(IMyCubeBlock block)
        {
            var radio = block as IMyRadioAntenna;
            if (radio != null)
            {
                _radioAntennas.Remove(radio);
            }
            else
            {
                var laser = block as IMyLaserAntenna;
                if (laser != null)
                    _laserAntennas.Remove(laser);
            }
        }

        public bool TrySendMessage(IMyTerminalBlock sender, string channel, object payload, bool simulateLatency = true)
        {
            if (!MyAPIGateway.Session.IsServer || sender == null || sender.Closed)
                return false;

            var settings = GridCommsNetworkManager.Settings;
            if (_pendingPackets.Count >= settings.MaxQueueSize)
                return false;

            int currentTick = MyAPIGateway.Session.GameplayFrameCounter;
            int lastTick;
            if (_lastSendTickBySender.TryGetValue(sender.EntityId, out lastTick) &&
                (currentTick - lastTick) < settings.MinTicksBetweenSends)
            {
                return false; // Throttled
            }

            _lastSendTickBySender[sender.EntityId] = currentTick;

            Dictionary<IMyCubeGrid, double> gridDistances = ResolveReachableGridsWithDistance(sender.CubeGrid, sender.OwnerId);

            double speedPerTick = Math.Max(1.0, settings.SpeedOfLightMetersPerTick);

            foreach (var kvp in gridDistances)
            {
                if (_pendingPackets.Count >= settings.MaxQueueSize)
                    break;

                IMyCubeGrid targetGrid = kvp.Key;
                double distanceMeters = kvp.Value;

                int tickDelay = simulateLatency ? (int)Math.Ceiling(distanceMeters / speedPerTick) : 0;

                _pendingPackets.Add(new NetworkPacket
                {
                    SenderBlockId = sender.EntityId,
                    SenderOwnerId = sender.OwnerId,
                    SourceGrid = sender.CubeGrid,
                    TargetGrid = targetGrid,
                    Channel = channel,
                    Payload = payload,
                    DeliveryTick = currentTick + tickDelay
                });
            }

            return true;
        }

        public override void UpdateAfterSimulation()
        {
            if (!MyAPIGateway.Session.IsServer || _pendingPackets.Count == 0)
                return;

            int currentTick = MyAPIGateway.Session.GameplayFrameCounter;

            for (int i = _pendingPackets.Count - 1; i >= 0; i--)
            {
                var packet = _pendingPackets[i];
                if (currentTick < packet.DeliveryTick)
                    continue;

                _pendingPackets.RemoveAt(i);

                if (packet.TargetGrid == null || packet.TargetGrid.MarkedForClose)
                    continue;

                OnPacketDelivered?.Invoke(packet.TargetGrid, packet);
            }
        }

        public List<IMyCubeGrid> GetReachableFriendlyGrids(IMyCubeGrid sourceGrid)
        {
            var results = new List<IMyCubeGrid>();
            if (sourceGrid == null || sourceGrid.BigOwners == null || sourceGrid.BigOwners.Count == 0)
                return results;

            long ownerId = sourceGrid.BigOwners[0];
            var reachable = ResolveReachableGridsWithDistance(sourceGrid, ownerId);

            // Physical group includes mechanical links (pistons/rotors/hinges) PLUS docked connectors & landing gears
            var sourceGroup = new HashSet<IMyCubeGrid>();
            MyAPIGateway.GridGroups.GetGroup(sourceGrid, GridLinkTypeEnum.Physical, sourceGroup);

            var visitedConstructGrids = new HashSet<long>();

            foreach (var kvp in reachable)
            {
                var grid = kvp.Key;
                if (grid == null || grid.MarkedForClose || grid.IsStatic)
                    continue;

                if (sourceGroup.Contains(grid) || visitedConstructGrids.Contains(grid.EntityId))
                    continue;

                // Gather all mechanically connected grids (rotors, hinges, pistons) for this construct
                var mechGroup = new HashSet<IMyCubeGrid>();
                MyAPIGateway.GridGroups.GetGroup(grid, GridLinkTypeEnum.Mechanical, mechGroup);

                bool hasStaticStationRoot = false;
                foreach (var mg in mechGroup)
                {
                    if (mg == null) continue;
                    visitedConstructGrids.Add(mg.EntityId);
                    if (mg.IsStatic)
                        hasStaticStationRoot = true;
                }

                // If this construct is attached to a static station (e.g., a piston/rotor head on a station), it is a station subgrid, not a ship
                if (hasStaticStationRoot)
                    continue;

                // Pick the primary/largest non-static grid in the mechanical construct
                IMyCubeGrid primaryGrid = null;
                int bestScore = -1;
                foreach (var mg in mechGroup)
                {
                    if (mg == null || mg.MarkedForClose || mg.IsStatic) continue;
                    int score = mg.WorldVolume.Radius > 0
                        ? (int)(mg.WorldVolume.Radius * 100)
                        : 1;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        primaryGrid = mg;
                    }
                }

                if (primaryGrid == null || primaryGrid.BigOwners == null || primaryGrid.BigOwners.Count == 0)
                    continue;

                long targetOwner = primaryGrid.BigOwners[0];
                bool isFriendly = targetOwner == ownerId;
                if (!isFriendly)
                {
                    var f1 = MyAPIGateway.Session.Factions.TryGetPlayerFaction(ownerId);
                    var f2 = MyAPIGateway.Session.Factions.TryGetPlayerFaction(targetOwner);
                    isFriendly = f1 != null && f1 == f2;
                }

                if (isFriendly)
                    results.Add(primaryGrid);
            }

            results.Sort((a, b) =>
            {
                int cmp = string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
                return cmp != 0 ? cmp : a.EntityId.CompareTo(b.EntityId);
            });

            return results;
        }

        private Dictionary<IMyCubeGrid, double> ResolveReachableGridsWithDistance(IMyCubeGrid sourceGrid, long ownerId)
        {
            var validRadios = new List<IMyRadioAntenna>();
            var validLasers = new List<IMyLaserAntenna>();
            var gridDistances = new Dictionary<IMyCubeGrid, double>();

            var unvisitedAntennas = new HashSet<IMyTerminalBlock>();
            var antennaDistances = new Dictionary<IMyTerminalBlock, double>();

            var initialGroup = new HashSet<IMyCubeGrid>();
            MyAPIGateway.GridGroups.GetGroup(sourceGrid, GridLinkTypeEnum.Logical, initialGroup);
            foreach (var g in initialGroup)
                gridDistances[g] = 0.0;

            foreach (var r in _radioAntennas)
            {
                if (IsValidAntenna(r, ownerId) && r.IsBroadcasting)
                {
                    validRadios.Add(r);
                    unvisitedAntennas.Add(r);
                    if (gridDistances.ContainsKey(r.CubeGrid))
                        antennaDistances[r] = 0.0;
                }
            }

            foreach (var l in _laserAntennas)
            {
                if (IsValidAntenna(l, ownerId) && l.Status == MyLaserAntennaStatus.Connected)
                {
                    validLasers.Add(l);
                    unvisitedAntennas.Add(l);
                    if (gridDistances.ContainsKey(l.CubeGrid))
                        antennaDistances[l] = 0.0;
                }
            }

            // Dijkstra shortest-path traversal across antenna relay hops
            while (unvisitedAntennas.Count > 0)
            {
                IMyTerminalBlock current = null;
                double currentDist = double.MaxValue;

                foreach (var candidate in unvisitedAntennas)
                {
                    double d;
                    if (antennaDistances.TryGetValue(candidate, out d) && d < currentDist)
                    {
                        currentDist = d;
                        current = candidate;
                    }
                }

                if (current == null)
                    break;

                unvisitedAntennas.Remove(current);
                Vector3D currentPos = current.GetPosition();

                var radio = current as IMyRadioAntenna;
                if (radio != null)
                {
                    double rangeSq = (double)radio.Radius * radio.Radius;
                    foreach (var targetRadio in validRadios)
                    {
                        if (!unvisitedAntennas.Contains(targetRadio)) continue;
                        
                        double srcRangeSq = (double)radio.Radius * radio.Radius;
                        double dstRangeSq = (double)targetRadio.Radius * targetRadio.Radius;
                        double distSq = Vector3D.DistanceSquared(currentPos, targetRadio.GetPosition());
                        if (distSq <= srcRangeSq && distSq <= dstRangeSq)
                        {
                            RelaxGridGroup(targetRadio.CubeGrid, currentDist + Math.Sqrt(distSq), gridDistances, validRadios, validLasers, antennaDistances);
                        }
                    }

                    foreach (var targetLaser in validLasers)
                    {
                        if (!unvisitedAntennas.Contains(targetLaser)) continue;
                        double distSq = Vector3D.DistanceSquared(currentPos, targetLaser.GetPosition());
                        if (distSq <= rangeSq)
                        {
                            RelaxGridGroup(targetLaser.CubeGrid, currentDist + Math.Sqrt(distSq), gridDistances, validRadios, validLasers, antennaDistances);
                        }
                    }
                }

                var laser = current as IMyLaserAntenna;
                if (laser != null)
                {
                    Vector3D targetCoords = laser.TargetCoords;
                    foreach (var partner in validLasers)
                    {
                        if (partner == laser || !unvisitedAntennas.Contains(partner)) continue;

                        if (Vector3D.DistanceSquared(partner.GetPosition(), targetCoords) <= 25.0 &&
                            Vector3D.DistanceSquared(partner.TargetCoords, currentPos) <= 25.0)
                        {
                            double hopDist = Vector3D.Distance(currentPos, partner.GetPosition());
                            RelaxGridGroup(partner.CubeGrid, currentDist + hopDist, gridDistances, validRadios, validLasers, antennaDistances);
                        }
                    }
                }
            }

            return gridDistances;
        }

        private void RelaxGridGroup(
            IMyCubeGrid hitGrid,
            double newDist,
            Dictionary<IMyCubeGrid, double> gridDistances,
            List<IMyRadioAntenna> validRadios,
            List<IMyLaserAntenna> validLasers,
            Dictionary<IMyTerminalBlock, double> antennaDistances)
        {
            var subgrids = new List<IMyCubeGrid>();
            MyAPIGateway.GridGroups.GetGroup(hitGrid, GridLinkTypeEnum.Logical, subgrids);

            bool improved = false;
            foreach (var sg in subgrids)
            {
                double existing;
                if (!gridDistances.TryGetValue(sg, out existing) || newDist < existing)
                {
                    gridDistances[sg] = newDist;
                    improved = true;
                }
            }

            if (!improved)
                return;

            foreach (var r in validRadios)
            {
                if (subgrids.Contains(r.CubeGrid))
                {
                    double existing;
                    if (!antennaDistances.TryGetValue(r, out existing) || newDist < existing)
                        antennaDistances[r] = newDist;
                }
            }

            foreach (var l in validLasers)
            {
                if (subgrids.Contains(l.CubeGrid))
                {
                    double existing;
                    if (!antennaDistances.TryGetValue(l, out existing) || newDist < existing)
                        antennaDistances[l] = newDist;
                }
            }
        }

        private bool IsValidAntenna(IMyTerminalBlock block, long senderOwnerId)
        {
            if (block == null || block.MarkedForClose || !block.IsWorking)
                return false;
            var rel = block.GetUserRelationToOwner(senderOwnerId);
            return rel == MyRelationsBetweenPlayerAndBlock.Owner || rel == MyRelationsBetweenPlayerAndBlock.Friends;
        }
    }
}
