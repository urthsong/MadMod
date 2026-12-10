using System;
using System.Collections.Generic;
using System.Text;
using Sandbox.ModAPI;
using Sandbox.ModAPI.Interfaces.Terminal;
using VRage.Game.Components;
using VRage.Utils;

namespace MadMod
{
    [MySessionComponentDescriptor(MyUpdateOrder.NoUpdate)]
    public class MenuTerminalControlsSession : MySessionComponentBase
    {
        private static bool _textPanelControlsAdded = false;
        private static bool _cockpitControlsAdded = false;
        private static bool _remoteControlsAdded = false;

        public override void BeforeStart()
        {
            MenuNetworkSync.Register();
            MyAPIGateway.TerminalControls.CustomActionGetter += OnCustomActionGetter;
        }

        protected override void UnloadData()
        {
            try
            {
                MenuNetworkSync.Unregister();
                ServerMenuExecutor.Clear();
                MyAPIGateway.TerminalControls.CustomActionGetter -= OnCustomActionGetter;
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Exception in MenuTerminalControlsSession.UnloadData: {ex}");
            }
            finally
            {
                _textPanelControlsAdded = false;
                _cockpitControlsAdded = false;
                _remoteControlsAdded = false;
            }
        }

        private void OnCustomActionGetter(IMyTerminalBlock block, List<IMyTerminalAction> actions)
        {
            if (!_textPanelControlsAdded && block is IMyTextPanel)
            {
                _textPanelControlsAdded = true;
                RegisterMenuActionsForType<IMyTextPanel>();
            }
            else if (!_cockpitControlsAdded && block is IMyCockpit)
            {
                _cockpitControlsAdded = true;
                RegisterMenuActionsForType<IMyCockpit>();
            }
            else if (!_remoteControlsAdded && block is IMyRemoteControl)
            {
                _remoteControlsAdded = true;
                RegisterRemoteDroneActions();
            }
        }

        private void CreateMenuAction<T>(string id, string name, MenuCommand command, string iconPath) where T : IMyTerminalBlock
        {
            var action = MyAPIGateway.TerminalControls.CreateAction<T>(id);
            action.Name = new StringBuilder(name);
            action.Icon = iconPath;

            action.Enabled = (block) =>
            {
                var provider = block as IMyTextSurfaceProvider;
                if (provider == null) return false;

                for (int i = 0; i < provider.SurfaceCount; i++)
                {
                    if (provider.GetSurface(i)?.Script == "MadMod_CustomMenu")
                        return true;
                }
                return false;
            };

            action.Action = (block) =>
            {
                MenuNetworkSync.SendCommandToServer(block.EntityId, command);
            };

            action.Writer = (block, sb) =>
            {
                sb.Append(command.ToString());
            };

            MyAPIGateway.TerminalControls.AddAction<T>(action);
        }

        private void RegisterMenuActionsForType<T>() where T : IMyTerminalBlock
        {
            var existingActions = new List<IMyTerminalAction>();
            MyAPIGateway.TerminalControls.GetActions<T>(out existingActions);
            if (existingActions.Exists(a => a.Id == "MadMod_MenuSelect"))
                return;

            CreateMenuAction<T>("MadMod_MenuUp", "Menu: Up", MenuCommand.Up, @"Textures\GUI\Icons\Actions\Increase.dds");
            CreateMenuAction<T>("MadMod_MenuDown", "Menu: Down", MenuCommand.Down, @"Textures\GUI\Icons\Actions\Decrease.dds");
            CreateMenuAction<T>("MadMod_MenuSelect", "Menu: Select", MenuCommand.Select, @"Textures\GUI\Icons\Actions\Toggle.dds");
            CreateMenuAction<T>("MadMod_MenuReset", "Menu: Reset", MenuCommand.Reset, @"Textures\GUI\Icons\Actions\Reset.dds");
        }

        private void CreateRemoteDroneAction(string id, string name, DroneRemoteActionType remoteAction, string shortLabel, string iconPath)
        {
            var action = MyAPIGateway.TerminalControls.CreateAction<IMyRemoteControl>(id);
            action.Name = new StringBuilder(name);
            action.Icon = iconPath;

            action.Enabled = (block) => block != null && block.CubeGrid != null;

            action.Action = (block) =>
            {
                if (block?.CubeGrid != null)
                {
                    DroneFleetController.Instance?.SendRemoteDroneAction(block.CubeGrid.EntityId, remoteAction);
                }
            };

            action.Writer = (block, sb) =>
            {
                sb.Append(shortLabel);
            };

            MyAPIGateway.TerminalControls.AddAction<IMyRemoteControl>(action);
        }

        private void RegisterRemoteDroneActions()
        {
            var existingActions = new List<IMyTerminalAction>();
            MyAPIGateway.TerminalControls.GetActions<IMyRemoteControl>(out existingActions);
            if (existingActions.Exists(a => a.Id == "MadMod_RemoteAddWaypoint"))
                return;

            CreateRemoteDroneAction("MadMod_RemoteAddWaypoint", "Drone: Add Patrol Waypoint", DroneRemoteActionType.AddPatrolWaypoint, "Add WP", @"Textures\GUI\Icons\Actions\Increase.dds");
            CreateRemoteDroneAction("MadMod_RemoteClearWaypoints", "Drone: Clear Patrol Waypoints", DroneRemoteActionType.ClearPatrolWaypoints, "Clr WPs", @"Textures\GUI\Icons\Actions\Reset.dds");
            CreateRemoteDroneAction("MadMod_RemoteTogglePatrol", "Drone: Toggle Patrol", DroneRemoteActionType.TogglePatrol, "Patrol", @"Textures\GUI\Icons\Actions\Toggle.dds");
            CreateRemoteDroneAction("MadMod_RemoteFollowLeader", "Drone: Follow Leader", DroneRemoteActionType.FollowLeader, "Follow", @"Textures\GUI\Icons\Actions\SwitchOn.dds");
            CreateRemoteDroneAction("MadMod_RemoteReturnHome", "Drone: Return Home", DroneRemoteActionType.ReturnHome, "Home", @"Textures\GUI\Icons\Actions\Reverse.dds");
            CreateRemoteDroneAction("MadMod_RemoteStopHold", "Drone: Stop / Hold", DroneRemoteActionType.StopHold, "Hold", @"Textures\GUI\Icons\Actions\SwitchOff.dds");
        }
    }
}