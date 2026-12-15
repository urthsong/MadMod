using System.Globalization;
using System;
using System.Collections.Generic;
using ProtoBuf;
using Sandbox.ModAPI;
using VRage.Game.Components;
using VRage.Game.ModAPI;
using VRage.Utils;
using VRage.ModAPI;

namespace MadMod
{
    public enum PacketDirection : byte
    {
        ClientToServerSend = 1,
        ServerToClientDeliver = 2,
        ClientRequestConfig = 3,
        ServerSyncConfig = 4,
        ClientRequestReload = 5,
        ServerChatMessage = 6,
        ClientRequestSetConfig = 7,
        ClientRequestResetConfig = 8
    }

    [ProtoContract]
    public class CommsNetPacket
    {
        [ProtoMember(1)]
        public PacketDirection Direction;

        [ProtoMember(2)]
        public long SenderBlockId;

        [ProtoMember(3)]
        public long TargetGridId;

        [ProtoMember(4)]
        public string Channel;

        [ProtoMember(5)]
        public string StringPayload;

        [ProtoMember(6)]
        public byte[] BinaryPayload;

        [ProtoMember(7)]
        public MadModSettings ConfigPayload;
    }

    [MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
    public class GridCommsNetworkManager : MySessionComponentBase
    {
        private const ushort NetworkHandlerId = 49281;

        private const string ConfigFileName = "MadModConfig.xml";
        public static MadModSettings Settings { get; private set; } = new MadModSettings();

        public static event Action<CommsNetPacket> OnClientPacketDelivered;

        public override void LoadData()
        {
            try
            {
                MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(NetworkHandlerId, OnNetworkMessageReceived);
                MyAPIGateway.Utilities.MessageEntered += OnChatMessageEntered;
                if (MyAPIGateway.Session.IsServer)
                {
                    LoadConfigFromWorldStorage();
                }
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Exception in GridCommsNetworkManager.LoadData: {ex}");
                MyAPIGateway.Utilities.InvokeOnGameThread(() =>
                {
                    throw new ModCrashedException(ex, ModContext);
                });
            }
        }

        public override void BeforeStart()
        {
            if (!MyAPIGateway.Session.IsServer)
            {
                var req = new CommsNetPacket { Direction = PacketDirection.ClientRequestConfig };
                MyAPIGateway.Multiplayer.SendMessageToServer(NetworkHandlerId, MyAPIGateway.Utilities.SerializeToBinary(req), reliable: true);
            }
            if (MyAPIGateway.Session.IsServer && GridCommsSession.Instance != null)
            {
                GridCommsSession.Instance.OnPacketDelivered += (grid, packet) =>
                {
                    var netPacket = packet.Payload as CommsNetPacket;
                    if (netPacket != null)
                    {
                        BroadcastDeliveryToGridClients(grid, packet.SenderBlockId, packet.Channel, netPacket.StringPayload, netPacket.BinaryPayload);
                    }
                };
            }

        }

        protected override void UnloadData()
        {
            try
            {
                MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(NetworkHandlerId, OnNetworkMessageReceived);
                MyAPIGateway.Utilities.MessageEntered -= OnChatMessageEntered;
                OnClientPacketDelivered = null;
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Exception in GridCommsNetworkManager.UnloadData: {ex}");
            }
            finally
            {
                OnClientPacketDelivered = null;
            }
        }

        private void OnChatMessageEntered(string messageText, ref bool sendToOthers)
        {
            string trimmed = messageText.Trim();
            if (trimmed.Equals("/madmod reload", StringComparison.OrdinalIgnoreCase))
            {
                sendToOthers = false;

                if (MyAPIGateway.Session.IsServer)
                {
                    ReloadAndBroadcastConfig(MyAPIGateway.Multiplayer.MyId);
                }
                else
                {
                    var req = new CommsNetPacket { Direction = PacketDirection.ClientRequestReload };
                    MyAPIGateway.Multiplayer.SendMessageToServer(NetworkHandlerId, MyAPIGateway.Utilities.SerializeToBinary(req), reliable: true);
                }
            }
            else if (trimmed.Equals("/madmod show", StringComparison.OrdinalIgnoreCase))
            {
                sendToOthers = false;
                ShowActiveConfigPopup();
            }
            // Add inside OnChatMessageEntered:
            else if (trimmed.StartsWith("/madmod set ", StringComparison.OrdinalIgnoreCase))
            {
                sendToOthers = false;
                string args = trimmed.Substring("/madmod set ".Length).Trim();

                if (MyAPIGateway.Session.IsServer)
                {
                    HandleSetConfigRequest(MyAPIGateway.Multiplayer.MyId, args);
                }
                else
                {
                    var req = new CommsNetPacket
                    {
                        Direction = PacketDirection.ClientRequestSetConfig,
                        StringPayload = args
                    };
                    MyAPIGateway.Multiplayer.SendMessageToServer(NetworkHandlerId, MyAPIGateway.Utilities.SerializeToBinary(req), reliable: true);
                }
            }
            else if (trimmed.Equals("/madmod help", StringComparison.OrdinalIgnoreCase) ||
         trimmed.Equals("/madmod", StringComparison.OrdinalIgnoreCase))
            {
                sendToOthers = false;
                ShowHelpInChat();
            }
            else if (trimmed.Equals("/madmod reset", StringComparison.OrdinalIgnoreCase))
            {
                sendToOthers = false;

                if (MyAPIGateway.Session.IsServer)
                {
                    HandleResetConfigRequest(MyAPIGateway.Multiplayer.MyId);
                }
                else
                {
                    var req = new CommsNetPacket { Direction = PacketDirection.ClientRequestResetConfig };
                    MyAPIGateway.Multiplayer.SendMessageToServer(NetworkHandlerId, MyAPIGateway.Utilities.SerializeToBinary(req), reliable: true);
                }
            }
            else if (trimmed.StartsWith("/madmod failsafe", StringComparison.OrdinalIgnoreCase))
            {
                sendToOthers = false;

                var ctrlBlock = MyAPIGateway.Session?.ControlledObject as IMyCubeBlock;
                IMyCubeGrid controlledGrid = ctrlBlock != null ? (ctrlBlock.CubeGrid.GetTopMostParent() as IMyCubeGrid ?? ctrlBlock.CubeGrid) : null;

                string remainder = trimmed.Length > "/madmod failsafe".Length
                    ? trimmed.Substring("/madmod failsafe".Length).Trim()
                    : "";
                string[] args = remainder.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

                if (args.Length < 2)
                {
                    MyAPIGateway.Utilities.ShowMessage("MadMod", "Usage: /madmod failsafe <battery|hydrogen|hull|nocomm> <value|on|off> [shipName]");
                    return;
                }

                int ruleIndex = 0;
                switch (args[0].Trim().ToLowerInvariant())
                {
                    case "battery": case "bat": case "power": ruleIndex = 1; break;
                    case "hydrogen": case "hydro": case "h2": ruleIndex = 2; break;
                    case "hull": case "integrity": ruleIndex = 3; break;
                    case "nocomm": case "comm": case "comms": ruleIndex = 4; break;
                }
                if (ruleIndex == 0)
                {
                    MyAPIGateway.Utilities.ShowMessage("MadMod", "Unknown rule. Use: battery, hydrogen, hull, or nocomm.");
                    return;
                }

                string valArg = args[1].Trim().TrimEnd('%', 's', 'S');
                bool toggleOnly = false;
                bool explicitEnable = true;
                float numVal = 0f;

                if (valArg.Equals("on", StringComparison.OrdinalIgnoreCase) || valArg.Equals("enable", StringComparison.OrdinalIgnoreCase))
                {
                    toggleOnly = true;
                    explicitEnable = true;
                }
                else if (valArg.Equals("off", StringComparison.OrdinalIgnoreCase) || valArg.Equals("disable", StringComparison.OrdinalIgnoreCase))
                {
                    toggleOnly = true;
                    explicitEnable = false;
                }
                else if (!float.TryParse(valArg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out numVal))
                {
                    MyAPIGateway.Utilities.ShowMessage("MadMod", $"Invalid value '{args[1]}'. Enter a number or 'on'/'off'.");
                    return;
                }

                string targetShip = args.Length >= 3 ? string.Join(" ", args, 2, args.Length - 2) : null;
                if (controlledGrid == null && string.IsNullOrWhiteSpace(targetShip))
                {
                    MyAPIGateway.Utilities.ShowMessage("MadMod", "Sit in a cockpit or specify a ship name: /madmod failsafe <rule> <value> <shipName>");
                    return;
                }

                string reply = null;
                if (DroneFleetController.Instance != null)
                    DroneFleetController.Instance.TryApplyFailsafeChatCommand(controlledGrid, targetShip, ruleIndex, toggleOnly, explicitEnable, numVal, out reply);
                if (!string.IsNullOrEmpty(reply))
                    MyAPIGateway.Utilities.ShowMessage("MadMod", reply);
                return;
            }
        }

        private void ShowHelpInChat()
        {
            MyAPIGateway.Utilities.ShowMessage("MadMod Commands", "");
            MyAPIGateway.Utilities.ShowMessage("  /madmod show", "View active settings in a popup window.");
            MyAPIGateway.Utilities.ShowMessage("  /madmod reload", "Reload MadModConfig.xml from World Storage (Admin).");
            MyAPIGateway.Utilities.ShowMessage("  /madmod reset", "Reset settings to defaults and save to XML (Admin).");
            MyAPIGateway.Utilities.ShowMessage("  /madmod set <prop> <val>", "Update a setting, save to XML, and sync (Admin).");
            MyAPIGateway.Utilities.ShowMessage("  /madmod failsafe <rule> <value> <shipName>", "Apply failsafe settings to a specific ship or the one you are controlling.");
            MyAPIGateway.Utilities.ShowMessage("Valid Properties", "MinTicksBetweenSends, MaxQueueSize, SpeedOfLight, DeliveryRadius, ThrustMultiplier, StandoffRadius, AvoidFriendly, LookAhead, Clearance");
        }

        private void ShowActiveConfigPopup()
        {
            if (MyAPIGateway.Session.PromoteLevel < MyPromoteLevel.Admin)
            {
                MyAPIGateway.Utilities.ShowMessage("MadMod", "You must be an Admin to view the active config.");
                return;
            }

            var s = Settings;
            string body =
                $"MADMOD Version: {s.ModVersion}\n" +
                $"Min Ticks Between Sends: {s.MinTicksBetweenSends}\n" +
                $"Max Queue Size: {s.MaxQueueSize}\n" +
                $"Speed of Light (m/tick): {s.SpeedOfLightMetersPerTick:N1}\n" +
                $"Client Delivery Radius (m): {s.ClientDeliveryRadiusMeters:N1}\n" +
                $"Thrust Multiplier: {s.ThrustMultiplier:F2}x\n" +
                $"Parking Standoff Radius (m): {s.ParkingStandoffRadiusMeters:N1}\n" +
                $"Avoid Friendly Grids: {s.AvoidFriendlyGrids}\n" +
                $"Obstacle Look-Ahead (s): {s.ObstacleLookAheadSeconds:F1}\n" +
                $"Obstacle Clearance (m): {s.ObstacleClearanceMeters:N1}\n\n" +
                $"Edit MadModConfig.xml in World Storage or use '/madmod set <prop> <val>' to update.";

            MyAPIGateway.Utilities.ShowMissionScreen(
                screenTitle: "MadMod Configuration",
                currentObjective: "Active World Storage Settings",
                currentObjectivePrefix: "",
                screenDescription: body,
                callback: null,
                okButtonCaption: "Close"
            );
        }
        public void RequestSendFromClient(long senderBlockId, string channel, string message, byte[] rawData = null)
        {
            var packet = new CommsNetPacket
            {
                Direction = PacketDirection.ClientToServerSend,
                SenderBlockId = senderBlockId,
                Channel = channel,
                StringPayload = message,
                BinaryPayload = rawData
            };

            byte[] bytes = MyAPIGateway.Utilities.SerializeToBinary(packet);

            if (MyAPIGateway.Session.IsServer)
            {
                // Singleplayer or Listen-Server host: handle directly without loopback overhead
                HandleClientSendRequest(MyAPIGateway.Multiplayer.MyId, packet);
            }
            else
            {
                MyAPIGateway.Multiplayer.SendMessageToServer(NetworkHandlerId, bytes, reliable: true);
            }
        }

        public void BroadcastDeliveryToGridClients(IMyCubeGrid targetGrid, long senderBlockId, string channel, string message, byte[] rawData = null)
        {
            if (!MyAPIGateway.Session.IsServer || targetGrid == null || targetGrid.Closed)
                return;

            var packet = new CommsNetPacket
            {
                Direction = PacketDirection.ServerToClientDeliver,
                SenderBlockId = senderBlockId,
                TargetGridId = targetGrid.EntityId,
                Channel = channel,
                StringPayload = message,
                BinaryPayload = rawData
            };

            byte[] bytes = MyAPIGateway.Utilities.SerializeToBinary(packet);

            var players = new List<IMyPlayer>();
            MyAPIGateway.Players.GetPlayers(players);

            foreach (var player in players)
            {
                if (player.IsBot) continue;

                var controlledBlock = player.Controller?.ControlledEntity as IMyCubeBlock;
                bool isOnGrid = controlledBlock != null && controlledBlock.CubeGrid == targetGrid;
                bool isNearby = player.Character != null &&
                                (player.GetPosition() - targetGrid.GetPosition()).LengthSquared() <= Math.Pow(GridCommsNetworkManager.Settings.ClientDeliveryRadiusMeters, 2);

                if (isOnGrid || isNearby)
                {
                    if (player.SteamUserId == MyAPIGateway.Multiplayer.MyId)
                        HandleServerDeliveryOnClient(packet);
                    else
                        MyAPIGateway.Multiplayer.SendMessageTo(NetworkHandlerId, bytes, player.SteamUserId, reliable: true);
                }
            }
        }

        private void LoadConfigFromWorldStorage()
        {
            try
            {
                if (MyAPIGateway.Utilities.FileExistsInWorldStorage(ConfigFileName, typeof(GridCommsNetworkManager)))
                {
                    using (var reader = MyAPIGateway.Utilities.ReadFileInWorldStorage(ConfigFileName, typeof(GridCommsNetworkManager)))
                    {
                        Settings = MyAPIGateway.Utilities.SerializeFromXML<MadModSettings>(reader.ReadToEnd());
                    }
                }
                else
                {
                    SaveConfigToWorldStorage();
                }
            }
            catch
            {
                Settings = new MadModSettings();
            }
        }

        public static void SaveConfigToWorldStorage()
        {
            try
            {
                string xml = MyAPIGateway.Utilities.SerializeToXML(Settings);
                using (var writer = MyAPIGateway.Utilities.WriteFileInWorldStorage(ConfigFileName, typeof(GridCommsNetworkManager)))
                {
                    writer.Write(xml);
                }
            }
            catch (Exception ex)
            {
                MyLog.Default.WriteLine($"[MadMod] Exception saving config to World Storage: {ex}");
            }
        }


        private void OnNetworkMessageReceived(ushort handlerId, byte[] rawBytes, ulong senderSteamId, bool isFromServer)
        {
            if (rawBytes == null || rawBytes.Length == 0)
                return;

            if (rawBytes.Length > 32768)
                return;

            CommsNetPacket packet;
            try
            {
                packet = MyAPIGateway.Utilities.SerializeFromBinary<CommsNetPacket>(rawBytes);
            }
            catch
            {
                return; // Malformed packet
            }

            if (packet == null) return;

            if (packet.Direction == PacketDirection.ClientToServerSend && MyAPIGateway.Session.IsServer)
            {
                HandleClientSendRequest(senderSteamId, packet);
            }
            else if (packet.Direction == PacketDirection.ServerToClientDeliver && isFromServer)
            {
                HandleServerDeliveryOnClient(packet);
            }
            else if (packet.Direction == PacketDirection.ClientRequestConfig && MyAPIGateway.Session.IsServer)
            {
                var reply = new CommsNetPacket
                {
                    Direction = PacketDirection.ServerSyncConfig,
                    ConfigPayload = Settings
                };
                MyAPIGateway.Multiplayer.SendMessageTo(NetworkHandlerId, MyAPIGateway.Utilities.SerializeToBinary(reply), senderSteamId, reliable: true);
            }
            else if (packet.Direction == PacketDirection.ServerSyncConfig && isFromServer && packet.ConfigPayload != null)
            {
                Settings = packet.ConfigPayload;
            }
            else if (packet.Direction == PacketDirection.ClientRequestReload && MyAPIGateway.Session.IsServer)
            {
                ReloadAndBroadcastConfig(senderSteamId);
            }
            else if (packet.Direction == PacketDirection.ServerChatMessage && isFromServer && !string.IsNullOrEmpty(packet.StringPayload))
            {
                MyAPIGateway.Utilities.ShowMessage("MadMod", packet.StringPayload);
            }
            else if (packet.Direction == PacketDirection.ClientRequestSetConfig && MyAPIGateway.Session.IsServer)
            {
                HandleSetConfigRequest(senderSteamId, packet.StringPayload);
            }
            else if (packet.Direction == PacketDirection.ClientRequestResetConfig && MyAPIGateway.Session.IsServer)
            {
                HandleResetConfigRequest(senderSteamId);
            }
        }

        private void HandleResetConfigRequest(ulong requesterSteamId)
        {
            if (MyAPIGateway.Session.GetUserPromoteLevel(requesterSteamId) < MyPromoteLevel.Admin)
            {
                SendChatToPlayer(requesterSteamId, "You must be an Admin to reset the config.");
                return;
            }

            Settings = new MadModSettings();

            SaveConfigToWorldStorage();
            BroadcastConfigToClients();

            SendChatToPlayer(requesterSteamId, "Config reset to default values, saved to World Storage, and synced.");
        }


        private void HandleSetConfigRequest(ulong requesterSteamId, string args)
        {
            if (MyAPIGateway.Session.GetUserPromoteLevel(requesterSteamId) < MyPromoteLevel.Admin)
            {
                SendChatToPlayer(requesterSteamId, "You must be an Admin to modify settings.");
                return;
            }

            if (string.IsNullOrWhiteSpace(args))
            {
                SendChatToPlayer(requesterSteamId, "Usage: /madmod set <property> <value>");
                return;
            }

            string[] parts = args.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                SendChatToPlayer(requesterSteamId, "Usage: /madmod set <property> <value>");
                return;
            }

            string prop = parts[0].ToLowerInvariant();
            string rawVal = parts[1].Trim();
            bool updated = false;
            bool constProperty = false;

            switch (prop)
            {
                case "modversion":
                    updated = false;
                    constProperty = true;
                    break;
                case "minticksbetweensends":
                    int minTicks;
                    if (int.TryParse(rawVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out minTicks) && minTicks >= 0)
                    {
                        Settings.MinTicksBetweenSends = minTicks;
                        updated = true;
                    }
                    break;

                case "maxqueuesize":
                    int maxQueue;
                    if (int.TryParse(rawVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxQueue) && maxQueue > 0)
                    {
                        Settings.MaxQueueSize = maxQueue;
                        updated = true;
                    }
                    break;

                case "speedoflightmeterspertick":
                case "speedoflight":
                    double sol;
                    if (double.TryParse(rawVal, NumberStyles.Float, CultureInfo.InvariantCulture, out sol) && sol > 0)
                    {
                        Settings.SpeedOfLightMetersPerTick = sol;
                        updated = true;
                    }
                    break;

                case "clientdeliveryradiusmeters":
                case "deliveryradius":
                    double radius;
                    if (double.TryParse(rawVal, NumberStyles.Float, CultureInfo.InvariantCulture, out radius) && radius > 0)
                    {
                        Settings.ClientDeliveryRadiusMeters = radius;
                        updated = true;
                    }
                    break;

                case "thrustmultiplier":
                    float thrust;
                    if (float.TryParse(rawVal, NumberStyles.Float, CultureInfo.InvariantCulture, out thrust) && thrust > 0f)
                    {
                        Settings.ThrustMultiplier = thrust;
                        updated = true;
                    }
                    break;

                case "parkingstandoffradiusmeters":

                case "standoffradius":
                    double standoff;
                    if (double.TryParse(rawVal, NumberStyles.Float, CultureInfo.InvariantCulture, out standoff) && standoff >= 10.0)
                    {
                        Settings.ParkingStandoffRadiusMeters = standoff;
                        updated = true;
                    }
                    break;

                case "avoidfriendlygrids":
                case "avoidfriendly":
                    bool avoidGrids;
                    if (bool.TryParse(rawVal, out avoidGrids))
                    {
                        Settings.AvoidFriendlyGrids = avoidGrids;
                        updated = true;
                    }
                    break;

                case "obstaclelookaheadseconds":
                case "lookahead":
                    double lookAheadSec;
                    if (double.TryParse(rawVal, NumberStyles.Float, CultureInfo.InvariantCulture, out lookAheadSec) && lookAheadSec >= 1.0)
                    {
                        Settings.ObstacleLookAheadSeconds = lookAheadSec;
                        updated = true;
                    }
                    break;

                case "obstacleclearancemeters":
                case "clearance":
                    double clearanceMeters;
                    if (double.TryParse(rawVal, NumberStyles.Float, CultureInfo.InvariantCulture, out clearanceMeters) && clearanceMeters >= 10.0)
                    {
                        Settings.ObstacleClearanceMeters = clearanceMeters;
                        updated = true;
                    }
                    break;
                default:
                    SendChatToPlayer(requesterSteamId, $"Unknown setting '{parts[0]}'. Valid: MinTicksBetweenSends, MaxQueueSize, SpeedOfLight, DeliveryRadius, ThrustMultiplier, StandoffRadius, AvoidFriendly, LookAhead, Clearance");
                    return;
            }

            if (!updated)
            {
                if (constProperty)
                {
                    SendChatToPlayer(requesterSteamId, $"Not allowed to change.");
                }
                else
                {
                    SendChatToPlayer(requesterSteamId, $"Invalid value '{rawVal}' for {parts[0]}.");
                }
                return;
            }

            SaveConfigToWorldStorage();
            BroadcastConfigToClients();

            SendChatToPlayer(requesterSteamId, $"Updated {parts[0]} to {rawVal}, saved to World Storage, and synced.");
        }

        private void BroadcastConfigToClients()
        {
            var syncPacket = new CommsNetPacket
            {
                Direction = PacketDirection.ServerSyncConfig,
                ConfigPayload = Settings
            };
            byte[] bytes = MyAPIGateway.Utilities.SerializeToBinary(syncPacket);

            var players = new List<IMyPlayer>();
            MyAPIGateway.Players.GetPlayers(players);
            foreach (var player in players)
            {
                if (!player.IsBot && player.SteamUserId != MyAPIGateway.Multiplayer.MyId)
                {
                    MyAPIGateway.Multiplayer.SendMessageTo(NetworkHandlerId, bytes, player.SteamUserId, reliable: true);
                }
            }
        }


        private void ReloadAndBroadcastConfig(ulong requesterSteamId)
        {
            MyPromoteLevel level = MyAPIGateway.Session.GetUserPromoteLevel(requesterSteamId);
            if (level < MyPromoteLevel.Admin)
            {
                if (requesterSteamId == MyAPIGateway.Multiplayer.MyId)
                    SendChatToPlayer(requesterSteamId, "You must be an Admin to reload the config.");
                return;
            }

            LoadConfigFromWorldStorage();

            BroadcastConfigToClients();

            if (requesterSteamId == MyAPIGateway.Multiplayer.MyId)
                SendChatToPlayer(requesterSteamId, "Config reloaded from World Storage and synced to clients.");
        }

        private void SendChatToPlayer(ulong targetSteamId, string message)
        {
            if (targetSteamId == MyAPIGateway.Multiplayer.MyId)
            {
                MyAPIGateway.Utilities.ShowMessage("MadMod", message);
                return;
            }

            var chatPacket = new CommsNetPacket
            {
                Direction = PacketDirection.ServerChatMessage,
                StringPayload = message
            };

            byte[] bytes = MyAPIGateway.Utilities.SerializeToBinary(chatPacket);
            MyAPIGateway.Multiplayer.SendMessageTo(NetworkHandlerId, bytes, targetSteamId, reliable: true);
        }

        private void HandleClientSendRequest(ulong senderSteamId, CommsNetPacket packet)
        {
            IMyEntity entity;
            if (!MyAPIGateway.Entities.TryGetEntityById(packet.SenderBlockId, out entity))
                return;

            var senderBlock = entity as IMyTerminalBlock;
            if (senderBlock == null || senderBlock.Closed || !senderBlock.IsWorking)
                return;

            long playerIdentityId = MyAPIGateway.Players.TryGetIdentityId(senderSteamId);
            if (!senderBlock.HasPlayerAccess(playerIdentityId))
                return;

            GridCommsSession.Instance?.TrySendMessage(
                senderBlock,
                packet.Channel,
                packet
            );
        }

        private void HandleServerDeliveryOnClient(CommsNetPacket packet)
        {
            if (packet == null) return;

            IMyEntity gridEntity;
            if (!MyAPIGateway.Entities.TryGetEntityById(packet.TargetGridId, out gridEntity))
                return;

            var grid = gridEntity as IMyCubeGrid;
            if (grid == null) return;

            OnClientPacketDelivered?.Invoke(packet);
        }
    }
}