using Game.Net;
using Game.Prefabs;
using Game.Vehicles;
using ParkingLane = Game.Net.ParkingLane;
using Unity.Entities;
using Unity.Mathematics;

namespace RoadsideParking.Systems
{
    /// <summary>
    /// Parking spaces and parked cars of a parking lane, shared by the info panel, dynamic pricing and city statistics.
    /// Reads through ComponentLookups on the main thread; call Update before use.
    /// </summary>
    public struct ParkingStats
    {
        /// <summary>Estimated length (meters) per car on parking lanes without marked spaces.</summary>
        private const float kUnmarkedSpacePerCar = 6f;

        private ComponentLookup<ParkingLane> m_ParkingLane;
        private ComponentLookup<Curve> m_Curve;
        private ComponentLookup<PrefabRef> m_PrefabRef;
        private ComponentLookup<ParkingLaneData> m_ParkingLaneData;
        private ComponentLookup<ParkedCar> m_ParkedCar;
        private BufferLookup<LaneObject> m_LaneObjects;

        public ParkingStats(SystemBase system)
        {
            m_ParkingLane = system.GetComponentLookup<ParkingLane>(true);
            m_Curve = system.GetComponentLookup<Curve>(true);
            m_PrefabRef = system.GetComponentLookup<PrefabRef>(true);
            m_ParkingLaneData = system.GetComponentLookup<ParkingLaneData>(true);
            m_ParkedCar = system.GetComponentLookup<ParkedCar>(true);
            m_LaneObjects = system.GetBufferLookup<LaneObject>(true);
        }

        public void Update(SystemBase system)
        {
            m_ParkingLane.Update(system);
            m_Curve.Update(system);
            m_PrefabRef.Update(system);
            m_ParkingLaneData.Update(system);
            m_ParkedCar.Update(system);
            m_LaneObjects.Update(system);
        }

        /// <summary>
        /// Gets a parking lane's spaces and currently parked cars; returns false if it is not a parking lane,
        /// or if it is a virtual lane (see <see cref="IsVirtual"/>).
        /// </summary>
        public bool TryGetLane(Entity lane, out ParkingLane parkingLane, out int slots, out int parked)
        {
            slots = 0;
            parked = 0;
            if (!m_ParkingLane.TryGetComponent(lane, out parkingLane) || IsVirtual(parkingLane))
                return false;

            if (m_Curve.TryGetComponent(lane, out Curve curve) &&
                m_PrefabRef.TryGetComponent(lane, out PrefabRef prefabRef) &&
                m_ParkingLaneData.TryGetComponent(prefabRef.m_Prefab, out ParkingLaneData data))
            {
                // The game's GetParkingSlotCount divides by m_SlotInterval; without marked spaces (interval 0) estimate from the lane length
                slots = data.m_SlotInterval > 0f
                    ? NetUtils.GetParkingSlotCount(curve, parkingLane, data)
                    : (int)math.floor(curve.m_Length / kUnmarkedSpacePerCar);
                slots = math.max(slots, 0);
            }

            if (m_LaneObjects.TryGetBuffer(lane, out DynamicBuffer<LaneObject> objects))
            {
                for (int i = 0; i < objects.Length; i++)
                {
                    if (m_ParkedCar.TryGetComponent(objects[i].m_LaneObject, out ParkedCar car) && car.m_Lane == lane)
                        parked++;
                }
            }
            return true;
        }

        public static bool IsRightSide(ParkingLane lane) => (lane.m_Flags & ParkingLaneFlags.RightSide) != 0;

        /// <summary>
        /// Virtual parking lanes are not roadside parking: the game adds them to roads without parking as places where
        /// vehicles stop briefly (e.g. VehicleUtils.SetVirtualStopAtWalkExit), and its own road info view
        /// (RoadsInfoviewUISystem.CheckParkingLanes) skips them. Most roads have them, so they must be left out
        /// of rules and statistics.
        /// </summary>
        public static bool IsVirtual(ParkingLane lane) => (lane.m_Flags & ParkingLaneFlags.VirtualLane) != 0;
    }
}
