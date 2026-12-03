using System;
using Sandbox.ModAPI;

namespace MadMod
{
    public static class MenuNetworkSync
    {
        public const ushort PacketId = 48291;

        public static void Register()
        {
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(PacketId, OnMessageReceived);
        }

        public static void Unregister()
        {
            MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(PacketId, OnMessageReceived);
        }

        public static void SendCommandToServer(long blockEntityId, MenuCommand command)
        {
            if (MyAPIGateway.Multiplayer.IsServer)
            {
                HandleOnServer(blockEntityId, command, MyAPIGateway.Multiplayer.MyId);
                return;
            }

            byte[] data = new byte[9];
            BitConverter.GetBytes(blockEntityId).CopyTo(data, 0);
            data[8] = (byte)command;

            MyAPIGateway.Multiplayer.SendMessageToServer(PacketId, data);
        }

        private static void OnMessageReceived(ushort handlerId, byte[] data, ulong senderSteamId, bool isArrivedFromServer)
        {
            if (data == null || data.Length < 9) return;

            long blockEntityId = BitConverter.ToInt64(data, 0);
            MenuCommand command = (MenuCommand)data[8];

            if (!isArrivedFromServer && MyAPIGateway.Multiplayer.IsServer)
            {
                HandleOnServer(blockEntityId, command, senderSteamId);
            }
            else if (isArrivedFromServer)
            {
                MenuCommandBus.SendCommand(blockEntityId, command);
            }
        }

        private static void HandleOnServer(long blockEntityId, MenuCommand command, ulong senderSteamId)
        {
            var block = MyAPIGateway.Entities.GetEntityById(blockEntityId) as IMyTerminalBlock;
            if (block == null || block.Closed) return;

            long identityId = MyAPIGateway.Players.TryGetIdentityId(senderSteamId);
            if (identityId != 0 && !block.HasPlayerAccess(identityId)) return;

            ServerMenuExecutor.ProcessCommandOnServer(block, command);

            byte[] relayData = new byte[9];
            BitConverter.GetBytes(blockEntityId).CopyTo(relayData, 0);
            relayData[8] = (byte)command;
            MyAPIGateway.Multiplayer.SendMessageToOthers(PacketId, relayData);

            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                MenuCommandBus.SendCommand(blockEntityId, command);
            }
        }
    }
}

