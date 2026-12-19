using System.Collections.Generic;
using Colossal.UI.Binding;
using Game.Common;
using Game.Net;
using Game.Tools;
using Game.UI;
using RoadsideParking.Components;
using Unity.Collections;
using Unity.Entities;

namespace RoadsideParking.Systems
{
    /// <summary>
    /// 提供前端需要的全域狀態：面板語言、全城統計。
    /// 排在 UIUpdate，UISystemBase.OnUpdate 會每幀更新 GetterValueBinding，值有變才送到前端。
    /// 全城統計只在統計面板打開時計算，每 kStatsInterval 幀一次。
    /// </summary>
    public partial class ParkingUISystem : UISystemBase
    {
        private const int kStatsInterval = 60;

        private ParkingRuleSection m_Section;
        private ParkingStats m_Stats;
        private EntityQuery m_RuleQuery;
        private EntityQuery m_LaneQuery;
        private RawValueBinding m_StatsBinding;
        private bool m_StatsOpen;
        private int m_StatsCounter;

        private readonly HashSet<Entity> m_Streets = new HashSet<Entity>();
        private int m_RuleStreets, m_RuleSegments, m_BannedSegments, m_FixedSegments, m_DynamicSegments;
        private int m_RoadLanes, m_BannedLanes, m_Slots, m_Parked;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_Section = World.GetOrCreateSystemManaged<ParkingRuleSection>();
            m_Stats = new ParkingStats(this);
            m_RuleQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<ParkingRule>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() },
            });
            m_LaneQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<ParkingLane>(), ComponentType.ReadOnly<Owner>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() },
            });

            AddUpdateBinding(new GetterValueBinding<int>(
                ParkingRuleSection.kBindingGroup, "language",
                () => (int)(Mod.Setting?.PanelLanguage ?? PanelLanguage.Game)));

            AddBinding(m_StatsBinding = new RawValueBinding(ParkingRuleSection.kBindingGroup, "stats", WriteStats));
            AddBinding(new TriggerBinding<bool>(ParkingRuleSection.kBindingGroup, "setStatsOpen", open =>
            {
                m_StatsOpen = open;
                m_StatsCounter = kStatsInterval; // 打開時立刻算一次
            }));
        }

        protected override void OnUpdate()
        {
            base.OnUpdate();
            m_Section.ValidateHighlight();

            if (m_StatsOpen && ++m_StatsCounter >= kStatsInterval)
            {
                m_StatsCounter = 0;
                ComputeStats();
                m_StatsBinding.Update();
            }
        }

        private void ComputeStats()
        {
            m_Streets.Clear();
            m_RuleSegments = m_BannedSegments = m_FixedSegments = m_DynamicSegments = 0;
            using (NativeArray<Entity> edges = m_RuleQuery.ToEntityArray(Allocator.Temp))
            using (NativeArray<ParkingRule> rules = m_RuleQuery.ToComponentDataArray<ParkingRule>(Allocator.Temp))
            {
                for (int i = 0; i < edges.Length; i++)
                {
                    ParkingRule rule = rules[i];
                    if (rule.IsDefault)
                        continue;
                    m_RuleSegments++;
                    if ((rule.m_Flags & ParkingRuleFlags.BanBoth) != 0) m_BannedSegments++;
                    if ((rule.m_Flags & ParkingRuleFlags.DynamicBoth) != 0) m_DynamicSegments++;
                    else if (rule.m_FeeLeft != ParkingRule.kUseDefaultFee || rule.m_FeeRight != ParkingRule.kUseDefaultFee) m_FixedSegments++;
                    if (EntityManager.HasComponent<Aggregated>(edges[i]))
                        m_Streets.Add(EntityManager.GetComponentData<Aggregated>(edges[i]).m_Aggregate);
                }
            }
            m_RuleStreets = m_Streets.Count;

            // 全城路邊停車（只算道路上的停車道，不含建築停車場）
            m_Stats.Update(this);
            m_RoadLanes = m_BannedLanes = m_Slots = m_Parked = 0;
            using (NativeArray<Entity> lanes = m_LaneQuery.ToEntityArray(Allocator.Temp))
            using (NativeArray<Owner> owners = m_LaneQuery.ToComponentDataArray<Owner>(Allocator.Temp))
            {
                for (int i = 0; i < lanes.Length; i++)
                {
                    if (!EntityManager.HasComponent<Road>(owners[i].m_Owner) ||
                        !m_Stats.TryGetLane(lanes[i], out ParkingLane lane, out int slots, out int parked))
                        continue;
                    m_RoadLanes++;
                    if ((lane.m_Flags & ParkingLaneFlags.ParkingDisabled) != 0)
                    {
                        m_BannedLanes++;
                        continue;
                    }
                    m_Slots += slots;
                    m_Parked += parked;
                }
            }
        }

        private void WriteStats(IJsonWriter writer)
        {
            writer.TypeBegin("RoadsideParking.Stats");
            writer.PropertyName("streets");
            writer.Write(m_RuleStreets);
            writer.PropertyName("segments");
            writer.Write(m_RuleSegments);
            writer.PropertyName("bannedSegments");
            writer.Write(m_BannedSegments);
            writer.PropertyName("fixedSegments");
            writer.Write(m_FixedSegments);
            writer.PropertyName("dynamicSegments");
            writer.Write(m_DynamicSegments);
            writer.PropertyName("roadLanes");
            writer.Write(m_RoadLanes);
            writer.PropertyName("bannedLanes");
            writer.Write(m_BannedLanes);
            writer.PropertyName("slots");
            writer.Write(m_Slots);
            writer.PropertyName("parked");
            writer.Write(m_Parked);
            writer.TypeEnd();
        }
    }
}
