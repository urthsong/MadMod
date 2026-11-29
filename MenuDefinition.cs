using System;
using System.Collections.Generic;
//using Sandbox.ModAPI.Ingame;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using SpaceEngineers.Game.ModAPI;

namespace MadMod
{
    public class MenuItem
    {
        public string Label;
        public Action OnSelect;
        public List<MenuItem> Children;
        public bool IsSubMenu => Children != null && Children.Count > 0;

        // Constructor for a standard action item
        public MenuItem(string label, Action onSelect)
        {
            Label = label;
            OnSelect = onSelect;
        }
        // Constructor for a sub-menu folder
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

            var gpsSubMenu = new List<MenuItem>()
            {
                new MenuItem("Show Locations", DoNothing)
            };
            rootItems.Add(new MenuItem("GPS", gpsSubMenu));

            rootItems.Add(new MenuItem("Nav", DoNothing));

            var droneSubMenu = new List<MenuItem>()
            {
                new MenuItem("Drone Network", DoNothing),
                new MenuItem("Test Command", () => SetAllLights(gts, grid, true))
            };
            rootItems.Add(new MenuItem("Drones", droneSubMenu));

            return new MenuItem("MAIN MENU", rootItems);
        }

        private static void SetAllLights(IMyGridTerminalSystem gts, IMyCubeGrid grid, bool state)
        {
            var lights = new List<IMyLightingBlock>();
            gts.GetBlocksOfType(lights, l => l.CubeGrid.IsSameConstructAs(grid));
            foreach (var light in lights)
                light.Enabled = state;
        }

        private static void DoNothing()
        {
            // Placeholder for menu items that don't have an action
        }
    }
}

