using System.Collections.Generic;
using Sandbox.ModAPI;

namespace MadMod
{
    public static class ServerMenuExecutor
    {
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

            int surfaceIndex = ResolveMadMenuSurfaceIndex(lcdBlock);
            MenuItem rootMenu = MenuDefinition.BuildMenuTreeForGrid(lcdBlock.CubeGrid, lcdBlock, surfaceIndex);

            state.ApplyCommand(command, rootMenu, executeBlockAction: true);
        }

        private static int ResolveMadMenuSurfaceIndex(IMyTerminalBlock block)
        {
            var provider = block as IMyTextSurfaceProvider;
            if (provider != null)
            {
                for (int i = 0; i < provider.SurfaceCount; i++)
                {
                    var surf = provider.GetSurface(i);
                    if (surf != null && surf.Script == "MadMod_CustomMenu")
                        return i;
                }
            }
            return 0;
        }

        public static void Clear()
        {
            _states.Clear();
        }
    }
}