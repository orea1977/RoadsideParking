using System.Collections.Generic;
using Game;
using Game.Common;
using Game.Net;
using Game.Vehicles;
using RoadsideParking.Components;
using Unity.Collections;
using Unity.Entities;

namespace RoadsideParking.Systems
{
    /// <summary>
    /// 接收 UI 的修改請求，在 Modification1 統一套用。
    /// 不直接在 UI 回呼裡改 entity，是為了確保 PathfindUpdated 標記
    /// 一定在同一個 frame 的 ModificationEnd 之前加上，避免被清理系統先清掉。
    /// </summary>
    public partial class ParkingRuleEditSystem : GameSystemBase
    {
        private readonly List<(Entity edge, ParkingRule rule)> m_Pending = new List<(Entity, ParkingRule)>();
        private bool m_RemoveAllRequested;

        /// <summary>
        /// 下一幀要趕走車輛的路段。不能同一幀做：原版 FixParkingLocationSystem 在 Modification5 移車，
        /// 但 ParkingDisabled 要到 ModificationEnd 才寫入，同一幀趕的話車會被放回同一個禁停車位。
        /// </summary>
        private readonly List<Entity> m_EvictNextFrame = new List<Entity>();
        private readonly List<Entity> m_EvictNow = new List<Entity>();
        private EntityQuery m_RuleQuery;

        /// <summary>
        /// 動態收費的費率更新：數量可能很多，每幀最多處理 kDeferredPerFrame 筆，分散尋路更新的負擔。
        /// 套用時才讀當下的規則，只在該側仍是動態收費時改費率，避免蓋掉玩家剛做的修改。
        /// </summary>
        private readonly Queue<(Entity edge, int feeLeft, int feeRight)> m_DeferredFees = new Queue<(Entity, int, int)>();
        private const int kDeferredPerFrame = 64;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_RuleQuery = GetEntityQuery(ComponentType.ReadOnly<ParkingRule>());
        }

        /// <summary>設定某條道路的規則。傳入 ParkingRule.Default 等同清除。</summary>
        public void RequestSetRule(Entity edge, ParkingRule rule) => m_Pending.Add((edge, rule));

        /// <summary>動態收費改價（負數 = 該側不變）。</summary>
        public void RequestDynamicFee(Entity edge, int feeLeft, int feeRight) => m_DeferredFees.Enqueue((edge, feeLeft, feeRight));

        /// <summary>清除全部規則（給「移除 mod 前清理」的設定按鈕用）。</summary>
        public void RequestRemoveAll() => m_RemoveAllRequested = true;

        public bool TryGetRule(Entity edge, out ParkingRule rule)
        {
            if (EntityManager.HasComponent<ParkingRule>(edge))
            {
                rule = EntityManager.GetComponentData<ParkingRule>(edge);
                return true;
            }
            rule = ParkingRule.Default;
            return false;
        }

        protected override void OnUpdate()
        {
            // 上一幀改過規則的路段：此時停車道已帶 ParkingDisabled，可以趕車了
            if (m_EvictNextFrame.Count > 0)
            {
                m_EvictNow.AddRange(m_EvictNextFrame);
                m_EvictNextFrame.Clear();
                foreach (Entity edge in m_EvictNow)
                    EvictParkedCars(edge);
                m_EvictNow.Clear();
            }

            if (m_RemoveAllRequested)
            {
                m_RemoveAllRequested = false;
                m_Pending.Clear();
                m_DeferredFees.Clear();
                using NativeArray<Entity> edges = m_RuleQuery.ToEntityArray(Allocator.Temp);
                for (int i = 0; i < edges.Length; i++)
                    ApplyRule(edges[i], ParkingRule.Default);
                return;
            }

            foreach ((Entity edge, ParkingRule rule) in m_Pending)
                ApplyRule(edge, rule);
            m_Pending.Clear();

            for (int n = 0; n < kDeferredPerFrame && m_DeferredFees.Count > 0; n++)
            {
                (Entity edge, int feeLeft, int feeRight) = m_DeferredFees.Dequeue();
                if (!EntityManager.Exists(edge) || !EntityManager.HasComponent<ParkingRule>(edge))
                    continue;
                ParkingRule rule = EntityManager.GetComponentData<ParkingRule>(edge);
                if (feeLeft >= 0 && rule.IsDynamic(false))
                    rule.m_FeeLeft = (ushort)feeLeft;
                if (feeRight >= 0 && rule.IsDynamic(true))
                    rule.m_FeeRight = (ushort)feeRight;
                ApplyRule(edge, rule);
            }
        }

        private void ApplyRule(Entity edge, ParkingRule rule)
        {
            if (!EntityManager.Exists(edge) ||
                !EntityManager.HasComponent<Road>(edge) ||
                EntityManager.HasComponent<Deleted>(edge))
                return;

            // 先做結構變更（加減 component），再讀 SubLane buffer，
            // 因為結構變更會讓先前取得的 buffer 失效
            bool hasRule = EntityManager.HasComponent<ParkingRule>(edge);
            if (rule.IsDefault)
            {
                if (!hasRule)
                    return;
                EntityManager.RemoveComponent<ParkingRule>(edge);
            }
            else if (hasRule)
            {
                EntityManager.SetComponentData(edge, rule);
            }
            else
            {
                EntityManager.AddComponentData(edge, rule);
            }

            MarkParkingLanes(edge);

            if ((rule.m_Flags & ParkingRuleFlags.BanBoth) != 0 && Mod.Setting != null && Mod.Setting.EvictOnBan &&
                !m_EvictNextFrame.Contains(edge))
                m_EvictNextFrame.Add(edge);
        }

        /// <summary>
        /// 把停在禁停車道上的車請走。
        /// 原版移車（FixParkingLocationSystem）會先試「原地放回」且不檢查禁停，
        /// 所以先把 ParkedCar.m_Lane 清空讓它跳過那一步，原車道交給 FixParkingLocation.m_ChangeLane，
        /// 原版會把車從原車道的 LaneObject 清單移除，再到附近找「沒禁停」的車位；
        /// 找不到就照原版處理（車輛改為 Unspawned，跟道路被拆掉時一樣）。
        /// </summary>
        private void EvictParkedCars(Entity edge)
        {
            if (!EntityManager.Exists(edge) || !EntityManager.HasBuffer<SubLane>(edge))
                return;

            var cars = new NativeList<Entity>(Allocator.Temp);
            var lanes = new NativeList<Entity>(Allocator.Temp);

            DynamicBuffer<SubLane> subLanes = EntityManager.GetBuffer<SubLane>(edge, isReadOnly: true);
            for (int i = 0; i < subLanes.Length; i++)
            {
                Entity lane = subLanes[i].m_SubLane;
                if (!EntityManager.HasComponent<ParkingLane>(lane) || !EntityManager.HasBuffer<LaneObject>(lane))
                    continue;
                if ((EntityManager.GetComponentData<ParkingLane>(lane).m_Flags & ParkingLaneFlags.ParkingDisabled) == 0)
                    continue;

                DynamicBuffer<LaneObject> objects = EntityManager.GetBuffer<LaneObject>(lane, isReadOnly: true);
                for (int j = 0; j < objects.Length; j++)
                {
                    Entity car = objects[j].m_LaneObject;
                    if (EntityManager.HasComponent<ParkedCar>(car) &&
                        !EntityManager.HasComponent<FixParkingLocation>(car) &&
                        !EntityManager.HasComponent<Deleted>(car) &&
                        EntityManager.GetComponentData<ParkedCar>(car).m_Lane == lane)
                    {
                        cars.Add(car);
                        lanes.Add(lane);
                    }
                }
            }

            // 先收集再改，結構變更會讓 buffer 失效
            for (int i = 0; i < cars.Length; i++)
            {
                Entity car = cars[i];
                ParkedCar parked = EntityManager.GetComponentData<ParkedCar>(car);
                parked.m_Lane = Entity.Null;
                EntityManager.SetComponentData(car, parked);
                // m_ResetLocation = 車輛本身 → 不重設位置，只重新找車位（與原版各 AI 停車時的用法相同）
                EntityManager.AddComponentData(car, new FixParkingLocation(lanes[i], car));
            }

            if (cars.Length > 0)
            {
                // 車在本幀 Modification5 才被移走，讓原版在 ModificationEnd 重算這些車道的空位
                MarkParkingLanes(edge);
                Mod.log.Info($"Evicted {cars.Length} parked car(s) from {edge}");
            }

            cars.Dispose();
            lanes.Dispose();
        }

        /// <summary>
        /// 對道路底下的停車道加上 PathfindUpdated，觸發原版重算與我們的覆蓋。
        /// 不用 Updated，以免觸發 FixParkingLocationSystem 等一大串系統。
        /// </summary>
        private void MarkParkingLanes(Entity edge)
        {
            if (!EntityManager.HasBuffer<SubLane>(edge))
                return;

            DynamicBuffer<SubLane> subLanes = EntityManager.GetBuffer<SubLane>(edge, isReadOnly: true);
            var targets = new NativeList<Entity>(subLanes.Length, Allocator.Temp);
            for (int i = 0; i < subLanes.Length; i++)
            {
                Entity lane = subLanes[i].m_SubLane;
                // 已帶 Updated 的車道本來就會被重算，比照原版略過
                if (EntityManager.HasComponent<ParkingLane>(lane) &&
                    !EntityManager.HasComponent<Updated>(lane) &&
                    !EntityManager.HasComponent<PathfindUpdated>(lane))
                {
                    targets.Add(lane);
                }
            }

            if (targets.Length > 0)
                EntityManager.AddComponent<PathfindUpdated>(targets.AsArray());
            targets.Dispose();
        }
    }
}
