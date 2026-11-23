using System.Collections.Generic;
using Sandbox.ModAPI;

namespace MadMod
{
    public static class ServerMenuExecutor
    {
        // Tracks the sub-menu path and cursor index per LCD block on the server
        private static readonly Dictionary<long, MenuNavigationState> _states = new Dictionary<long, MenuNavigationState>();

        public static void ProcessCommandOnServer(IMyTerminalBlock lcdBlock, MenuCommand command)
        {
            if (lcdBlock == null || lcdBlock.CubeGrid == null) return;

            MenuNavigationState state;
            if (!_states.TryGetValue(lcdBlock.EntityId, out state))
            {
                state = new MenuNavigationState();
                _states[lcdBlock.EntityId] = state;
            }

            // Build the exact same tree as the client and execute the block action!
            MenuItem rootMenu = MenuDefinition.BuildMenuTreeForGrid(lcdBlock.CubeGrid);

    // DEBUG Temporary debug message in chat:
    //string title;
    //var items = state.GetCurrentItems(rootMenu, out title);
    //MyAPIGateway.Utilities.ShowMessage("ServerExec", $"Cmd:{command} Page:{title} Idx:{state.SelectedIndex}/{items.Count}");
    //END DEBUG


            state.ApplyCommand(command, rootMenu, executeBlockAction: true);
        }

        public static void Clear()
        {
            _states.Clear();
        }
    }
}
