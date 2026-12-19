using Game;
using Game.Common;
using Game.Net;
using Game.Tools;
using RoadsideParking.Components;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;

namespace RoadsideParking.Systems
{
    /// <summary>
    /// 在原版 ParkingLaneDataSystem 重算之後、LanesModifiedSystem 送進尋路之前，
    /// 依道路上的 ParkingRule 覆蓋停車道的禁停旗標與費率。
    /// 原版每次重算都會清掉 ParkingDisabled 並從頭計算費率，
    /// 所以這裡只需要「加上」規則，不需要處理「移除」規則的情況。
    /// </summary>
    public partial class ParkingRuleSystem : GameSystemBase
    {
        private EntityQuery m_LaneQuery;
        private ComponentTypeHandle<ParkingLane> m_ParkingLaneType;
        private ComponentTypeHandle<Owner> m_OwnerType;
        private ComponentLookup<ParkingRule> m_ParkingRuleData;

        protected override void OnCreate()
        {
            base.OnCreate();

            // 與原版相同的觸發條件：停車道帶有 Updated 或 PathfindUpdated
            m_LaneQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadWrite<ParkingLane>(),
                    ComponentType.ReadOnly<Owner>(),
                },
                Any = new[]
                {
                    ComponentType.ReadOnly<Updated>(),
                    ComponentType.ReadOnly<PathfindUpdated>(),
                },
                None = new[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                },
            });
            RequireForUpdate(m_LaneQuery);

            m_ParkingLaneType = GetComponentTypeHandle<ParkingLane>(isReadOnly: false);
            m_OwnerType = GetComponentTypeHandle<Owner>(isReadOnly: true);
            m_ParkingRuleData = GetComponentLookup<ParkingRule>(isReadOnly: true);
        }

        protected override void OnUpdate()
        {
            m_ParkingLaneType.Update(this);
            m_OwnerType.Update(this);
            m_ParkingRuleData.Update(this);

            var job = new ApplyParkingRuleJob
            {
                m_ParkingLaneType = m_ParkingLaneType,
                m_OwnerType = m_OwnerType,
                m_ParkingRuleData = m_ParkingRuleData,
            };
            // Dependency 會自動包含 ParkingLaneDataSystem 寫入 ParkingLane 的 job
            Dependency = job.ScheduleParallel(m_LaneQuery, Dependency);
        }

        [BurstCompile]
        private struct ApplyParkingRuleJob : IJobChunk
        {
            public ComponentTypeHandle<ParkingLane> m_ParkingLaneType;
            [ReadOnly] public ComponentTypeHandle<Owner> m_OwnerType;
            [ReadOnly] public ComponentLookup<ParkingRule> m_ParkingRuleData;

            public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
            {
                NativeArray<ParkingLane> lanes = chunk.GetNativeArray(ref m_ParkingLaneType);
                NativeArray<Owner> owners = chunk.GetNativeArray(ref m_OwnerType);

                for (int i = 0; i < lanes.Length; i++)
                {
                    // 只有道路 edge 會被加上 ParkingRule，建築內的停車道自然會被略過
                    if (!m_ParkingRuleData.TryGetComponent(owners[i].m_Owner, out ParkingRule rule))
                        continue;

                    ParkingLane lane = lanes[i];
                    bool rightSide = (lane.m_Flags & ParkingLaneFlags.RightSide) != 0;

                    if (rule.IsBanned(rightSide))
                        lane.m_Flags |= ParkingLaneFlags.ParkingDisabled;

                    ushort fee = rule.GetFee(rightSide);
                    if (fee != ParkingRule.kUseDefaultFee)
                        lane.m_ParkingFee = fee;

                    lanes[i] = lane;
                }
            }
        }
    }
}
