using System;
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

        public override void BeforeStart()
        {
            MenuNetworkSync.Register();
            // Listen for block creation to trigger one-time control registration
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
            }
        }

        private void OnCustomActionGetter(IMyTerminalBlock block, System.Collections.Generic.List<IMyTerminalAction> actions)
        {
            if (!_textPanelControlsAdded && block is IMyTextPanel)
            {
                _textPanelControlsAdded = true;
                RegisterActionsForType<IMyTextPanel>();
            }
            else if (!_cockpitControlsAdded && block is IMyCockpit)
            {
                _cockpitControlsAdded = true;
                RegisterActionsForType<IMyCockpit>();
            }
        }

        private void CreateMenuAction<T>(string id, string name, MenuCommand command, string iconPath) where T : IMyTerminalBlock
        {
            var action = MyAPIGateway.TerminalControls.CreateAction<T>(id);
            action.Name = new StringBuilder(name);
            action.Icon = iconPath;

            // Only show this toolbar action when your TSS is actually selected on the screen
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

            // What happens when the player presses the toolbar button
            action.Action = (block) =>
            {
                MenuNetworkSync.SendCommandToServer(block.EntityId, command);
            };

            // Text shown in the cockpit toolbar slot
            action.Writer = (block, sb) =>
            {
                sb.Append(command.ToString());
            };

            MyAPIGateway.TerminalControls.AddAction<T>(action);
        }

        private void RegisterActionsForType<T>() where T : IMyTerminalBlock
        {
            // Query the game's actual action list so mod reloads never create duplicate actions!
            var existingActions = new System.Collections.Generic.List<IMyTerminalAction>();
            MyAPIGateway.TerminalControls.GetActions<T>(out existingActions);
            if (existingActions.Exists(a => a.Id == "MadMod_MenuSelect"))
                return;

            CreateMenuAction<T>("MadMod_MenuUp", "Menu: Up", MenuCommand.Up, @"Textures\GUI\Icons\Actions\Increase.dds");
            CreateMenuAction<T>("MadMod_MenuDown", "Menu: Down", MenuCommand.Down, @"Textures\GUI\Icons\Actions\Decrease.dds");
            CreateMenuAction<T>("MadMod_MenuSelect", "Menu: Select", MenuCommand.Select, @"Textures\GUI\Icons\Actions\Toggle.dds");
            CreateMenuAction<T>("MadMod_MenuReset", "Menu: Reset", MenuCommand.Reset, @"Textures\GUI\Icons\Actions\Reset.dds");
        }

    }
}

