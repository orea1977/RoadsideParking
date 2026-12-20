using System.Collections.Generic;
using Colossal.UI.Binding;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using ParkingLane = Game.Net.ParkingLane;
using Game.Tools;
using Game.UI;
using RoadsideParking.Components;
using Unity.Collections;
using Unity.Entities;

namespace RoadsideParking.Systems
{
    /// <summary>
    /// Global state for the front end: panel language and city statistics.
    /// Runs in UIUpdate; UISystemBase.OnUpdate updates GetterValueBindings every frame and sends values only when they change.
    /// City statistics are only computed while the statistics panel is open, every kStatsInterval frames.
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
        /// <summary>Log a breakdown of the counted parking lanes once each time the statistics panel is opened (diagnostics).</summary>
        private bool m_LogBreakdown;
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
                m_LogBreakdown = open;
                m_StatsCounter = kStatsInterval; // compute once right away when opened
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
                if (m_LogBreakdown)
                {
                    m_LogBreakdown = false;
                    LogLaneBreakdown();
                }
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

            // City-wide roadside parking (parking lanes on roads only, not parking lots)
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

        /// <summary>
        /// Diagnostics: splits the parking lanes counted as roadside parking by kind, to check whether the total is plausible.
        /// </summary>
        private void LogLaneBreakdown()
        {
            int total = 0, buildingRoads = 0, virtualLanes = 0, special = 0, unmarked = 0, zeroSlots = 0;
            int unmarkedSlots = 0, markedSlots = 0;
            var edges = new HashSet<Entity>();
            var buildingEdges = new HashSet<Entity>();
            var roadTypes = new Dictionary<string, int>();

            using NativeArray<Entity> lanes = m_LaneQuery.ToEntityArray(Allocator.Temp);
            using NativeArray<Owner> owners = m_LaneQuery.ToComponentDataArray<Owner>(Allocator.Temp);
            for (int i = 0; i < lanes.Length; i++)
            {
                Entity edge = owners[i].m_Owner;
                if (!EntityManager.HasComponent<Road>(edge))
                    continue;
                // Virtual lanes are excluded from the statistics; count them separately
                if (ParkingStats.IsVirtual(EntityManager.GetComponentData<ParkingLane>(lanes[i])))
                {
                    virtualLanes++;
                    continue;
                }
                if (!m_Stats.TryGetLane(lanes[i], out ParkingLane lane, out int slots, out _))
                    continue;

                total++;
                edges.Add(edge);
                // A road that is itself owned by something is part of a building or another object (e.g. a parking lot's internal road)
                if (EntityManager.HasComponent<Owner>(edge))
                {
                    buildingRoads++;
                    buildingEdges.Add(edge);
                }
                if ((lane.m_Flags & ParkingLaneFlags.SpecialVehicles) != 0) special++;
                if (slots == 0) zeroSlots++;

                string types = "?";
                if (EntityManager.HasComponent<PrefabRef>(lanes[i]) &&
                    EntityManager.HasComponent<ParkingLaneData>(EntityManager.GetComponentData<PrefabRef>(lanes[i]).m_Prefab))
                {
                    ParkingLaneData data = EntityManager.GetComponentData<ParkingLaneData>(EntityManager.GetComponentData<PrefabRef>(lanes[i]).m_Prefab);
                    types = data.m_RoadTypes.ToString();
                    if (data.m_SlotInterval > 0f) markedSlots += slots;
                    else
                    {
                        unmarked++;
                        unmarkedSlots += slots;
                    }
                }
                roadTypes.TryGetValue(types, out int count);
                roadTypes[types] = count + 1;
            }

            var typeText = new System.Text.StringBuilder();
            foreach (KeyValuePair<string, int> pair in roadTypes)
                typeText.Append($" {pair.Key}={pair.Value}");

            Mod.log.Info(
                $"Parking lane breakdown: {total} lane(s) on {edges.Count} road segment(s) " +
                $"({(edges.Count > 0 ? (float)total / edges.Count : 0f):0.0} per segment); " +
                $"on roads owned by buildings/objects: {buildingRoads} lane(s) on {buildingEdges.Count} segment(s); " +
                $"virtual (not counted): {virtualLanes}; special vehicles: {special}; no spaces: {zeroSlots}; " +
                $"unmarked: {unmarked} lane(s) / {unmarkedSlots} space(s), marked: {total - unmarked} lane(s) / {markedSlots} space(s); " +
                $"road types:{typeText}");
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
