using System;

namespace MadMod
{
    public enum MenuCommand { Up, Down, Select, Reset }

    public static class MenuCommandBus
    {
        public static event Action<long, MenuCommand> OnCommandReceived;

        public static void SendCommand(long blockEntityId, MenuCommand command)
        {
            OnCommandReceived?.Invoke(blockEntityId, command);
        }
    }
}
