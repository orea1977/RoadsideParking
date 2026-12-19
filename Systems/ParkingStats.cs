using Game.Net;
using Game.Prefabs;
using Game.Vehicles;
using ParkingLane = Game.Net.ParkingLane;
using Unity.Entities;
using Unity.Mathematics;

namespace RoadsideParking.Systems
{
    /// <summary>
    /// 停車道的車位數與已停車數。資訊面板、動態收費、全城統計共用。
    /// 都在主執行緒用 ComponentLookup 讀取，呼叫前要先 Update 各 lookup。
    /// </summary>
    public struct ParkingStats
    {
        /// <summary>沒有畫格線的停車道，每台車估計佔用的長度（公尺）。</summary>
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

        /// <summary>取得停車道的車位數與目前停著的車數；不是停車道時回傳 false。</summary>
        public bool TryGetLane(Entity lane, out ParkingLane parkingLane, out int slots, out int parked)
        {
            slots = 0;
            parked = 0;
            if (!m_ParkingLane.TryGetComponent(lane, out parkingLane))
                return false;

            if (m_Curve.TryGetComponent(lane, out Curve curve) &&
                m_PrefabRef.TryGetComponent(lane, out PrefabRef prefabRef) &&
                m_ParkingLaneData.TryGetComponent(prefabRef.m_Prefab, out ParkingLaneData data))
            {
                // 原版 GetParkingSlotCount 直接除以 m_SlotInterval，沒畫格線（間距 0）時改用車道長度估算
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
    }
}
