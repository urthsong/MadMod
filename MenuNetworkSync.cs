using System;
using Sandbox.ModAPI;

namespace MadMod
{
    public static class MenuNetworkSync
    {
        // Pick a unique ushort ID for your mod's messages
        public const ushort PacketId = 48291;

        public static void Register()
        {
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(PacketId, OnMessageReceived);
        }

        public static void Unregister()
        {
            MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(PacketId, OnMessageReceived);
        }

        // Called by the local player when pressing a toolbar button
        public static void SendCommandToServer(long blockEntityId, MenuCommand command)
        {
            // If we are already the server/singleplayer host, execute directly without network overhead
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
                // Packet arrived at the server from a client
                HandleOnServer(blockEntityId, command, senderSteamId);
            }
            else if (isArrivedFromServer)
            {
                // Packet arrived at a client from the server -> update local UI highlight
                MenuCommandBus.SendCommand(blockEntityId, command);
            }
        }

        private static void HandleOnServer(long blockEntityId, MenuCommand command, ulong senderSteamId)
        {
            // 1. Validate that the block exists
            var block = MyAPIGateway.Entities.GetEntityById(blockEntityId) as IMyTerminalBlock;
            if (block == null || block.Closed) return;

            // 2. Security check: Verify the player actually has terminal access to this block
            long identityId = MyAPIGateway.Players.TryGetIdentityId(senderSteamId);
            if (identityId != 0 && !block.HasPlayerAccess(identityId)) return;

            ServerMenuExecutor.ProcessCommandOnServer(block, command);

            // 4. Broadcast Up/Down, Reset (or Select feedback) to all clients so everyone's LCD stays in sync
            byte[] relayData = new byte[9];
            BitConverter.GetBytes(blockEntityId).CopyTo(relayData, 0);
            relayData[8] = (byte)command;
            MyAPIGateway.Multiplayer.SendMessageToOthers(PacketId, relayData);

            // If this is a listen server (player host), also update the host's local UI
            if (!MyAPIGateway.Utilities.IsDedicated)
            {
                MenuCommandBus.SendCommand(blockEntityId, command);
            }
        }
    }
}

