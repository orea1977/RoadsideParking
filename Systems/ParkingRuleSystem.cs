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
    /// After the game's ParkingLaneDataSystem recalculates and before LanesModifiedSystem feeds pathfinding,
    /// overrides the parking lanes' ban flag and fee from the road's ParkingRule.
    /// The game clears ParkingDisabled and recomputes the fee on every recalculation,
    /// so this only needs to add rules, never to undo them.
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

            // Same trigger as the game: parking lanes with Updated or PathfindUpdated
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
            // Dependency already includes the ParkingLaneDataSystem job that writes ParkingLane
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
                    // Only road edges get a ParkingRule, so parking lanes inside buildings are skipped
                    if (!m_ParkingRuleData.TryGetComponent(owners[i].m_Owner, out ParkingRule rule))
                        continue;

                    ParkingLane lane = lanes[i];
                    // Virtual lanes are brief stopping places, not roadside parking (see ParkingStats.IsVirtual)
                    if ((lane.m_Flags & ParkingLaneFlags.VirtualLane) != 0)
                        continue;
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
