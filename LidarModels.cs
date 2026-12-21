using System.Xml.Serialization;
using System.Collections.Generic;
using ProtoBuf;
using VRageMath;

namespace MadMod
{
    public enum NavCommandType : byte
    {
        SelectCamera = 1,
        SetScanRange = 2,
        ExecuteScan = 3,
        ClearScanData = 4,
        SendDestinToFleet = 5,
        ClearFleetDestin = 6,
        SetMyDestinFromScan = 7,
        SetMyDestinCoords = 8,
        ClearMyDestin = 9,
        ToggleSelfMove = 10,
        RequestNavSync = 11,
        SetGridStandoffOverride = 12,
        ToggleAlignTo = 13,
        ToggleFlightMode = 14,
        ChangeCruiseDirection = 15,
        ToggleTargetLock = 16,
        ToggleSelfIntercept = 17,
        SetGridFlightMode = 18,
    }

    public enum SelfFlightMode : byte { Standard = 0, SingleAxis = 1 }

    [ProtoContract]
    public class NavCommandPacket
    {
        [ProtoMember(1)]
        public NavCommandType Command;

        [ProtoMember(2)]
        public long GridEntityId;

        [ProtoMember(3)]
        public long CameraEntityId;

        [ProtoMember(4)]
        public double ScanRangeMeters;

        [ProtoMember(5)]
        public Vector3D TargetCoords;

        [ProtoMember(6)]
        public string TargetLabel;

        [ProtoMember(7)]
        public double StandoffOverrideMeters;

        [ProtoMember(8)]
        public Vector3D HeadingOverride;

        [ProtoMember(9)] 
        public SelfFlightMode FlightMode;
    }

    [ProtoContract]
    public class LidarScanRecord
    {
        [ProtoMember(1)]
        public bool HasData;

        [ProtoMember(2)]
        public long EntityId;

        [ProtoMember(3)]
        public string EntityName;

        [ProtoMember(4)]
        public string EntityType;

        [ProtoMember(5)]
        public string Relationship;

        [ProtoMember(6)]
        public Vector3D Position;

        [ProtoMember(7)]
        public Vector3D HitPosition;

        [ProtoMember(8)]
        public Vector3D Velocity;

        [ProtoMember(9)]
        public double DistanceMeters;
    }

    [ProtoContract]
    public class GridNavSyncEntry
    {
        [ProtoMember(1)]
        public long GridEntityId;

        [ProtoMember(2)]
        public long SelectedCameraId;

        [ProtoMember(3)]
        public double ScanRangeMeters;

        [ProtoMember(4)]
        public double AvailableScanRange;

        [ProtoMember(5)]
        public LidarScanRecord LastScan;

        [ProtoMember(6)]
        public bool HasMyDestination;

        [ProtoMember(7)]
        public Vector3D MyDestination;

        [ProtoMember(8)]
        public string MyDestinationLabel;

        [ProtoMember(9)]
        public bool IsSelfMoving;

        [ProtoMember(10)]
        public double StandoffOverrideMeters;

        [ProtoMember(11)]
        public bool IsAligningToTarget;
        [ProtoMember(12)]
        public SelfFlightMode FlightMode;

        [ProtoMember(13)]
        public long TrackedEntityId;

        [ProtoMember(14)]
        public bool IsSelfStopping;

        [ProtoMember(15)]
        public bool IsCruiseAligning;

        [ProtoMember(16)]
        public bool IsTargetLocked;

        [ProtoMember(17)]
        public long LockedEntityId;

         [ProtoMember(18)]
        public bool IsRammingStrike;
    }

    [ProtoContract]
    public class GridNavSyncPacket
    {
        [ProtoMember(1)]
        public List<GridNavSyncEntry> Entries = new List<GridNavSyncEntry>();
    }

    public class GridNavState
    {
        public long GridEntityId;
        public long SelectedCameraId;
        public double ScanRangeMeters = 2500.0;
        public double AvailableScanRange;
        public LidarScanRecord LastScan = new LidarScanRecord();
        public bool HasMyDestination;
        public Vector3D MyDestination;
        public string MyDestinationLabel = "";
        public bool IsSelfMoving;
        public Vector3D CachedAvoidanceDir;
        public int AvoidanceExpireTick;
        public double StandoffOverrideMeters;
        public bool IsAligningToTarget;
        public SelfFlightMode FlightMode;
        public long TrackedEntityId;
        public Vector3D LastKnownTargetVelocity;
        public bool IsSelfStopping;
        public Vector3D CruiseDirection;
        public bool IsCruiseAligning;
        public int CruiseAlignTicks;
        public bool IsAvoidingObstacle;
        public bool IsRammingStrike;
        public bool IsTargetLocked;
        public long LockedEntityId;
        public int LockLostTicks;
        public bool IsStreamingDestinToDrones;
        public int LastDroneStreamTick;
        public DroneOrderType ActiveDroneStreamOrder = DroneOrderType.MoveToDestination;
    }
    public class PlayerShipStandoffEntry
    {
        public long GridEntityId;
        public double StandoffMeters;
        public SelfFlightMode FlightMode = SelfFlightMode.Standard;
    }

    [XmlRoot("MadModPlayerShipSettings")]
    public class PlayerShipSettingsSaveData
    {
        [XmlArray("ShipStandoffs")]
        [XmlArrayItem("Ship")]
        public List<PlayerShipStandoffEntry> ShipStandoffs = new List<PlayerShipStandoffEntry>();
    }

}

