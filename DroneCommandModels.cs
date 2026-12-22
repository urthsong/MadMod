using System.Xml.Serialization;
using System.Collections.Generic;
using ProtoBuf;
using VRageMath;

namespace MadMod
{
    public enum DroneRemoteActionType : byte
    {
        AddPatrolWaypoint = 1,
        ClearPatrolWaypoints = 2,
        TogglePatrol = 3,
        FollowLeader = 4,
        ReturnHome = 5,
        StopHold = 6
    }

    [ProtoContract]
    public class DroneRemoteActionPacket
    {
        [ProtoMember(1)]
        public long DroneGridId;

        [ProtoMember(2)]
        public DroneRemoteActionType Action;
    }
    public enum DroneOrderType : byte
    {
        None = 0,
        AssignLeader = 1,
        FollowLeader = 2,
        ReturnHome = 3,
        Patrol = 4,
        ToggleMoveAI = 5,
        Coast = 6,
        SetFormationOffset = 7,
        UnassignLeader = 8,
        ApplyFormationPreset = 9,
        StopFollow = 10,
        SetHomePosition = 11,
        ClearHomePosition = 12,
        AddPatrolWaypoint = 13,
        ClearPatrolWaypoints = 14,
        MoveToDestination = 15,
        ClearDestination = 16,
        SetFailsafePolicy = 17,
        InterceptTarget = 18,
        ToggleFlightMode = 19,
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

        [ProtoMember(6)]
        public long TargetEntityId;

        [ProtoMember(7)]
        public int FailsafeRuleIndex;   // 1 = Battery, 2 = Hydrogen, 3 = Hull, 4 = NoComm

        [ProtoMember(8)]
        public bool FailsafeToggleOnly; // true = flip Enabled; false = set threshold value

        [ProtoMember(9)]
        public float FailsafeValue;     // percentage (0-100) or seconds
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

        [ProtoMember(6)]
        public float SpeedMetersPerSec;

        [ProtoMember(7)]
        public float PowerPercent;

        [ProtoMember(8)]
        public float HydrogenPercent;

        [ProtoMember(9)]
        public float HullIntegrityPercent;

        [ProtoMember(10)]
        public bool IsAntennaOffline;

        [ProtoMember(11)]
        public bool IsCoasting;

        [ProtoMember(12)]
        public bool FailsafeBatteryEnabled;

        [ProtoMember(13)]
        public float FailsafeBatteryPercent;

        [ProtoMember(14)]
        public bool FailsafeHydrogenEnabled;

        [ProtoMember(15)]
        public float FailsafeHydrogenPercent;

        [ProtoMember(16)]
        public bool FailsafeHullEnabled;

        [ProtoMember(17)]
        public float FailsafeHullPercent;

        [ProtoMember(18)]
        public bool FailsafeNoCommEnabled;

        [ProtoMember(19)]
        public int FailsafeNoCommSeconds;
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
        public bool IsInCombatOverride;
        public DroneOrderType PreCombatOrder;
        public Vector3D TargetDestination;
        public bool HasTargetDestination;
        public bool IsAntennaOffline;
        public bool IsCoasting;
        public long TargetEntityId;
        public bool FailsafeBatteryEnabled = true;
        public float FailsafeBatteryPercent = 20f;
        public bool FailsafeHydrogenEnabled = false;
        public float FailsafeHydrogenPercent = 30f;
        public bool FailsafeHullEnabled = true;
        public float FailsafeHullPercent = 80f;
        public bool FailsafeNoCommEnabled = true;
        public int FailsafeNoCommSeconds = 30;

        [System.Xml.Serialization.XmlIgnore]
        public int OfflineTicksCounter;

        [System.Xml.Serialization.XmlIgnore]
        public bool FailsafeTriggered;

        [XmlIgnore]
        public Vector3D CachedAvoidanceOffset;

        [XmlIgnore]
        public int AvoidanceExpireTick;

        [XmlIgnore]
        public float SyncedSpeed;

        [XmlIgnore]
        public float SyncedPowerPercent = 100f;

        [XmlIgnore]
        public float SyncedHydrogenPercent = -1f;

        [XmlIgnore]
        public float SyncedIntegrityPercent = 100f;

    }

    [XmlRoot("MadModDroneFleet")]
    public class DroneFleetSaveData
    {
        [XmlArray("Drones")]
        [XmlArrayItem("Drone")]
        public List<DroneState> Drones = new List<DroneState>();
    }
}
