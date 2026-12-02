using ProtoBuf;

namespace MadMod
{
    [ProtoContract]
    public class MadModSettings
    {
        [ProtoMember(1)]
        public int MinTicksBetweenSends = 15; // Replaces const MinTicksBetweenSends

        [ProtoMember(2)]
        public int MaxQueueSize = 500; // Replaces const MaxQueueSize

        [ProtoMember(3)]
        public double SpeedOfLightMetersPerTick = 5000000.0; // Replaces const SpeedOfLightMetersPerTick

        [ProtoMember(4)]
        public double ClientDeliveryRadiusMeters = 500.0; // Replaces 250000.0 (500^2) in BroadcastDeliveryToGridClients

        [ProtoMember(5)]
        public float ThrustMultiplier = 1.0f; // For your ship control logic

        [ProtoMember(6)]
        public double ParkingStandoffRadiusMeters = 80.0;

        [ProtoMember(7)]
        public bool AvoidFriendlyGrids = true;

        [ProtoMember(8)]
        public double ObstacleLookAheadSeconds = 8.0;

        [ProtoMember(9)]
        public double ObstacleClearanceMeters = 180.0;
    }
}