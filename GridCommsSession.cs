using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Ingame; // Only for MyLaserAntennaStatus enum
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ModAPI;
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

        // Throttling & Latency Config
        private const int MinTicksBetweenSends = 15; // Max 4 messages/sec per block
        private const int MaxQueueSize = 500;        // Hard cap to prevent memory/CPU spikes
        private const double SpeedOfLightMetersPerTick = 5000000.0; // ~300,000 km/s at 60 TPS

        public event Action<IMyCubeGrid, NetworkPacket> OnPacketDelivered;

        public override void LoadData()
        {
            Instance = this;
            MyAPIGateway.Entities.OnEntityAdd += OnEntityAdd;
            MyAPIGateway.Entities.OnEntityRemove += OnEntityRemove;
        }

        protected override void UnloadData()
        {
            MyAPIGateway.Entities.OnEntityAdd -= OnEntityAdd;
            MyAPIGateway.Entities.OnEntityRemove -= OnEntityRemove;
            _radioAntennas.Clear();
            _laserAntennas.Clear();
            _lastSendTickBySender.Clear();
            _pendingPackets.Clear();
            Instance = null;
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

        /// <summary>
        /// Enqueues a message from a block if it passes rate-limiting checks. Server-only.
        /// </summary>
        public bool TrySendMessage(IMyTerminalBlock sender, string channel, object payload, bool simulateLatency = true)
        {
            if (!MyAPIGateway.Session.IsServer || sender == null || sender.Closed)
                return false;

            if (_pendingPackets.Count >= MaxQueueSize)
                return false;

            int currentTick = MyAPIGateway.Session.GameplayFrameCounter;
            int lastTick;
            if (_lastSendTickBySender.TryGetValue(sender.EntityId, out lastTick) &&
                (currentTick - lastTick) < MinTicksBetweenSends)
            {
                return false; // Throttled
            }

            _lastSendTickBySender[sender.EntityId] = currentTick;

            _pendingPackets.Add(new NetworkPacket
            {
                SenderBlockId = sender.EntityId,
                SenderOwnerId = sender.OwnerId,
                SourceGrid = sender.CubeGrid,
                Channel = channel,
                Payload = payload,
                DeliveryTick = simulateLatency ? currentTick + 1 : currentTick
            });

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

                if (packet.SourceGrid == null || packet.SourceGrid.MarkedForClose)
                    continue;

                var reachableGrids = ResolveReachableGrids(packet.SourceGrid, packet.SenderOwnerId);
                foreach (var grid in reachableGrids)
                {
                    OnPacketDelivered?.Invoke(grid, packet);
                }
            }
        }

        private HashSet<IMyCubeGrid> ResolveReachableGrids(IMyCubeGrid sourceGrid, long ownerId)
        {
            var validRadios = new List<IMyRadioAntenna>();
            var validLasers = new List<IMyLaserAntenna>();
            var reachableGrids = new HashSet<IMyCubeGrid>();

            // Include source grid and all logically connected subgrids
            MyAPIGateway.GridGroups.GetGroup(sourceGrid, GridLinkTypeEnum.Logical, reachableGrids);

            var queue = new Queue<IMyTerminalBlock>();
            var visited = new HashSet<IMyTerminalBlock>();

            foreach (var r in _radioAntennas)
            {
                if (IsValidAntenna(r, ownerId) && r.IsBroadcasting)
                {
                    validRadios.Add(r);
                    if (reachableGrids.Contains(r.CubeGrid))
                    {
                        queue.Enqueue(r);
                        visited.Add(r);
                    }
                }
            }

            foreach (var l in _laserAntennas)
            {
                if (IsValidAntenna(l, ownerId) && l.Status == MyLaserAntennaStatus.Connected)
                {
                    validLasers.Add(l);
                    if (reachableGrids.Contains(l.CubeGrid))
                    {
                        queue.Enqueue(l);
                        visited.Add(l);
                    }
                }
            }

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();

                // 1. Radio Broadcast Hop
                var radio = current as IMyRadioAntenna;
                if (radio != null)
                {
                    Vector3D pos = radio.GetPosition();
                    double rangeSq = (double)radio.Radius * radio.Radius;

                    foreach (var targetRadio in validRadios)
                    {
                        if (!visited.Contains(targetRadio) &&
                            Vector3D.DistanceSquared(pos, targetRadio.GetPosition()) <= rangeSq)
                        {
                            EnqueueGridAndAntennas(targetRadio.CubeGrid, reachableGrids, validRadios, validLasers, visited, queue);
                        }
                    }

                    foreach (var targetLaser in validLasers)
                    {
                        if (!visited.Contains(targetLaser) &&
                            Vector3D.DistanceSquared(pos, targetLaser.GetPosition()) <= rangeSq)
                        {
                            EnqueueGridAndAntennas(targetLaser.CubeGrid, reachableGrids, validRadios, validLasers, visited, queue);
                        }
                    }
                }

                // 2. Laser Point-to-Point Hop
                var laser = current as IMyLaserAntenna;
                if (laser != null)
                {
                    Vector3D targetCoords = laser.TargetCoords;
                    foreach (var partner in validLasers)
                    {
                        if (partner == laser || visited.Contains(partner))
                            continue;

                        // Verify partner sits at TargetCoords and points back
                        if (Vector3D.DistanceSquared(partner.GetPosition(), targetCoords) <= 25.0 &&
                            Vector3D.DistanceSquared(partner.TargetCoords, laser.GetPosition()) <= 25.0)
                        {
                            EnqueueGridAndAntennas(partner.CubeGrid, reachableGrids, validRadios, validLasers, visited, queue);
                        }
                    }
                }
            }

            return reachableGrids;
        }

        private void EnqueueGridAndAntennas(
            IMyCubeGrid hitGrid,
            HashSet<IMyCubeGrid> reachableGrids,
            List<IMyRadioAntenna> validRadios,
            List<IMyLaserAntenna> validLasers,
            HashSet<IMyTerminalBlock> visited,
            Queue<IMyTerminalBlock> queue)
        {
            // Expand hitGrid to include all of its connected subgrids (rotors, pistons, connectors)
            var subgrids = new List<IMyCubeGrid>();
            MyAPIGateway.GridGroups.GetGroup(hitGrid, GridLinkTypeEnum.Logical, subgrids);
            foreach (var sg in subgrids)
                reachableGrids.Add(sg);
            // Any working antenna on that logical grid group can now re-broadcast
            foreach (var r in validRadios)
            {
                if (!visited.Contains(r) && reachableGrids.Contains(r.CubeGrid))
                {
                    visited.Add(r);
                    queue.Enqueue(r);
                }
            }
            foreach (var l in validLasers)
            {
                if (!visited.Contains(l) && reachableGrids.Contains(l.CubeGrid))
                {
                    visited.Add(l);
                    queue.Enqueue(l);
                }
            }
        }
        private bool IsValidAntenna(IMyTerminalBlock block, long senderOwnerId)
        {
            if (block == null || block.MarkedForClose || !block.IsWorking)
                return false;
            return block.GetUserRelationToOwner(senderOwnerId) != MyRelationsBetweenPlayerAndBlock.Enemies;
        }
    }
}
