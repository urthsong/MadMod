using System.Xml.Serialization;
using System.Collections.Generic;
using ProtoBuf;
using VRageMath;

namespace MadMod
{
    public enum DroneOrderType : byte
    {
        None = 0,
        AssignLeader = 1,
        FollowLeader = 2,
        ReturnHome = 3,
        Patrol = 4,
        EnableOffensiveAI = 5,
        DisableOffensiveAI = 6,
        EnableDefensiveAI = 7,
        DisableDefensiveAI = 8,
        EnableMove = 9,
        DisableMove = 10,
        Coast = 11,
        SetFormationOffset = 12,
        UnassignLeader = 13,
        ApplyFormationPreset = 14,
        StopFollow = 15,
        SetHomePosition = 16,
        ClearHomePosition = 17,
        AddPatrolWaypoint = 18,
        ClearPatrolWaypoints = 19
    }

    public enum FormationPresetType : byte
    {
        None = 0,
        VWedge = 1,
        LineAbreast = 2,
        Column = 3,
        EchelonRight = 4
    }

    [ProtoContract]
    public class DroneCommandPayload
    {
        [ProtoMember(1)]
        public DroneOrderType Order;

        [ProtoMember(2)]
        public long TargetDroneGridId;

        [ProtoMember(3)]
        public long LeaderGridId;

        [ProtoMember(4)]
        public Vector3D HomePosition;

        [ProtoMember(5)]
        public FormationPresetType Preset;
    }

    [ProtoContract]
    public class DroneSyncEntry
    {
        [ProtoMember(1)]
        public long DroneGridId;

        [ProtoMember(2)]
        public long LeaderGridId;

        [ProtoMember(3)]
        public DroneOrderType CurrentOrder;

        [ProtoMember(4)]
        public bool IsInCombatOverride;

        [ProtoMember(5)]
        public int PatrolWaypointCount;
    }

    [ProtoContract]
    public class DroneFleetSyncPacket
    {
        [ProtoMember(1)]
        public List<DroneSyncEntry> Entries = new List<DroneSyncEntry>();
    }

    public class DroneState
    {
        public long DroneGridId;
        public long LeaderGridId;
        public Vector3D FormationLocalOffset;
        public bool HasFormationOffset;
        public Vector3D HomePosition;
        public bool HasHomePosition;
        public DroneOrderType CurrentOrder;
        public int PatrolWaypointIndex;
        public List<Vector3D> PatrolWaypoints = new List<Vector3D>();
        public int SyncedWaypointCount;
        public bool PropulsionEnabled = true;

        // Combat Override Auto-Resume tracking
        public bool IsInCombatOverride;
        public DroneOrderType PreCombatOrder;

        // Runtime staggered obstacle avoidance cache (not saved to XML)
        [XmlIgnore]
        public Vector3D CachedAvoidanceOffset;

        [XmlIgnore]
        public int AvoidanceExpireTick;
    }

    [XmlRoot("MadModDroneFleet")]
    public class DroneFleetSaveData
    {
        [XmlArray("Drones")]
        [XmlArrayItem("Drone")]
        public List<DroneState> Drones = new List<DroneState>();
    }
}
