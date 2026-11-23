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

            // --- Sub-Menu 1: Doors ---
            var doorSubItems = new List<MenuItem>();
            var doors = new List<IMyDoor>();

            gts.GetBlocksOfType(doors, d => d.CubeGrid.IsSameConstructAs(grid) && d.CustomName.Contains("[Menu]"));
            doors.Sort((a, b) => a.EntityId.CompareTo(b.EntityId));

            foreach (var door in doors)
            {
                IMyDoor targetDoor = door;
                string cleanName = targetDoor.CustomName.Replace("[Menu]", "").Trim();
                doorSubItems.Add(new MenuItem(cleanName, () =>
                {
                    if (targetDoor != null && !targetDoor.Closed)
                    {

                        if (targetDoor.Status == Sandbox.ModAPI.Ingame.DoorStatus.Open || targetDoor.Status == Sandbox.ModAPI.Ingame.DoorStatus.Opening)
                        {
                            targetDoor.CloseDoor();
                        }

                    }
                }));
            }
            if (doorSubItems.Count > 0)
            {
                rootItems.Add(new MenuItem("DOORS >", doorSubItems));
            }

            // --- Sub-Menu 2: Lighting ---
            var lightSubItems = new List<MenuItem>
    {
        new MenuItem("ALL LIGHTS ON", () => SetAllLights(gts, grid, true)),
        new MenuItem("ALL LIGHTS OFF", () => SetAllLights(gts, grid, false))
    };
            rootItems.Add(new MenuItem("LIGHTING >", lightSubItems));

            // --- Top-Level Direct Action ---
            rootItems.Add(new MenuItem("TRIGGER ALARM", () =>
            {
                var timer = gts.GetBlockWithName("Alarm Timer") as IMyTimerBlock;
                timer?.Trigger();
            }));

            var a2SubItems = new List<MenuItem>
            {
                new MenuItem("SUB-ITEM A", DoNothing),
                new MenuItem("SUB-ITEM B", DoNothing)
            };
            var a1SubItems = new List<MenuItem>
            {
                new MenuItem("SUB-ITEM 1", a2SubItems),
                new MenuItem("SUB-ITEM 2", DoNothing)
            };
            rootItems.Add(new MenuItem("ACTION 1 >", a1SubItems));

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

