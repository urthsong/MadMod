using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;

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
        public static MenuItem BuildMenuTreeForGrid(IMyCubeGrid grid)
        {
            var rootItems = new List<MenuItem>();
            if (grid == null) return new MenuItem("MAIN MENU", rootItems);

            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(grid);
            if (gts == null) return new MenuItem("MAIN MENU", rootItems);

            rootItems.Add(new MenuItem("Config", DoNothing));

            int fleetWpCount = DroneFleetController.Instance?.GetMaxSubordinateWaypointCount(grid.EntityId) ?? 0;
            string fleetPatrolLabel = fleetWpCount > 0 ? $"Patrol ({fleetWpCount} WPs)" : "Patrol";

            var gpsSubMenu = new List<MenuItem>()
            {
                new MenuItem("Show Locations", DoNothing)
            };
            rootItems.Add(new MenuItem("GPS", gpsSubMenu));

            rootItems.Add(new MenuItem("Nav", DoNothing));

            var networkShipsMenu = BuildDroneNetworkSubMenu(grid);

            var droneSubMenu = new List<MenuItem>()
            {
                new MenuItem("Drone Network", networkShipsMenu),
                new MenuItem("Follow Leader", () => SendFleetOrder(grid, DroneOrderType.FollowLeader)),
                new MenuItem("Stop Follow", () => SendFleetOrder(grid, DroneOrderType.StopFollow)),
                new MenuItem("Set Formation Offset", () => SendFleetOrder(grid, DroneOrderType.SetFormationOffset)),
                new MenuItem("Coast (Space)", () => SendFleetOrder(grid, DroneOrderType.Coast)),
                new MenuItem("Set Home Position", () => SendFleetOrder(grid, DroneOrderType.SetHomePosition)),
                new MenuItem("Clear Home Position", () => SendFleetOrder(grid, DroneOrderType.ClearHomePosition)),
                new MenuItem("Return Home", () => SendFleetOrder(grid, DroneOrderType.ReturnHome)),
                new MenuItem("Add Patrol Waypoint", () => SendFleetOrder(grid, DroneOrderType.AddPatrolWaypoint)),
                new MenuItem("Clear Patrol Waypoints", () => SendFleetOrder(grid, DroneOrderType.ClearPatrolWaypoints)),
                new MenuItem(fleetPatrolLabel, () => SendFleetOrder(grid, DroneOrderType.Patrol)),
                new MenuItem("Enable Offensive AI", () => SendFleetOrder(grid, DroneOrderType.EnableOffensiveAI)),
                new MenuItem("Disable Offensive AI", () => SendFleetOrder(grid, DroneOrderType.DisableOffensiveAI)),
                new MenuItem("Enable Defensive AI", () => SendFleetOrder(grid, DroneOrderType.EnableDefensiveAI)),
                new MenuItem("Disable Defensive AI", () => SendFleetOrder(grid, DroneOrderType.DisableDefensiveAI)),
                new MenuItem("Enable Move", () => SendFleetOrder(grid, DroneOrderType.EnableMove)),
                new MenuItem("Disable Move", () => SendFleetOrder(grid, DroneOrderType.DisableMove))
            };
            rootItems.Add(new MenuItem("Drones", droneSubMenu));

            return new MenuItem("MAIN MENU", rootItems);
        }

        private static List<MenuItem> BuildDroneNetworkSubMenu(IMyCubeGrid commandGrid)
        {
            var shipItems = new List<MenuItem>();
            var reachableGrids = GridCommsSession.Instance?.GetReachableFriendlyGrids(commandGrid);

            if (reachableGrids == null || reachableGrids.Count == 0)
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

                var formationPresetsMenu = new List<MenuItem>()
{
    new MenuItem("V-Wedge", () => SendFormationPreset(commandGrid, FormationPresetType.VWedge)),
    new MenuItem("Line Abreast", () => SendFormationPreset(commandGrid, FormationPresetType.LineAbreast)),
    new MenuItem("Column", () => SendFormationPreset(commandGrid, FormationPresetType.Column)),
    new MenuItem("Echelon Right", () => SendFormationPreset(commandGrid, FormationPresetType.EchelonRight))
};

                var singleShipCommands = new List<MenuItem>()
                {
                    new MenuItem("Assign Leader (This Ship)", () => SendFleetOrder(commandGrid, DroneOrderType.AssignLeader, targetId)),
                    new MenuItem("Set Formation Offset", () => SendFleetOrder(commandGrid, DroneOrderType.SetFormationOffset, targetId)),
                    new MenuItem("Formation Presets", formationPresetsMenu),
                    new MenuItem("Follow Leader", () => SendFleetOrder(commandGrid, DroneOrderType.FollowLeader, targetId)),
                    new MenuItem("Stop Follow", () => SendFleetOrder(commandGrid, DroneOrderType.StopFollow, targetId)),
                    new MenuItem("Coast (Space)", () => SendFleetOrder(commandGrid, DroneOrderType.Coast, targetId)),
                    new MenuItem("Set Home Position", () => SendFleetOrder(commandGrid, DroneOrderType.SetHomePosition, targetId)),
                    new MenuItem("Clear Home Position", () => SendFleetOrder(commandGrid, DroneOrderType.ClearHomePosition)),
                    new MenuItem("Return Home", () => SendFleetOrder(commandGrid, DroneOrderType.ReturnHome, targetId)),
                    new MenuItem("Add Patrol Waypoint", () => SendFleetOrder(commandGrid, DroneOrderType.AddPatrolWaypoint, targetId)),
                    new MenuItem("Clear Patrol Waypoints", () => SendFleetOrder(commandGrid, DroneOrderType.ClearPatrolWaypoints, targetId)),
                    new MenuItem(shipPatrolLabel, () => SendFleetOrder(commandGrid, DroneOrderType.Patrol, targetId)),
                    new MenuItem("Unassign Leader", () => SendFleetOrder(commandGrid, DroneOrderType.UnassignLeader, targetId)),
                    new MenuItem("Enable Offensive AI", () => SendFleetOrder(commandGrid, DroneOrderType.EnableOffensiveAI, targetId)),
                    new MenuItem("Disable Offensive AI", () => SendFleetOrder(commandGrid, DroneOrderType.DisableOffensiveAI, targetId)),
                    new MenuItem("Enable Defensive AI", () => SendFleetOrder(commandGrid, DroneOrderType.EnableDefensiveAI, targetId)),
                    new MenuItem("Disable Defensive AI", () => SendFleetOrder(commandGrid, DroneOrderType.DisableDefensiveAI, targetId)),
                    new MenuItem("Enable Move", () => SendFleetOrder(commandGrid, DroneOrderType.EnableMove, targetId)),
                    new MenuItem("Disable Move", () => SendFleetOrder(commandGrid, DroneOrderType.DisableMove, targetId))
                };

                shipItems.Add(new MenuItem(displayLabel, singleShipCommands));
            }

            return shipItems;
        }

        private static void SendFormationPreset(IMyCubeGrid commandGrid, FormationPresetType preset, long targetDroneId = 0)
        {
            if (!MyAPIGateway.Session.IsServer || GridCommsSession.Instance == null)
                return;

            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(commandGrid);
            var antennas = new List<IMyRadioAntenna>();
            gts?.GetBlocksOfType(antennas, a => a.IsWorking && a.IsBroadcasting);
            if (antennas.Count == 0) return;

            var cmdPayload = new DroneCommandPayload
            {
                Order = DroneOrderType.ApplyFormationPreset,
                TargetDroneGridId = targetDroneId,
                LeaderGridId = commandGrid.EntityId,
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

        private static void SendFleetOrder(IMyCubeGrid commandGrid, DroneOrderType order, long targetDroneId = 0)
        {
            if (!MyAPIGateway.Session.IsServer || GridCommsSession.Instance == null)
                return;

            var gts = MyAPIGateway.TerminalActionsHelper.GetTerminalSystemForGrid(commandGrid);
            var antennas = new List<IMyRadioAntenna>();
            gts?.GetBlocksOfType(antennas, a => a.IsWorking && a.IsBroadcasting);
            if (antennas.Count == 0) return;

            var cmdPayload = new DroneCommandPayload
            {
                Order = order,
                TargetDroneGridId = targetDroneId,
                LeaderGridId = commandGrid.EntityId,
                HomePosition = commandGrid.GetPosition() + (commandGrid.WorldMatrix.Up * 50.0)
            };

            var netWrapper = new CommsNetPacket
            {
                Channel = DroneFleetController.DroneCommandChannel,
                StringPayload = order.ToString(),
                BinaryPayload = MyAPIGateway.Utilities.SerializeToBinary(cmdPayload)
            };

            GridCommsSession.Instance.TrySendMessage(antennas[0], DroneFleetController.DroneCommandChannel, netWrapper);
        }

        private static void DoNothing() { }
    }
}


